import fs from 'node:fs';
import os from 'node:os';
import { isAlwaysAskTool, type PcMessage, type PcRequest, type ToolDefinition } from '@mimi/shared';
import { pcInternalTools, pcTools } from './index.ts';
import { LocalConsent } from './local-consent.ts';
import { isJobId, JOB_TOOLS, type JobEndReason, type JobGrant, JobGrants, jobMinutes, oneLine } from './job-grants.ts';
import { backgroundOwner, stopBackgroundOf } from './tools/background.ts';
import { programOverlap } from './program-folder.ts';
import { type Remembered, RememberStore } from './remembered.ts';
import { checkGrant, confine, type Confinement, CONFINED_GIT_TOOLS, CONFINED_PC_TOOLS, foldersForTool, gitWriteRefusal, PRIVATE_SHELL_TOOLS, workspacesProblem } from './tools/isolation.ts';
import { resolveAllowedPath } from './tools/path-guard.ts';
import { isOrganizerReadOnly } from './tools/organize.ts';

export interface PcAgentOptions {
  /** WebSocket URL of the core, e.g. wss://my-core.example/ws */
  url: string;
  token: string;
  /** Folders this machine lets the agents touch. Enforced here, whatever the core asks for. */
  allowedDirs: string[];
  name?: string;
  tools?: ToolDefinition<any>[];
  /**
   * Offer the tools that act with the full rights of the OS account (run_shell, stop_process,
   * power, MCP servers on this machine). The folder allowlist cannot fence those in. Default true.
   */
  shell?: boolean;
  /** Reconnect with backoff after the connection drops. Default true. */
  reconnect?: boolean;
  /**
   * Asks on this machine before every non-read tool (default: native dialog). Pass false
   * only for a machine whose owner accepted that the core's prompt is enough.
   */
  consent?: LocalConsent | boolean;
  /** The unattended jobs this machine allows right now changed (the desktop app offers to stop them). */
  onJobs?: (jobs: JobGrant[]) => void;
  /**
   * Where "do not ask again" is kept. Without it, or when the agents' file tools could reach that
   * file, the question offers no such tick and every earlier one is ignored.
   */
  rememberFile?: string;
  /** What is remembered changed (the desktop app lists it and can take it back). */
  onRemembered?: (entries: Remembered[]) => void;
  log?: (line: string) => void;
}

const MAX_BACKOFF_MS = 30_000;
/** Handled by the agent itself: they make and end the permission of an unattended job. */
const JOB_CONTROL = new Set(['job_open', 'job_close', 'job_status']);

/**
 * Runs on the user's PC and dials out to the core, so no port has to be opened on
 * the machine. The core sends tool calls down the socket; this process validates
 * them, enforces the folder allowlist and answers with the result.
 */
export class PcAgent {
  private readonly options: PcAgentOptions;
  private readonly tools: Map<string, ToolDefinition<any>>;
  private readonly consent: LocalConsent | null;
  private readonly jobs: JobGrants;
  private readonly remembered: RememberStore | undefined;
  /** A job needs commands to build what it writes, so a machine without them offers none. */
  private readonly jobsOffered: boolean;
  private socket: WebSocket | null = null;
  private stopped = false;
  private backoffMs = 1000;
  private retry: NodeJS.Timeout | undefined;

  constructor(options: PcAgentOptions) {
    this.options = options;
    // Plus the tools only the core's own services use (MCP servers on this machine, vault fills).
    const shell = options.shell !== false;
    const offered = [...(options.tools ?? pcTools), ...pcInternalTools].filter((tool) => shell || tool.risk !== 'shell');
    this.tools = new Map(offered.map((tool) => [tool.name, tool]));
    this.jobsOffered = shell && this.tools.has('run_shell');
    this.jobs = new JobGrants({
      ended: (grant, reason) => {
        stopBackgroundOf(grant.jobId);
        this.log(`job "${grant.title}" may no longer work unattended (${reason})`);
        this.send({ type: 'job-ended', jobId: grant.jobId, reason });
      },
      changed: (list) => options.onJobs?.(list),
    });
    if (options.rememberFile && RememberStore.usable(options.rememberFile, options.allowedDirs)) {
      this.remembered = new RememberStore({ file: options.rememberFile, server: options.url, changed: (list) => options.onRemembered?.(list) });
      options.onRemembered?.(this.remembered.list());
    } else if (options.rememberFile) {
      this.log('"do not ask again" is off: an allowed folder holds the file it would be kept in');
    }
    this.consent =
      options.consent === false ? null : options.consent instanceof LocalConsent ? options.consent : new LocalConsent();
    // A question waiting on this computer's screen is reported to the core, which tells the phone.
    this.consent?.setObserver({
      pending: (request, timeoutMs) =>
        this.send({
          type: 'consent-pending',
          id: request.id,
          tool: request.tool,
          risk: request.risk,
          summary: request.summary,
          agent: request.agent ?? '',
          thread: request.thread ?? '',
          ...(request.taskId ? { taskId: request.taskId } : {}),
          timeoutMs,
        }),
      resolved: (request, outcome) => this.send({ type: 'consent-resolved', id: request.id, outcome }),
    });
  }

