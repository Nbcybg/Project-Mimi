import path from 'node:path';
import fs from 'node:fs';
import type http from 'node:http';
import type { AttachmentView, SpeechStyle } from '@mimi/shared';
import { type AgentImages, isImageSlot } from '../chat/agent-images.ts';
import { AgentAssets } from '../chat/agent-assets.ts';
import { type Attachment, type AttachmentStore, AttachmentQuotaError, MAX_ATTACHMENT_BYTES } from '../chat/attachments.ts';
import type { WardrobeStore } from '../wardrobe/wardrobe-store.ts';
import type { BackgroundStore } from '../backgrounds/background-store.ts';
import type { GalleryStore } from '../gallery/gallery-store.ts';
import type { NativePushRegistration, PermissionScope, PushDeviceView } from '@mimi/shared';
import { SpeechBudgetError, SpeechBusyError, SpeechModelMissingError, SpeechRequestError } from '../speech/speak.ts';
import type { SpeechVoice } from '../providers/speech/voices.ts';
import { serveFileRange } from './public-assets.ts';
import { imageVariant, parseImageWidth } from './image-resize.ts';
import { UploadConflict, type UploadSessions, UploadTooLarge } from './upload-sessions.ts';

/** What the webhook endpoint answers: a `respond` node may shape all of it. */
export interface WebhookReply {
  status: number;
  headers?: Record<string, string>;
  /** Objects and arrays are sent as JSON; strings are sent as-is. */
  body: unknown;
  contentType?: string;
}

/** The speech calls the HTTP API offers: the same pipeline as the text_to_speech tool. */
export interface SpeechApiDeps {
  speak(request: {
    text: string;
    agent?: string;
    model?: string;
    voice?: string;
    style?: SpeechStyle;
    signal?: AbortSignal;
  }): Promise<{ audio: Uint8Array; mediaType: string; model: string }>;
  voices(request: { agent?: string; model?: string }): Promise<{ model: string; voices: SpeechVoice[] }>;
}

export interface HttpApiDeps {
  attachments: AttachmentStore;
  images: AgentImages;
  /** VRM models and motion clips of agents. */
  assets: AgentAssets;
  wardrobe: WardrobeStore;
  backgrounds: BackgroundStore;
  gallery: GalleryStore;
  /** The shared speech pipeline for POST /api/speech and GET /api/speech/voices. */
  speech?: SpeechApiDeps;
  /** Called after a gallery picture was added, changed or removed. */
  galleryChanged(agent: string): void;
  /** Called after a backdrop's picture changed. */
  backgroundsChanged(): void;
  /** Called after an outfit's picture changed. */
  wardrobeChanged(): void;
  /** True when the request carries the shared token. */
  authorized(request: http.IncomingMessage): boolean;
  agentExists(name: string): boolean;
  /** Called after an agent's picture changed. */
  imagesChanged(): void;
  /** Fires a webhook trigger; null when the key matches no active trigger. */
  /** `secret` is the caller's `x-mimi-secret` header (or `?secret=`), for workflows that ask for one. */
  webhook(
    key: string,
    payload: string,
    secret?: string,
    headers?: Record<string, string | string[] | undefined>,
  ): Promise<WebhookReply | null>;
  /** Folder of backup files offered for download. */
  backupsDir?: string;
  /** Skill hub archives: one skill and its bundled files as a .zip, both ways. */
  skillArchive?: {
    /** The zip of one skill (SKILL.md plus its bundled files), or null when there is none. */
    build(name: string): Buffer | null;
    /** Unpacks a zip into the skills folder; answers the name it stored under and its files. */
    import(data: Buffer): { name: string; files: string[] };
    /** Adds (or, without data, removes) one bundled file; answers the skill's files. */
    file(name: string, path: string, data: Buffer | null): { files: string[] };
  };
  /** The newest chats for the Android home-screen widget, with the unread replies of each. */
  widgetChats?(since: string | null): unknown;
  /** Unread notifications for the Android app to post natively while the page is closed. */
  notificationsSync?(since: string | null): unknown;
  /** Chat transcript as CSV, for keeping a copy outside the cloud storage. */
  chatCsv?(chatId?: number): { csv: string; filename: string } | null;
  /** The user's own pictures and models (kept until deleted) and their quota, for upload checks. */
  userMedia?: { usedBytes(): number; quotaBytes(): number };
  /** Notifications after an id, read or not (`GET /api/notifications?afterId=`). */
  notificationsAfter?(afterId: number): unknown;
  /** Native apps' FCM / APNs tokens. */
  nativePush?: {
    register(registration: NativePushRegistration): { device: PushDeviceView; delivering: boolean };
    unregister(token: string): boolean;
    /** What the app needs before it registers: the platforms that work and the WNS remote id. */
    info?(): Promise<unknown>;
  };
  /** Answers a tool's permission request; false when it is no longer waiting. */
  answerPermission?(requestId: string, allow: boolean, scope?: PermissionScope): boolean;
  /** Answers a workflow's approval request; false when it is no longer waiting. */
  decideApproval?(id: number, approved: boolean, note?: string): boolean;
  /** Partial uploads of this running server (chunked upload endpoints). */
  uploads?: UploadSessions;
}

