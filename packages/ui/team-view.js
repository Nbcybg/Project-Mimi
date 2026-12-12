/**
 * The team board's display rules, kept free of DOM so they can be tested on their own.
 * app.js renders with these; nothing here talks to the server.
 */
(() => {
  'use strict';

  const STATUS = {
    todo: 'รอทำ',
    running: 'กำลังทำ',
    awaiting_peer: 'รอเพื่อน',
    awaiting_user: 'รอคุณยืนยัน',
    objected: 'ถูกคัดค้าน',
    paused: 'พักอยู่',
    done: 'เสร็จ',
    failed: 'ล้มเหลว',
    cancelled: 'ยกเลิก',
  };

  /** Nodes with their children, in board order (roots first, as the server listed them). */
  function buildTeamTree(tasks) {
    const nodes = new Map();
    for (const task of Array.isArray(tasks) ? tasks : []) nodes.set(task.id, { task, children: [] });
    const roots = [];
    for (const node of nodes.values()) {
      const parent = node.task.parentId !== null && node.task.parentId !== undefined ? nodes.get(node.task.parentId) : undefined;
      (parent ? parent.children : roots).push(node);
    }
    return roots;
  }

  function statusText(status) {
    return STATUS[status] || status;
  }

  /** One line: what the work is, where it stands, who asked and who is doing it, and its budget. */
  function taskLine(task) {
    const budget = task.budgetTokens ? ` · ${task.tokens}/${task.budgetTokens} tokens` : task.tokens ? ` · ${task.tokens} tokens` : '';
    return `${task.title} — ${statusText(task.status)} · ${task.owner} → ${task.assignee}${budget}`;
  }

  /** The objection card's text: who objected, to whom, why, and the evidence. */
  function objectionText(event) {
    const lines = [`คัดค้านจาก ${event.by} ถึง ${event.to}: ${event.reason}`];
    if (event.evidence) lines.push(`หลักฐาน: ${event.evidence}`);
    return lines.join('\n');
  }

  function modelSwitchText(event) {
    return `สลับโมเดล ${event.from} → ${event.to} (${event.code}): ${event.reason}`;
  }

  const api = { buildTeamTree, statusText, taskLine, objectionText, modelSwitchText };
  const scope = typeof window !== 'undefined' ? window : globalThis;
  scope.MimiTeamView = api;
})();