  /** The tools this PC offers the core. */
  offered(): string[] {
    return [...this.tools.keys(), ...(this.jobsOffered ? JOB_CONTROL : [])];
  }

  /** The stop button on this computer: takes the permission away and kills what the job is running. */
  stopJob(jobId: string, reason: JobEndReason = 'stopped'): boolean {
    return this.jobs.end(jobId, reason);
  }

  /** The tray's "forget": one remembered answer, or all of them. */
  forgetRemembered(id?: string): void {
    this.remembered?.forget(id);
  }

  private log(line: string): void {
    this.options.log?.(line);
  }

  start(): void {
    this.stopped = false;
    this.connect();
  }

  stop(): void {
    this.stopped = true;
    // Quitting is not the owner stopping a job: the core sees the PC go and pauses it. The grants are gone with this process.
    this.jobs.endAll('closed');
    clearTimeout(this.retry);
    this.socket?.close();
    this.socket = null;
  }

  private send(message: PcMessage): void {
    if (this.socket?.readyState === WebSocket.OPEN) this.socket.send(JSON.stringify(message));
  }

  private connect(): void {
    const socket = new WebSocket(this.options.url);
    this.socket = socket;

    socket.addEventListener('open', () => {
      this.backoffMs = 1000;
      this.log(`connected to ${this.options.url}`);
      this.send({
        type: 'hello',
        role: 'pc',
        token: this.options.token,
        name: this.options.name ?? os.hostname(),
        allowedDirs: this.options.allowedDirs,
        tools: this.offered(),
        jobs: this.jobsOffered,
        consent: this.consent !== null,
        // This agent confines a private agent's calls to that agent's folders.
        workspaces: true,
        // And it can give an agent a browser profile of its own.
        browserProfiles: true,
      });
    });

    socket.addEventListener('message', (event) => {
      let request: PcRequest;
      try {
        request = JSON.parse(String(event.data)) as PcRequest;
      } catch {
        return;
      }
      if (request?.type === 'tool-exec') void this.execute(request);
    });

    socket.addEventListener('close', (event) => {
      if (this.socket === socket) this.socket = null;
      if (event.code === 4003) {
        this.log('the core rejected the token; check MIMI_TOKEN');
        return;
      }
      if (this.stopped || this.options.reconnect === false) return;
      this.log(`disconnected; retrying in ${Math.round(this.backoffMs / 1000)}s`);
      this.retry = setTimeout(() => this.connect(), this.backoffMs);
      this.backoffMs = Math.min(this.backoffMs * 2, MAX_BACKOFF_MS);
    });

    // A failed connection also emits "close", which schedules the retry.
    socket.addEventListener('error', () => {});
  }