const SCOPES = new Set<PermissionScope>(['once', 'task', 'session', 'always']);

export function toAttachmentView(attachment: Attachment): AttachmentView {
  const { id, kind, name, mime, size, text, caption, deletedAt } = attachment;
  return { id, kind, name, mime, size, text, caption, deletedAt };
}

class HttpError extends Error {
  readonly status: number;
  /** Machine-readable reason, for the speech endpoints' contract. */
  readonly code: string | undefined;

  constructor(status: number, message: string, code?: string) {
    super(message);
    this.status = status;
    this.code = code;
  }
}

function readBody(request: http.IncomingMessage, limit: number): Promise<Buffer> {
  return new Promise((resolve, reject) => {
    const chunks: Buffer[] = [];
    let size = 0;
    const described = limit >= 1024 * 1024 ? `${Math.round(limit / 1024 / 1024)} MB` : `${Math.round(limit / 1024)} KB`;
    request.on('data', (chunk: Buffer) => {
      size += chunk.length;
      if (size > limit) {
        reject(new HttpError(413, `The file is larger than ${described}.`));
        request.destroy();
        return;
      }
      chunks.push(chunk);
    });
    request.on('end', () => resolve(Buffer.concat(chunks)));
    request.on('error', reject);
  });
}

/** Types a browser may show in place. Anything else is only ever offered as a download. */
const INLINE = /^(image\/(png|jpeg|webp|gif)|audio\/[\w.+-]+|video\/(webm|mp4|ogg|quicktime)|application\/pdf)$/;

/** A webhook call is a small event, not a file upload. */
const MAX_WEBHOOK_BYTES = 256 * 1024;

function sendBytes(response: http.ServerResponse, data: Buffer, mime: string, name?: string): void {
  const inline = INLINE.test(mime);
  response.writeHead(200, {
    'content-type': inline ? mime : 'application/octet-stream',
    'content-length': data.length,
    'cache-control': 'private, max-age=3600',
    'x-content-type-options': 'nosniff',
    // Uploaded content must never run as a page of this origin.
    'content-security-policy': "default-src 'none'; sandbox",
    ...(name
      ? { 'content-disposition': `${inline ? 'inline' : 'attachment'}; filename*=UTF-8''${encodeURIComponent(name)}` }
      : {}),
  });
  response.end(data);
}

function sendJson(response: http.ServerResponse, status: number, body: unknown): void {
  response.writeHead(status, { 'content-type': 'application/json; charset=utf-8', 'cache-control': 'no-store' });
  response.end(JSON.stringify(body));
}


/** Reads a small JSON body (the MCP endpoint reuses it for its requests). */
export async function readJson(request: http.IncomingMessage): Promise<Record<string, unknown>> {
  const raw = (await readBody(request, 2 * 1024 * 1024)).toString('utf8').trim();
  if (!raw) return {};
  let parsed: unknown;
  try {
    parsed = JSON.parse(raw);
  } catch {
    throw new HttpError(400, 'The request body must be JSON.');
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) throw new HttpError(400, 'The request body must be a JSON object.');
  return parsed as Record<string, unknown>;
}

/** A speech request is text and a few settings, not a file; the endpoint's contract caps it at 64 KB. */
const MAX_SPEECH_BODY = 64 * 1024;
/** The engines' own limit for one spoken text (the tool's schema says the same). */
const MAX_SPEECH_TEXT = 5000;
/** A voice id is short; anything longer is not one. */
const MAX_VOICE = 200;

/** Only the style fields the contract knows, trimmed; anything else is dropped. */
function speechStyleOf(value: unknown): SpeechStyle | undefined {
  const raw = value && typeof value === 'object' && !Array.isArray(value) ? (value as Record<string, unknown>) : undefined;
  if (!raw) return undefined;
  const style: SpeechStyle = {};
  for (const key of ['emotion', 'tone', 'voice'] as const) {
    const text = typeof raw[key] === 'string' ? (raw[key] as string).trim() : '';
    if (text) style[key] = text.slice(0, MAX_VOICE);
  }
  if (typeof raw.speed === 'number' && Number.isFinite(raw.speed)) style.speed = raw.speed;
  return Object.keys(style).length > 0 ? style : undefined;
}

