import { pcTools } from '@mimi/pc-agent';
import type { AgentCatalog } from '../agents/loader.ts';
import type { ChatStore } from '../chat/chat-store.ts';
import { createSessionTools } from '../chat/session-tools.ts';
import type { MemoStore, StatusStore } from '../chat/state-store.ts';
import { createStateTools } from '../chat/state-tools.ts';
import { createPlanTools, createTodoTools } from '../chat/plan-tools.ts';
import type { CodeSessionStore } from '../chat/code-session-store.ts';
import type { PlanFiles } from '../chat/plan-files.ts';
import { createPlanWriteTool } from '../chat/plan-write-tool.ts';
import type { MessagesRepo } from '../db/messages-repo.ts';
import type { KnowledgeStore } from '../knowledge/store.ts';
import { createKnowledgeTools } from '../knowledge/tools.ts';
import type { GalleryStore } from '../gallery/gallery-store.ts';
import { createGalleryTools } from '../gallery/gallery-tools.ts';
import { createProfileTools } from '../profile/tools.ts';
import type { UserProfileStore } from '../profile/user-profile.ts';
import type { TimeZoneSource } from '../timezone.ts';
import type { GoogleAuth } from '../google/auth.ts';
import { createSheetTools } from '../google/sheets.ts';
import { createGoogleTools } from '../google/tools.ts';
import type { MemoryStore } from '../memory/store.ts';
import type { MicrosoftAuth } from '../microsoft/auth.ts';
import { createDriveTools } from '../microsoft/drive.ts';
import { createMicrosoftTools } from '../microsoft/tools.ts';
import type { MailWatch } from '../notify/mail-watch.ts';
import { createMailTools } from '../mail/tools.ts';
import { createTriggerTools } from '../scheduler/trigger-tools.ts';
import type { TriggerStore } from '../scheduler/triggers.ts';
import { createSkillAuthorTools, type SkillAuthorDeps } from '../skills/author-tools.ts';
import { createSkillTool, createSkillFileTool, type Skill } from '../skills/skills.ts';
import { createCardTools } from './card-tools.ts';
import { createDocumentTools } from './document-tools.ts';
import { createMailAttachmentTools } from './mail-attachments.ts';
import { createMediaTools, type MediaToolDeps } from './media-tools.ts';
import { createMemoryTools } from './memory-tools.ts';
import { ToolRegistry } from './registry.ts';
import { createWakeTools } from './wake-tools.ts';
import { createNotifyTools, type NotifyUser } from '../notify/notify-tools.ts';
import { createAskWebTool, type AskWebDeps } from './ask-web.ts';
import { createBrowserLoginTool } from './browser-login-tools.ts';
import type { ModelSelection } from '../providers/routing.ts';
import { createMapTools } from './map-tools.ts';
import type { OwnSearchService } from './search-services.ts';
import { createWebTools, type WebModelDeps } from './web-tools.ts';

/** Tools that show a card about things on the web; `core.ts` offers them to agents written before they existed. */
export const CARD_TOOL_NAMES: readonly string[] = ['map_search', 'show_comparison'];

export interface ToolServices {
  memory: MemoryStore;
  messages: MessagesRepo;
  triggers: TriggerStore;
  agents: AgentCatalog;
  google: GoogleAuth;
  microsoft: MicrosoftAuth;
  /** Picks the auth of an OAuth account by id (`undefined` = the default account); without it the single `google` auth is used. */
  googleFor?: (account?: string) => GoogleAuth;
  microsoftFor?: (account?: string) => MicrosoftAuth;
  /** IMAP / POP3 / SMTP accounts from Hub → บัญชี → กล่องเมล; without it those tools are not offered. */
  mail?: () => MailWatch;
  /** API keys of the web tools, by environment variable name; read at call time. */
  key?: (name: string) => string | undefined;
  /** The search services the user added, with their keys; read at call time. */
  searchServices?: () => OwnSearchService[];
  /** A function is asked on every call, so skills added in the app are found without a restart. */
  skills: Skill[] | (() => Skill[]);
  /** Lets any agent write a skill file (skill_create); without it the tool is not offered. */
  skillAuthor?: SkillAuthorDeps;
  chats: ChatStore;
  status: StatusStore;
  memos: MemoStore;
  timezone: TimeZoneSource;
  /** Knowledge bases; without one the knowledge_search tool is not offered. */
  knowledge?: KnowledgeStore;
  /** Situation galleries; without one the gallery tools are not offered. */
  gallery?: GalleryStore;
  /** The user's profile; without it the profile_update tool is not offered. */
  profile?: UserProfileStore;
  /** Reads a document in the allowed folders as text (read_document). */
  readDocument?: (path: string, agent: string, allowedDirs: string[]) => Promise<string>;
  /** Sending and making files (send_file, generate_image, text_to_speech, generate_video). */
  media?: MediaToolDeps;
  /** Posts to the agent's chat and notifies the user (notify_user); without it the tool is not offered. */
  notifyUser?: NotifyUser;
  /** The plan files of Code sessions (plan_write); without it the tool is not offered. */
  planWrite?: { files: PlanFiles; sessions: CodeSessionStore };
  /** Whether a PC agent is connected, read at call time; the web tools' errors follow it (WP5 5a). */
  pcOnline?: () => boolean;
  /**
   * The web digest model (`web_model`, WP5 5c) the web tools answer page questions with.
   * Without it `web_fetch` returns raw markdown; when the media deps are present their model
   * service, usage log and budget check are reused (the same wiring as `services.media`).
   */
  web?: WebModelDeps;
  /**
   * Wiring for `ask_web` (WP5 5d): the lazy agent-loop deps and the shared trace budget
   * the hand-less sub-turn runs on. Supplied by `createCore` once its loop deps exist;
   * without it the tool is not registered at all.
   */
  askWeb?: Pick<AskWebDeps, 'baseDeps' | 'budgetFor'>;
}