  private async execute(request: PcRequest): Promise<void> {
    const respond = (ok: boolean, output: string) =>
      this.send({ type: 'tool-result', id: request.id, ok, output });

    if (JOB_CONTROL.has(request.tool) && this.jobsOffered) return this.controlJob(request, respond);

    const tool = this.tools.get(request.tool);
    if (!tool) return respond(false, `This PC agent has no tool "${request.tool}".`);
    // Narrow only: the core names the agent, never a folder. This machine works the folders out
    // under its own ALLOWED_DIRS and checks they are inside them, so a request can take reach
    // away and never add to it. Checked before the consent question.
    let confinement: Confinement | undefined;
    if (request.workspace !== undefined) {
      // Commands only when this agent's shell policy says so. This machine's own limits still
      // apply to them (MIMI_PC_SHELL, the question on this screen).
      // Reading git only with a working folder: that repository is the one it reads.
      const readsRepo = CONFINED_GIT_TOOLS.has(tool.name) && Boolean(request.workingFolder);
      if (!CONFINED_PC_TOOLS.has(tool.name) && !readsRepo && !(request.workspaceShell === true && PRIVATE_SHELL_TOOLS.has(tool.name))) {
        return respond(false, `"${tool.name}" can reach outside an agent's own folder, so this computer does not run it for "${request.workspace}".`);
      }
      try {
        const base = this.options.allowedDirs[0];
        if (!base) throw new Error('No folders are allowed on this computer.');
        const asked = Array.isArray(request.workspaceFolders) ? request.workspaceFolders : [];
        confinement = confine(base, String(request.workspace), {
          allowedDirs: this.options.allowedDirs,
          sharedRead: request.workspaceSharedRead === true,
          ...(request.workingFolder ? { workingFolder: String(request.workingFolder) } : {}),
          folders: asked.map((grant) => ({ path: String(grant?.path ?? ''), access: grant?.access === 'write' ? 'write' : 'read' })),
        });
        // A grant this computer cannot give stops the call: working without it would look like
        // the files were not there.
        if (confinement.problems.length > 0) {
          throw new Error(`This computer cannot give "${request.workspace}" a folder it was granted: ${confinement.problems.join('; ')}. Change the agent's folders, or allow it on this computer.`);
        }
        for (const folder of [...confinement.allowedDirs, ...confinement.readOnlyDirs]) resolveAllowedPath(folder, this.options.allowedDirs);
      } catch (error) {
        return respond(false, (error as Error).message);
      }
    }
    // For an agent without a private folder, a working folder only changes where relative
    // paths start, and only to a folder this computer already allows.
    let working: string | undefined;
    if (request.workspace === undefined && request.workingFolder !== undefined) {
      const base = this.options.allowedDirs[0];
      const checked = base ? checkGrant(base, { path: String(request.workingFolder), access: 'write' }, this.options.allowedDirs) : { problem: 'no folders are allowed' };
      if ('problem' in checked) {
        return respond(false, `This computer cannot use the working folder of "${request.agent}": ${checked.problem}. Change it on the agent's page, or allow it on this computer.`);
      }
      working = checked.folder;
    }
    if (confinement) {
      const refused = gitWriteRefusal(tool.name, request.input, confinement);
      if (refused) return respond(false, refused);
    }
    const parsed = tool.inputSchema.safeParse(request.input);
    if (!parsed.success) return respond(false, `Invalid input for ${request.tool}.`);

    this.log(`${request.agent}: ${tool.summarize(parsed.data)}`);
    // An organizer plan/verify only reads the folder and writes its own journal; the
    // apply (journal, dry_run false) is the call that changes the user's files.
    const localRisk =
      tool.name === 'organize_files' && isOrganizerReadOnly(parsed.data as { journal?: string; dry_run?: boolean; verify?: boolean })
        ? 'read'
        : tool.risk;
    // An unattended job: only this machine's own grant answers for the call, and it keeps the call
    // inside the job's folder. Naming a job this machine did not allow gets nothing.
    let job: JobGrant | undefined;
    if (request.job !== undefined && localRisk !== 'read') {
      job = isJobId(request.job) ? this.jobs.get(request.job) : undefined;
      if (!job) return respond(false, 'E-JOB-GRANT: this computer has not allowed this job to work unattended, or that permission has ended. Nothing was run.');
    } else if (request.job !== undefined && isJobId(request.job)) {
      job = this.jobs.get(request.job);
    }
    // Tools outside the job's list, tools that always ask, and a command of someone else are asked about as usual.
    const covered =
      job !== undefined &&
      !confinement &&
      JOB_TOOLS.has(tool.name) &&
      !isAlwaysAskTool(tool.name) &&
      (tool.name !== 'shell_stop' || backgroundOwner((parsed.data as { pid: number }).pid) === job.jobId);

    // The folders the call will run with: what is remembered is worked out with the same ones.
    const reach = job && !confinement
      ? jobFolders(job, working)
      : confinement
        ? foldersForTool(confinement, tool.name)
        : working ? [working, ...this.options.allowedDirs] : this.options.allowedDirs;
    // A repository's `.git` holds hooks and settings that run programs, so a write there is asked about each time.
    const intoGit = Boolean(gitWriteRefusal(tool.name, request.input, { allowedDirs: working ? [working, ...this.options.allowedDirs] : this.options.allowedDirs, readOnlyDirs: [] }));
    const offer =
      covered || intoGit || !this.consent
        ? undefined
        : this.remembered?.offer(tool.name, parsed.data, reach, job || confinement ? undefined : request.projectRoots);
    const before = offer !== undefined && this.remembered!.covers(offer);

    const allowed = covered || before || (await this.consent?.allow({
      id: request.id,
      tool: tool.name,
      risk: localRisk,
      summary: tool.summarize(parsed.data),
      traceId: request.traceId,
      agent: request.agent,
      thread: request.thread,
      ...(request.taskId ? { taskId: request.taskId } : {}),
      ...(intoGit ? { fresh: true } : {}),
      ...(offer ? { remember: { kind: offer.entry.kind, target: offer.entry.kind === 'file' ? offer.entry.target : offer.entry.cwd! } } : {}),
    }));
    if (allowed === false) {
      return respond(
        false,
        this.consent?.outcomeOf(request.id) === 'timeout'
          ? 'Nobody answered the permission question on this computer in time, so the action was not run. Ask the user to be at the PC, then try again.'
          : 'The user denied this action on this computer.',
      );
    }

    this.remembered?.noteCall(tool.name, localRisk, parsed.data, reach);
    const ticked = Boolean(offer && allowed && !before && this.consent?.takeRemember(request.id));
    if (ticked) this.remembered!.add(offer!);

    try {
      const output = await tool.execute(parsed.data, {
        traceId: request.traceId,
        thread: request.thread,
        agent: request.agent,
        ...(request.taskId ? { taskId: request.taskId } : {}),
        ...(request.browserProfile === undefined ? {} : { browserProfile: String(request.browserProfile) }),
        ...(job && !confinement ? { jobId: job.jobId, signal: job.signal } : {}),
        ...(job && !confinement
          ? { allowedDirs: reach }
          : confinement
          ? {
              allowedDirs: reach,
              readOnlyDirs: confinement.readOnlyDirs,
              sharedDir: confinement.sharedDir,
              workspace: request.workspace,
              ...(confinement.working ? { workingFolder: confinement.working } : {}),
            }
          : {
              allowedDirs: reach,
              ...(request.projectRoots?.length ? { projectRoots: request.projectRoots } : {}),
            }),
      });
      if (offer && (before || ticked)) this.remembered!.settle(offer);
      respond(true, output);
    } catch (error) {
      if (offer && (before || ticked)) this.remembered!.settle(offer);
      respond(false, (error as Error).message);
    }
  }

