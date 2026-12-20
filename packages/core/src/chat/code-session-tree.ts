/**
 * The session tree: a fork is nested under the session it came from, and a fork of a fork is
 * nested again, so a session's tree is every session below it at any depth.
 */

/** The ids of a session and every session nested under it, at any depth (a fork of a fork too). */
export function sessionTreeIds(sessions: ReadonlyArray<{ id: number; parentId: number | null }>, root: number): Set<number> {
  const ids = new Set<number>([root]);
  for (let grown = true; grown; ) {
    grown = false;
    for (const session of sessions) {
      if (session.parentId !== null && ids.has(session.parentId) && !ids.has(session.id)) {
        ids.add(session.id);
        grown = true;
      }
    }
  }
  return ids;
}