/** Every tool an agent file may list. The mesh tools (send_to, reply) are added per run. */
export function createToolRegistry(services: ToolServices): ToolRegistry {
  const webModel =
    services.web ??
    (services.media
      ? { models: services.media.models, modelsOf: services.media.modelsOf, usage: services.media.usage, budgetCheck: services.media.budgetCheck }
      : undefined);
  const webToolOptions: Parameters<typeof createWebTools>[0] = {
    key: services.key ?? ((name) => process.env[name]),
    ...(services.searchServices ? { searchServices: services.searchServices } : {}),
    ...(services.pcOnline ? { pcOnline: services.pcOnline } : {}),
    ...(webModel ? { webModel } : {}),
  };
  /**
   * Inner web tools for one `ask_web` call: a fresh pair per call, with the digest wired
   * to the caller's model selection (the sub-turn's temporary name is not a real agent,
   * so `modelsOf` must never be asked for it).
   */
  const modelsOfCaller = (agent: string): ModelSelection => {
    try {
      return (webModel?.modelsOf ?? services.media?.modelsOf ?? (() => ({})))(agent) ?? {};
    } catch {
      return {};
    }
  };
  const makeInnerWebTools = (callerModels: ModelSelection) =>
    createWebTools({
      ...webToolOptions,
      ...(webModel ? { webModel: { ...webModel, modelsOf: () => callerModels } } : {}),
    }).filter((tool) => tool.name === 'web_search' || tool.name === 'web_fetch');
  return new ToolRegistry().register(
    ...pcTools,
    createBrowserLoginTool(),
    ...createMemoryTools(services.memory, services.messages, (agent) =>
      services.chats.sessionsFor(agent, 200).map(({ session }) => session.thread),
    ),
    ...createSessionTools(services.chats, services.messages),
    ...createStateTools(services.status, services.memos),
    ...createTodoTools(services.memos),
    ...createPlanTools(services.memos),
    ...(services.planWrite ? [createPlanWriteTool(services.planWrite.files, services.planWrite.sessions)] : []),
    ...createTriggerTools(services.triggers, services.agents, services.timezone),
    ...createGoogleTools(services.googleFor ?? services.google, services.timezone),
    ...createSheetTools(services.googleFor ?? services.google),
    ...createMicrosoftTools(services.microsoftFor ?? services.microsoft, services.timezone),
    ...createDriveTools(services.microsoftFor ?? services.microsoft),
    ...createMailAttachmentTools(services.googleFor ?? services.google, services.microsoftFor ?? services.microsoft),
    ...(services.mail ? createMailTools(services.mail) : []),
    ...(services.readDocument ? createDocumentTools(services.readDocument) : []),
    ...(services.media ? createMediaTools(services.media) : []),
    ...(services.media ? createCardTools({ attachments: services.media.attachments, messages: services.messages, ...(services.media.fetchFn ? { fetchFn: services.media.fetchFn } : {}) }) : []),
    ...(services.gallery && services.media ? createGalleryTools(services.gallery, services.status, services.media.attachments) : []),
    ...createWakeTools(),
    ...(services.notifyUser ? createNotifyTools(services.notifyUser) : []),
    ...createWebTools(webToolOptions),
    ...createMapTools({
      key: webToolOptions.key,
      ...(services.media
        ? { attachments: services.media.attachments, messages: services.messages, ...(services.media.fetchFn ? { fetchFn: services.media.fetchFn } : {}) }
        : {}),
    }),
    ...(services.askWeb
      ? [
          createAskWebTool({
            baseDeps: services.askWeb.baseDeps,
            ...(services.askWeb.budgetFor ? { budgetFor: services.askWeb.budgetFor } : {}),
            modelsOf: modelsOfCaller,
            makeInnerTools: makeInnerWebTools,
          }),
        ]
      : []),
    createSkillTool(services.skills),
    createSkillFileTool(services.skills),
    ...(services.skillAuthor ? createSkillAuthorTools(services.skillAuthor) : []),
    ...(services.knowledge ? createKnowledgeTools(services.knowledge) : []),
    ...(services.profile ? createProfileTools(services.profile, () => services.agents.allNames()) : []),
  );
}
