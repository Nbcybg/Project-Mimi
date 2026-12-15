import type { ToolDefinition } from '../tools/registry.ts';
import type { SideSessions } from './side-sessions.ts';

/**
 * The tools that let a chat agent open and finish a side session (ห้องลูก). Offered only to a
 * run whose client said it canSide, in the same place `ask_user` is offered. WP-B implements
 * `open_side_session` / `finish_side_session` here; the WP0 stub offers none, so no run can
 * reach a side session until then.
 */
export function createSideTools(_sessions: SideSessions, _thread: string): ToolDefinition<any>[] {
  return [];
}