  /** `job_open` asks on this screen; `job_close` only takes away; `job_status` only reads. */
  private async controlJob(request: PcRequest, respond: (ok: boolean, output: string) => void): Promise<void> {
    const input = (request.input ?? {}) as { jobId?: unknown; folder?: unknown; title?: unknown; minutes?: unknown };
    if (!isJobId(input.jobId)) return respond(false, 'A job needs an id.');
    const jobId = input.jobId;
    const state = (grant: JobGrant | undefined) =>
      JSON.stringify(grant ? { open: true, folder: grant.folder, expiresAt: new Date(grant.expiresAt).toISOString() } : { open: false });
    if (request.tool === 'job_status') return respond(true, state(this.jobs.get(jobId)));
    if (request.tool === 'job_close') {
      this.jobs.end(jobId, 'closed');
      return respond(true, state(undefined));
    }

    let folder: string;
    try {
      folder = resolveAllowedPath(String(input.folder ?? ''), this.options.allowedDirs);
      if (!fs.statSync(folder).isDirectory()) throw new Error('not a folder');
    } catch (error) {
      return respond(false, `This computer cannot use that folder for the job: ${(error as Error).message}`);
    }
    const mimi = programOverlap(folder);
    if (mimi) return respond(false, `E-JOB-FOLDER: "${folder}" holds or is inside Mimi's own program ("${mimi}"). A job may not work there.`);
    const reaches = workspacesProblem(folder, this.options.allowedDirs[0]!);
    if (reaches) return respond(false, `E-JOB-FOLDER: "${folder}": ${reaches}.`);
    // The same job in the same folder is still allowed: no second question, and no extra time.
    const live = this.jobs.get(jobId);
    if (live && live.folder === folder) return respond(true, state(live));

    const title = oneLine(input.title) || jobId;
    const minutes = jobMinutes(input.minutes);
    this.log(`asking: may "${title}" work unattended in ${folder} for ${minutes} minutes?`);
    const outcome = this.consent
      ? await this.consent.askJob({
          id: request.id,
          tool: 'job_open',
          risk: 'shell',
          summary: `ให้ Mimi ทำงาน "${title}" เองใน ${folder}`,
          traceId: request.traceId,
          agent: request.agent,
          thread: request.thread,
          job: { title, folder, minutes },
        })
      : 'allowed';
    if (outcome === 'timeout') return respond(false, 'E-JOB-TIMEOUT: nobody answered the question on this computer in time. Nothing was allowed.');
    if (outcome !== 'allowed') return respond(false, 'E-JOB-DENIED: the user said no on this computer.');
    respond(true, state(this.jobs.open({ jobId, folder, title, minutes })));
  }
}

/** Inside a job's grant the tools reach the job's folder and nothing else; a working folder inside it comes first. */
function jobFolders(job: JobGrant, working: string | undefined): string[] {
  if (working) {
    try {
      resolveAllowedPath(working, [job.folder]);
      return [working, job.folder];
    } catch {
      // outside the job: the job's folder it is
    }
  }
  return [job.folder];
}