async function readSpeechBody(request: http.IncomingMessage): Promise<Record<string, unknown>> {
  let raw: Buffer;
  try {
    raw = await readBody(request, MAX_SPEECH_BODY);
  } catch (error) {
    if (error instanceof HttpError && error.status === 413) {
      throw new HttpError(413, 'The request body is larger than 64 KB.', 'text_too_long');
    }
    throw error;
  }
  const text = raw.toString('utf8').trim();
  if (!text) return {};
  let parsed: unknown;
  try {
    parsed = JSON.parse(text);
  } catch {
    throw new HttpError(400, 'The request body must be JSON.', 'invalid_request');
  }
  if (!parsed || typeof parsed !== 'object' || Array.isArray(parsed)) {
    throw new HttpError(400, 'The request body must be a JSON object.', 'invalid_request');
  }
  return parsed as Record<string, unknown>;
}

/** A speech error as the contract sends it: the same message the tool gives, plus a code. */
function speechError(error: unknown): HttpError {
  if (error instanceof SpeechModelMissingError) return new HttpError(409, error.message, 'no_speech_model');
  if (error instanceof SpeechBudgetError) return new HttpError(409, error.message, 'over_budget');
  if (error instanceof SpeechBusyError) return new HttpError(429, error.message, 'busy');
  if (error instanceof SpeechRequestError) return new HttpError(400, error.message, 'invalid_request');
  // The vendor's status and message, never its headers or key: the connectors build these
  // messages from the answer body alone.
  const message = String((error as Error | undefined)?.message ?? error ?? '').replace(/\s+/g, ' ').trim();
  return new HttpError(502, message.slice(0, 500) || 'The speech engine failed.', 'speech_failed');
}

/** A skill folder to move between machines is text and a few assets, not a media library. */
const MAX_SKILL_ARCHIVE_BYTES = 32 * 1024 * 1024;
/** One chunk of a resumable upload: 64-256 KB is the recommended size; a megabyte is the cap. */
const MAX_UPLOAD_CHUNK = 1024 * 1024;
const UPLOAD_CHUNK = 256 * 1024;

/** Turns a finished partial upload into an attachment, once. */
function finishUpload(deps: HttpApiDeps, uploads: UploadSessions, id: string): { done: true; attachment: AttachmentView } {
  // Asked again (the answer to the last chunk was lost on the way): the same attachment.
  const known = uploads.get(id);
  if (known?.result !== undefined) return { done: true, attachment: known.result as AttachmentView };
  const { session, data } = uploads.read(id);
  if (data.length === 0) throw new HttpError(400, 'Nothing was uploaded.');
  try {
    const attachment = toAttachmentView(deps.attachments.save({ name: session.name, mime: session.mime, data, caption: session.caption }));
    uploads.complete(id, attachment);
    return { done: true, attachment };
  } catch (error) {
    if (error instanceof AttachmentQuotaError) throw new HttpError(507, error.message);
    throw error;
  }
}

/**
 * The part of the server that moves bytes: files the user attaches and the agents'
 * pictures. Every request needs the token in an `Authorization: Bearer` header, which a
 * page from another origin cannot send without a CORS preflight this server never answers.
 * Returns false when the path is not part of this API.
 */
