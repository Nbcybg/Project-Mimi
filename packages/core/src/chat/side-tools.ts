import { z } from 'zod';
import { defineTool, type ToolDefinition } from '../tools/registry.ts';
import { originOf } from './code-chat-tools.ts';
import { SIDE_BRIEF_MAX, SIDE_OPENING_MAX, SIDE_TITLE_MAX, sideSessionCard, type SideSessions } from './side-sessions.ts';

const clip = (text: string, max: number): string => ([...text].length > max ? `${[...text].slice(0, max).join('')}…` : text);

/**
 * The tools that let a chat agent open and finish a side session (ห้องลูก). Offered only to a
 * run whose client said it canSide, in the same place `ask_user` is offered (see `core.ts`).
 * Eligibility is also checked here, from the thread the tools were made for: no thread of a
 * chat, a group chat — no tools at all; a main session — `open_side_session` only; a side
 * session — `finish_side_session` only, so a room cannot nest another room under itself.
 */
export function createSideTools(sessions: SideSessions, thread: string): ToolDefinition<any>[] {
  const { chats } = sessions.deps;
  const current = thread ? chats.sessionByThread(thread) : undefined;
  const chat = current && chats.getChat(current.chatId);
  if (!current || !chat || chat.kind !== 'direct') return [];

  const openSideSession = defineTool({
    name: 'open_side_session',
    description:
      'Propose opening a side session (ห้องลูก): a separate room for one distinct activity, with a context of its own, nested under this main session. ' +
      'Use it only when the user wants to start such an activity — a game, roleplay, practice, a long aside or brainstorm — that will run on in its own thread and not clutter this room. ' +
      'Do not use it for ordinary short questions or quick answers; those belong here. The user confirms on a card every time. ' +
      'The room cannot see this conversation, so the brief must stand on its own: what the activity is, its rules or goal, and the facts and preferences it needs. ' +
      'Give `opening` as the opening words you have just said inviting the user to play, shown as your first message in the room.',
    risk: 'write',
    target: 'core',
    inputSchema: z.object({
      title: z.string().trim().min(1).max(SIDE_TITLE_MAX).describe('Short name of the room, as shown in the session list'),
      brief: z.string().trim().min(1).max(SIDE_BRIEF_MAX).describe('What the room is for, self-contained: the room cannot see the main conversation'),
      opening: z.string().trim().max(SIDE_OPENING_MAX).default('').describe('Your opening words for the room, already said here; stored as your first message there'),
    }),
    summarize: (input) =>
      [
        `เปิดห้องลูก: ${input.title}`,
        `เรื่องของห้อง: ${clip(input.brief, 600)}`,
        input.opening ? `ข้อความเปิดห้อง: ${clip(input.opening, 300)}` : '',
      ]
        .filter(Boolean)
        .join('\n'),
    async execute(input, context) {
      const origin = originOf(chats, context);
      const from = chats.getSession(origin.sessionId);
      const chatOfOrigin = chats.getChat(origin.chatId);
      if (!from || !chatOfOrigin) throw new Error('Side sessions can only be opened from a chat with the user.');
      if (chatOfOrigin.kind !== 'direct') throw new Error('Side sessions can only be opened in a one-to-one chat, not in a group chat.');
      if (from.side) throw new Error('This is already a side session; a room cannot open another room under itself. Finish this one, or go back to the main room first.');

      const side = await sessions.open({
        chatId: origin.chatId,
        parentId: origin.sessionId,
        agent: context.agent,
        title: input.title,
        brief: input.brief,
        opening: input.opening,
      });
      // The card goes under the message that called this tool, in the main room (the way
      // `tools/card-tools.ts` keeps its card): the user taps it to enter the room.
      const card = sideSessionCard({ chatId: origin.chatId, sessionId: side.id, title: side.title, kind: 'opened', round: 0 });
      const stored = context.messageId !== undefined ? sessions.deps.messages.addCard(context.messageId, card) : false;
      context.emit?.({ type: 'card', card });
      return [
        `Opened side session #${side.id} "${side.title}" under this session.`,
        'Do not do that activity here in this main room. Invite the user to tap the card under your message to go into the side room' +
          (stored ? '' : ' (the card is shown live but could not be kept under your message)') +
          ', and wait for them there.',
        'Say no more than that here: the room has its own context and cannot see this conversation.',
      ].join('\n');
    },
  });

  const finishSideSession = defineTool({
    name: 'finish_side_session',
    description:
      'Finish this side session and report back to the main room: what happened here since the last finish is summarised and posted there as a card. ' +
      'Use it only from inside a side session, and only when the user says they are done with the activity (for example "พอแล้ว" or "จบ"). ' +
      'It only queues the finish — this turn is still running — and the summary is posted to the main room when the chat next goes idle. ' +
      'The user can return to this room afterwards and finish again.',
    risk: 'read',
    target: 'core',
    inputSchema: z.object({}),
    summarize: () => 'จบห้องลูกและสรุปกลับห้องหลัก',
    async execute(_input, context) {
      const origin = originOf(chats, context);
      const currentSession = chats.getSession(origin.sessionId);
      if (!currentSession?.side) throw new Error('finish_side_session is only available inside a side session.');

      // Queue only: the finish waits for this chat to go idle (this turn included) and then
      // summarises, so it must not be awaited here. A failure is logged; the room is untouched
      // by a failed finish, and the user can finish again from the room's own button.
      void sessions.finish(currentSession.id).catch((error: Error) => {
        console.error(`side session ${currentSession.id}: finish failed: ${error.message}`);
      });
      return 'Finishing this side session is queued: a summary will be posted to the main room when this turn ends. Tell the user it is done; do not repeat the activity here.';
    },
  });

  return current.side ? [finishSideSession] : [openSideSession];
}
