// What a person reads instead of a code or a tool's name: why an answer failed and what to do about it, and what a
// tool asks permission for. The Windows app says the same (Mimi.Core/Chat/Failures.cs and PermissionWords.cs).
(() => {
  'use strict';

  const t = window.t;
  /** The first pattern that fits is used; a tool nobody listed is named. */
  const ASKS = [
    [/(^|_)(gmail|outlook|smtp)_(send|reply)$/, 'permission.mail'],
    [/(^|_)calendar_/, 'permission.calendar'],
    [/^(open|finish)_side_session$/, 'permission.side'],
    [/^(write|delete)_memory$|^memo_|^profile_/, 'permission.memory'],
    [/^(delete|move|trash|rename)_(file|path|dir)/, 'permission.delete'],
    [/^(write|edit|multi_edit|create|apply)_(file|patch|dir)|^plan_write$/, 'permission.write'],
    [/(^|_)run_shell$|^task_(run|kill)$/, 'permission.shell'],
    [/^git_/, 'permission.git'],
    [/^browser_|_browser$/, 'permission.browser'],
    [/^(web_|ask_web)/, 'permission.web'],
    [/^generate_|^text_to_speech$/, 'permission.media'],
    [/^(send|share|export)_/, 'permission.send_file'],
    [/_trigger$/, 'permission.schedule'],
    [/^workflow_/, 'permission.workflow'],
    [/^(agent|skill|tool|node|preset|config|secret|extension)_/, 'permission.setup'],
  ];
  const FAMILIES = ['auth', 'rate', 'context', 'model', 'timeout', 'network', 'budget', 'config', 'provider', 'protocol'];
  // The word the core writes in the conversation, whatever the language of the app.
  const STORED = /^ผิดพลาด \[(E-[A-Z0-9-]+)\]: ([\s\S]*)$/;

  const failure = (code, detail) => {
    const known = code || 'E-INTERNAL';
    const family = (known.split('-')[1] || '').toLowerCase();
    const words = String(detail || '').trim();
    return {
      say: t(`failure.${FAMILIES.includes(family) ? family : 'other'}`),
      code: words ? `${known} · ${words.length > 300 ? `${words.slice(0, 300)}…` : words}` : known,
    };
  };

  window.MimiWords = {
    failure,
    /** A failure kept in the conversation, or null for any other message. */
    storedFailure(text) {
      const match = STORED.exec(text || '');
      return match ? failure(match[1], match[2]) : null;
    },
    asks(tool) {
      const kind = ASKS.find(([pattern]) => pattern.test(tool));
      return kind ? t(kind[1]) : t('chat.wants_to_use', { tool });
    },
  };
})();