export async function handleHttpApi(
  deps: HttpApiDeps,
  request: http.IncomingMessage,
  response: http.ServerResponse,
): Promise<boolean> {
  const url = new URL(request.url ?? '/', 'http://localhost');
  if (!url.pathname.startsWith('/api/')) return false;
  try {
    const [, , resource, ...rest] = url.pathname.split('/').map(decodeURIComponent);

    // Webhooks are called by services that do not have the token; the unguessable key
    // in the path is the credential, and it only exists while the trigger is active.
    if ((resource === 'webhook' || resource === 'workflow') && rest.length === 1) {
      if (!['POST', 'PUT', 'GET'].includes(request.method ?? '')) throw new HttpError(405, 'Method not allowed.');
      let payload = '';
      if (request.method === 'GET') {
        // A GET webhook carries its values in the query string; `secret` is the credential, not data.
        const values: Record<string, string> = {};
        for (const [key, value] of url.searchParams) if (key !== 'secret') values[key] = value;
        payload = JSON.stringify(values);
      } else {
        const raw = (await readBody(request, MAX_WEBHOOK_BYTES)).toString('utf8');
        const type = String(request.headers['content-type'] ?? '').split(';')[0]!.trim().toLowerCase();
        // HTML forms post urlencoded values, not JSON.
        if (type === 'application/x-www-form-urlencoded') {
          const values: Record<string, string> = {};
          for (const [key, value] of new URLSearchParams(raw)) values[key] = value;
          payload = JSON.stringify(values);
        } else payload = raw;
      }
      const header = request.headers['x-mimi-secret'];
      // The header is the credential's place. `?secret=` is accepted only on a GET webhook,
      // where the whole call — key included — is already in the URL by design; on POST/PUT
      // a query string would just end up in proxy and server access logs.
      const secret = (Array.isArray(header) ? header[0] : header) ?? (request.method === 'GET' ? url.searchParams.get('secret') ?? undefined : undefined);
      const reply = await deps.webhook(rest[0]!, payload, secret, request.headers);
      if (reply === null) throw new HttpError(404, 'No such webhook.');
      // content-length, transfer-encoding and connection belong to the server, not the workflow.
      const headers: Record<string, string> = { 'cache-control': 'no-store' };
      for (const [key, value] of Object.entries(reply.headers ?? {})) {
        if (!['content-length', 'transfer-encoding', 'connection'].includes(key.toLowerCase())) headers[key] = value;
      }
      const isText = typeof reply.body === 'string';
      response.writeHead(reply.status, {
        'content-type': reply.contentType ?? (isText ? 'text/plain; charset=utf-8' : 'application/json; charset=utf-8'),
        ...headers,
      });
      response.end(isText ? reply.body : JSON.stringify(reply.body ?? null));
      return true;
    }

    if (!deps.authorized(request)) throw new HttpError(401, 'Missing or wrong token.');

    /** Pictures and models count against the user-media quota, apart from files sent in a chat. */
    const checkMedia = (incomingBytes: number) => {
      if (!deps.userMedia) return;
      const limit = deps.userMedia.quotaBytes();
      if (limit <= 0) return;
      const used = deps.userMedia.usedBytes();
      if (used + incomingBytes <= limit) return;
      const mb = (value: number) => Math.round((value / 1024 / 1024) * 10) / 10;
      throw new HttpError(507, `User media storage is full (${mb(used)} MB of ${mb(limit)} MB). Delete some pictures or raise the quota in Settings.`);
    };

    if (resource === 'speech' && deps.speech) {
      // POST /api/speech {text, agent?, model?, voice?, style?} -> audio bytes.
      // GET  /api/speech/voices?model=provider/model -> the voices of that engine, Thai first.
      if (rest.length === 0 && request.method === 'POST') {
        const body = await readSpeechBody(request);
        const text = typeof body.text === 'string' ? body.text : '';
        if (!text.trim()) throw new HttpError(400, 'text is required.', 'invalid_request');
        if (text.length > MAX_SPEECH_TEXT) {
          throw new HttpError(413, `The text is longer than ${MAX_SPEECH_TEXT} characters.`, 'text_too_long');
        }
        const short = (value: unknown): string | undefined => {
          const text = typeof value === 'string' ? value.trim() : '';
          return text ? text.slice(0, MAX_VOICE) : undefined;
        };
        const agent = short(body.agent);
        const model = short(body.model);
        const voice = short(body.voice);
        const style = speechStyleOf(body.style);
        // The client going away cancels its vendor call once no other request waits for it.
        const controller = new AbortController();
        const gone = () => {
          if (!response.writableEnded) controller.abort();
        };
        response.on('close', gone);
        try {
          const result = await deps.speech.speak({
            text,
            ...(agent ? { agent } : {}),
            ...(model ? { model } : {}),
            ...(voice ? { voice } : {}),
            ...(style ? { style } : {}),
            signal: controller.signal,
          });
          if (response.writableEnded || response.destroyed) return true;
          response.writeHead(200, {
            'content-type': result.mediaType || 'audio/mpeg',
            'content-length': result.audio.byteLength,
            'cache-control': 'no-store',
            'x-mimi-speech-model': result.model,
          });
          response.end(Buffer.from(result.audio));
        } catch (error) {
          // A client that left gets no answer; its call was already aborted.
          if (controller.signal.aborted || response.destroyed) return true;
          throw speechError(error);
        } finally {
          response.off('close', gone);
        }
      } else if (rest.length === 1 && rest[0] === 'voices' && request.method === 'GET') {
        const model = url.searchParams.get('model')?.trim() || undefined;
        const agent = url.searchParams.get('agent')?.trim() || undefined;
        try {
          sendJson(response, 200, await deps.speech.voices({ ...(model ? { model } : {}), ...(agent ? { agent } : {}) }));
        } catch (error) {
          throw speechError(error);
        }
      } else {
        throw new HttpError(404, 'Not found.');
      }
    } else if (resource === 'export' && request.method === 'GET' && deps.chatCsv) {
      const all = rest.length === 1 && rest[0] === 'chats.csv';
      const one = rest.length === 2 && rest[0] === 'chat' && /^\d+\.csv$/.test(rest[1] ?? '');
      if (!all && !one) throw new HttpError(404, 'Not found.');
      const chatId = one ? Number((rest[1] as string).slice(0, -4)) : undefined;
      const out = deps.chatCsv(chatId);
      if (!out) throw new HttpError(404, 'No such chat.');
      response.writeHead(200, {
        'content-type': 'text/csv; charset=utf-8',
        'content-disposition': `attachment; filename="${out.filename}"`,
        'cache-control': 'no-store',
      });
      // Excel on Windows reads Thai correctly only with a UTF-8 byte-order mark.
      response.end(`\uFEFF${out.csv}`);
      return true;
    }

    /** A picture, at ?w= when the client asked and the format can be shrunk (PNG). */
    const wantedWidth = parseImageWidth(url.searchParams.get('w'));
    const sendImage = (data: Buffer, mime: string, name?: string) => {
      if (wantedWidth === undefined) return sendBytes(response, data, mime, name);
      const variant = imageVariant(data, mime, wantedWidth);
      sendBytes(response, variant.data, variant.mime, name);
    };

    if (resource === 'upload' && rest.length > 0) {
      // Chunked, resumable upload (API 3): a phone on a bad link sends the file in pieces
      // and asks how much arrived after every reconnect. The one-shot POST below stays.
      const uploads = deps.uploads;
      if (!uploads) throw new HttpError(404, 'Not found.');
      const [id, part] = rest as [string, string | undefined];
      const sessionView = (session: { id: string; offset: number; name: string; mime: string; size: number | null; result?: unknown }) => ({
        id: session.id,
        offset: session.offset,
        chunkSize: UPLOAD_CHUNK,
        maxChunk: MAX_UPLOAD_CHUNK,
        maxBytes: MAX_ATTACHMENT_BYTES,
        name: session.name,
        mime: session.mime,
        size: session.size,
        done: session.result !== undefined,
        // A finished upload answers with its attachment, so a lost last response costs nothing.
        ...(session.result !== undefined ? { attachment: session.result as AttachmentView } : {}),
      });
      if (request.method === 'POST' && id === 'begin' && part === undefined) {
        const body = /application\/json/i.test(String(request.headers['content-type'] ?? '')) ? await readJson(request) : {};
        const rawSize = body.size ?? url.searchParams.get('size');
        try {
          const session = uploads.begin({
            name: typeof body.name === 'string' ? body.name : (url.searchParams.get('name') ?? undefined),
            mime: typeof body.mime === 'string' ? body.mime : (url.searchParams.get('mime') ?? undefined),
            caption: typeof body.caption === 'string' ? body.caption : (url.searchParams.get('caption') ?? undefined),
            size: rawSize === null || rawSize === undefined || rawSize === '' ? null : Number(rawSize),
          });
          sendJson(response, 200, sessionView(session));
        } catch (error) {
          if (error instanceof UploadTooLarge) throw new HttpError(413, error.message);
          throw error;
        }
      } else if (part === undefined && request.method === 'GET') {
        const session = uploads.get(id);
        if (!session) throw new HttpError(404, 'No such upload (it may have finished or expired).');
        sendJson(response, 200, sessionView(session));
      } else if (part === undefined && request.method === 'PUT') {
        const rawOffset = url.searchParams.get('offset');
        if (rawOffset === null) throw new HttpError(400, 'offset is required: it is where this chunk starts.');
        const offset = Number(rawOffset);
        if (!Number.isInteger(offset) || offset < 0) throw new HttpError(400, 'offset must be a whole number.');
        const chunk = await readBody(request, MAX_UPLOAD_CHUNK);
        if (chunk.length === 0) throw new HttpError(400, 'The chunk is empty.');
        let session;
        try {
          session = uploads.append(id, offset, chunk);
        } catch (error) {
          if (error instanceof UploadConflict) {
            if (!uploads.get(id)) throw new HttpError(404, 'No such upload (it may have finished or expired).');
            sendJson(response, 409, { error: error.message, offset: error.offset });
            return true;
          }
          if (error instanceof UploadTooLarge) throw new HttpError(413, error.message);
          throw error;
        }
        // The size was known: the last chunk finishes the upload here (or already did: a retry).
        if (session.result !== undefined || (session.size !== null && session.offset >= session.size)) sendJson(response, 200, finishUpload(deps, uploads, id));
        else sendJson(response, 200, { id: session.id, offset: session.offset, done: false });
      } else if (part === undefined && request.method === 'DELETE') {
        if (!uploads.cancel(id)) throw new HttpError(404, 'No such upload.');
        sendJson(response, 200, { ok: true });
      } else if (part === 'finish' && request.method === 'POST') {
        sendJson(response, 200, finishUpload(deps, uploads, id));
      } else {
        throw new HttpError(404, 'Not found.');
      }
    } else if (resource === 'upload' && request.method === 'POST') {
      const data = await readBody(request, MAX_ATTACHMENT_BYTES);
      const rawCaption = request.headers['x-mimi-caption'];
      let caption = '';
      if (typeof rawCaption === 'string') {
        try {
          caption = decodeURIComponent(rawCaption);
        } catch {
          caption = rawCaption;
        }
      }
      const attachment = (() => {
        try {
          return deps.attachments.save({
            name: url.searchParams.get('name') ?? 'file',
            mime: String(request.headers['content-type'] ?? 'application/octet-stream').split(';')[0]!.trim(),
            data,
            caption,
          });
        } catch (error) {
          if (error instanceof AttachmentQuotaError) throw new HttpError(507, error.message);
          throw error;
        }
      })();
      sendJson(response, 200, toAttachmentView(attachment));
    } else if (resource === 'backups' && request.method === 'GET' && rest.length === 1 && deps.backupsDir) {
      const name = rest[0]!;
      if (!/^mimi-backup-[\w-]+\.tar\.gz$/.test(name)) throw new HttpError(404, 'No such backup.');
      const file = path.join(deps.backupsDir, name);
      if (!fs.existsSync(file)) throw new HttpError(404, 'No such backup.');
      response.writeHead(200, {
        'content-type': 'application/gzip',
        'content-length': fs.statSync(file).size,
        'content-disposition': `attachment; filename="${name}"`,
        'cache-control': 'no-store',
      });
      fs.createReadStream(file).pipe(response);
    } else if (resource === 'skill-archive' && deps.skillArchive) {
      // GET /api/skill-archive/<name> -> the skill's folder as a zip. POST /api/skill-archive
      // (body = a zip) unpacks it as a skill: SKILL.md plus everything the skill bundles.
      if (rest.length === 1 && request.method === 'GET') {
        const data = deps.skillArchive.build(rest[0]!);
        if (!data) throw new HttpError(404, `No skill "${rest[0]}".`);
        sendBytes(response, data, 'application/zip', `${rest[0]}.zip`);
      } else if (rest.length === 0 && request.method === 'POST') {
        const data = await readBody(request, MAX_SKILL_ARCHIVE_BYTES);
        sendJson(response, 200, { ok: true, ...deps.skillArchive.import(data) });
      } else {
        throw new HttpError(404, 'Not found.');
      }
    } else if (resource === 'skill-file' && deps.skillArchive && rest.length === 1 && (request.method === 'POST' || request.method === 'DELETE')) {
      // POST /api/skill-file/<name>?path=references/x.md (body = the file); DELETE takes it away.
      const data = request.method === 'POST' ? await readBody(request, MAX_SKILL_ARCHIVE_BYTES) : null;
      try {
        sendJson(response, 200, { ok: true, ...deps.skillArchive.file(rest[0]!, url.searchParams.get('path') ?? '', data) });
      } catch (error) {
        throw new HttpError(400, (error as Error).message);
      }
    } else if (resource === 'widget' && request.method === 'GET' && rest.length === 0 && deps.widgetChats) {
      sendJson(response, 200, deps.widgetChats(url.searchParams.get('since')));
    } else if (resource === 'notifications' && request.method === 'GET' && rest.length === 0 && deps.notificationsSync) {
      // The Android app polls this while the page is closed and posts native notifications.
      // `afterId` (native apps): everything newer than that id, read or not, oldest first.
      const afterId = url.searchParams.get('afterId');
      if (afterId !== null && deps.notificationsAfter) {
        const value = Number(afterId);
        if (!Number.isInteger(value) || value < 0) throw new HttpError(400, 'afterId must be a whole number.');
        sendJson(response, 200, deps.notificationsAfter(value));
      } else {
        sendJson(response, 200, deps.notificationsSync(url.searchParams.get('since')));
      }
    } else if (resource === 'push' && request.method === 'GET' && rest[0] === 'info' && rest.length === 1 && deps.nativePush?.info) {
      // GET /api/push/info -> { platforms: ["fcm"|"apns"|"wns"…], wnsRemoteId? }
      sendJson(response, 200, await deps.nativePush.info());
    } else if (resource === 'push' && request.method === 'POST' && rest.length === 1 && deps.nativePush) {
      const body = await readJson(request);
      if (rest[0] === 'register') {
        sendJson(response, 200, { ok: true, ...deps.nativePush.register(body as unknown as NativePushRegistration) });
      } else if (rest[0] === 'unregister') {
        sendJson(response, 200, { ok: true, removed: deps.nativePush.unregister(String(body.token ?? '')) });
      } else {
        throw new HttpError(404, 'Not found.');
      }
    } else if (resource === 'permissions' && request.method === 'POST' && rest.length === 1 && deps.answerPermission) {
      // A notification's "allow" button, while the app has no WebSocket open.
      const body = await readJson(request);
      const scope = typeof body.scope === 'string' && SCOPES.has(body.scope as PermissionScope) ? (body.scope as PermissionScope) : undefined;
      if (!deps.answerPermission(rest[0]!, body.allow === true, scope)) throw new HttpError(404, 'This request is no longer waiting.');
      sendJson(response, 200, { ok: true });
    } else if (resource === 'approvals' && request.method === 'POST' && rest.length === 1 && deps.decideApproval) {
      const body = await readJson(request);
      const id = Number(rest[0]);
      if (!Number.isInteger(id)) throw new HttpError(400, 'An approval id is a number.');
      if (!deps.decideApproval(id, body.approved === true, typeof body.note === 'string' ? body.note : undefined)) {
        throw new HttpError(404, 'This request is no longer waiting (answered, timed out, or the app restarted).');
      }
      sendJson(response, 200, { ok: true });
    } else if (resource === 'files' && request.method === 'GET' && rest.length === 1) {
      const attachment = deps.attachments.get(rest[0]!);
      const file = attachment && !attachment.deletedAt ? deps.attachments.filePath(attachment.id) : undefined;
      if (!attachment || !file) throw new HttpError(attachment?.deletedAt ? 410 : 404, attachment?.deletedAt ? 'This media was removed after the retention period.' : 'No such file.');
      // Streamed with Range answers, so players can seek (AVPlayer needs it to play at all).
      const inline = INLINE.test(attachment.mime);
      if (wantedWidth !== undefined && attachment.kind === 'image') {
        // A phone on a slow link asks for a smaller picture; no Range on a re-encoded one.
        sendImage(fs.readFileSync(file), attachment.mime, attachment.name);
      } else {
        serveFileRange(file, attachment.name, inline ? attachment.mime : 'application/octet-stream', response, request.headers.range, {
          disposition: inline ? 'inline' : 'attachment',
          headers: { 'content-security-policy': "default-src 'none'; sandbox", 'cache-control': 'private, max-age=3600' },
        });
      }
    } else if (resource === 'agent-image' && rest.length === 2 && isImageSlot(rest[1]!)) {
      const [agent, slot] = rest as [string, 'avatar' | 'portrait'];
      if (request.method === 'GET') {
        const image = deps.images.read(agent, slot);
        if (!image) throw new HttpError(404, 'No picture.');
        sendImage(image.data, image.mime);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.agentExists(agent)) throw new HttpError(404, `No agent "${agent}".`);
        if (request.method === 'DELETE') deps.images.remove(agent, slot);
        else {
          const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
          const data = await readBody(request, 8 * 1024 * 1024);
          checkMedia(data.length);
          deps.images.save(agent, slot, mime, data);
        }
        deps.imagesChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'agent-model' && rest.length === 1) {
      const [agent] = rest as [string];
      if (request.method === 'GET') {
        const model = deps.assets.readModel(agent);
        if (!model) throw new HttpError(404, 'No VRM model.');
        sendBytes(response, model, 'model/vrm', `${agent}.vrm`);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.agentExists(agent)) throw new HttpError(404, `No agent "${agent}".`);
        if (request.method === 'DELETE') deps.assets.removeModel(agent);
        else {
          const data = await readBody(request, 128 * 1024 * 1024);
          checkMedia(data.length);
          deps.assets.saveModel(agent, data);
        }
        deps.imagesChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'agent-motions' && rest.length === 1) {
      const [agent] = rest as [string];
      if (request.method !== 'GET') throw new HttpError(405, 'Method not allowed.');
      if (!deps.agentExists(agent)) throw new HttpError(404, `No agent "${agent}".`);
      sendJson(response, 200, { motions: deps.assets.motions(agent) });
    } else if (resource === 'agent-motion' && rest.length === 2) {
      const [agent, name] = rest as [string, string];
      if (request.method === 'GET') {
        const motion = deps.assets.readMotion(agent, name);
        if (!motion) throw new HttpError(404, 'No such motion.');
        sendBytes(response, motion, 'application/octet-stream', `${name}.fbx`);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.agentExists(agent)) throw new HttpError(404, `No agent "${agent}".`);
        if (request.method === 'DELETE') deps.assets.removeMotion(agent, name);
        else {
          const data = await readBody(request, 64 * 1024 * 1024);
          checkMedia(data.length);
          deps.assets.saveMotion(agent, AgentAssets.cleanMotionName(name), data);
        }
        deps.imagesChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'sprite' && rest.length === 3) {
      // /api/sprite/<outfit|agent>/<id>/<emoji key>
      const [scope, id, key] = rest as [string, string, string];
      const set = scope === 'outfit' ? deps.wardrobe.sprites(id) : scope === 'agent' && deps.agentExists(id) ? deps.images.sprites(id) : undefined;
      if (!set) throw new HttpError(404, `No ${scope === 'outfit' ? 'outfit' : 'agent'} "${id}".`);
      if (request.method === 'GET') {
        const image = set.read(key);
        if (!image) throw new HttpError(404, 'No picture.');
        sendImage(image.data, image.mime);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (request.method === 'DELETE') set.remove(key);
        else {
          const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
          const data = await readBody(request, 8 * 1024 * 1024);
          checkMedia(data.length);
          set.save(key, mime, data);
        }
        if (scope === 'outfit') deps.wardrobeChanged();
        else deps.imagesChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'gallery' && rest.length >= 1 && rest.length <= 3) {
      // POST /api/gallery/<agent>?title=&tags=&description=  adds a picture (body = the image)
      // GET  /api/gallery/<agent>/<id>[/thumb]               the picture or its preview
      // POST /api/gallery/<agent>/<id>/thumb                 a JPEG preview made by the client
      const [agent, id, part] = rest as [string, string | undefined, string | undefined];
      if (!deps.agentExists(agent)) throw new HttpError(404, `No agent "${agent}".`);
      const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
      if (id === undefined) {
        if (request.method !== 'POST') throw new HttpError(405, 'Method not allowed.');
        const data = await readBody(request, 12 * 1024 * 1024);
        checkMedia(data.length);
        const item = deps.gallery.add(agent, {
          title: url.searchParams.get('title') ?? '',
          tags: (url.searchParams.get('tags') ?? '').split(','),
          description: url.searchParams.get('description') ?? '',
          mime,
          data,
          source: 'user',
        });
        deps.galleryChanged(agent);
        sendJson(response, 200, item);
      } else if (request.method === 'GET' && (part === undefined || part === 'thumb')) {
        const image = deps.gallery.readImage(agent, id, part === 'thumb');
        if (!image) throw new HttpError(404, 'No picture.');
        sendImage(image.data, image.mime);
      } else if (request.method === 'POST' && part === 'thumb') {
        const data = await readBody(request, 512 * 1024);
        checkMedia(data.length);
        deps.gallery.saveThumb(agent, id, mime, data);
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'chat-background' && rest.length === 0 && request.method === 'POST') {
      // A chat's own upload: one store item no Hub choice names, so it stays out of the scene list.
      const chatId = Number(url.searchParams.get('chat'));
      if (!Number.isInteger(chatId) || chatId <= 0) throw new HttpError(400, 'A chat id is required.');
      const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
      const data = await readBody(request, 12 * 1024 * 1024);
      checkMedia(data.length);
      const id = `chatbg-${chatId}-${Date.now().toString(36)}${Math.random().toString(36).slice(2, 5)}`;
      deps.backgrounds.save({ id, name: url.searchParams.get('name') ?? 'Chat background' });
      try {
        deps.backgrounds.saveImage(id, mime, data);
      } catch (error) {
        deps.backgrounds.remove(id);
        throw error;
      }
      deps.backgroundsChanged();
      sendJson(response, 200, { id });
    } else if (resource === 'background-image' && rest.length === 1) {
      const id = rest[0]!;
      if (request.method === 'GET') {
        const image = deps.backgrounds.readImage(id);
        if (!image) throw new HttpError(404, 'No picture.');
        sendImage(image.data, image.mime);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.backgrounds.has(id)) throw new HttpError(404, `No background "${id}".`);
        if (request.method === 'DELETE') deps.backgrounds.removeImage(id);
        else {
          const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
          const data = await readBody(request, 12 * 1024 * 1024);
          checkMedia(data.length);
          deps.backgrounds.saveImage(id, mime, data);
        }
        deps.backgroundsChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'wardrobe-model' && rest.length === 1) {
      const id = rest[0]!;
      if (request.method === 'GET') {
        const model = deps.wardrobe.readModel(id);
        if (!model) throw new HttpError(404, 'No VRM model.');
        sendBytes(response, model, 'model/vrm', `${id}.vrm`);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.wardrobe.has(id)) throw new HttpError(404, `No outfit "${id}".`);
        if (request.method === 'DELETE') deps.wardrobe.removeModel(id);
        else {
          const data = await readBody(request, 128 * 1024 * 1024);
          checkMedia(data.length);
          deps.wardrobe.saveModel(id, data);
        }
        deps.wardrobeChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else if (resource === 'wardrobe-image' && rest.length === 1) {
      const id = rest[0]!;
      if (request.method === 'GET') {
        const image = deps.wardrobe.readImage(id);
        if (!image) throw new HttpError(404, 'No picture.');
        sendImage(image.data, image.mime);
      } else if (request.method === 'POST' || request.method === 'DELETE') {
        if (!deps.wardrobe.has(id)) throw new HttpError(404, `No outfit "${id}".`);
        if (request.method === 'DELETE') deps.wardrobe.removeImage(id);
        else {
          const mime = String(request.headers['content-type'] ?? '').split(';')[0]!.trim();
          const data = await readBody(request, 8 * 1024 * 1024);
          checkMedia(data.length);
          deps.wardrobe.saveImage(id, mime, data);
        }
        deps.wardrobeChanged();
        sendJson(response, 200, { ok: true });
      } else {
        throw new HttpError(405, 'Method not allowed.');
      }
    } else {
      throw new HttpError(404, 'Not found.');
    }
  } catch (error) {
    const status = error instanceof HttpError ? error.status : 400;
    if (!response.headersSent) {
      sendJson(
        response,
        status,
        error instanceof HttpError && error.code ? { error: error.message, code: error.code } : { error: (error as Error).message },
      );
    } else response.destroy();
  }
  return true;
}
