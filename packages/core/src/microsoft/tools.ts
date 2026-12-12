import { z } from 'zod';
import { fromZone, parseDate, zoneParts } from '../workflows/datetime.ts';
import { accountOf, accountSetting } from '../oauth/settings.ts';
import { defineTool, type ToolDefinition } from '../tools/registry.ts';
import { timeZoneName, type TimeZoneSource } from '../timezone.ts';
import { microsoftAuthResolver, type MicrosoftAuth, type MicrosoftAuthSource } from './auth.ts';

const BODY_LIMIT = 8000;
const TEXT_BODY = { Prefer: 'outlook.body-content-type="text"' };

interface Recipient {
  emailAddress?: { name?: string; address?: string };
}
interface OutlookMessage {
  id: string;
  subject?: string;
  from?: Recipient;
  toRecipients?: Recipient[];
  ccRecipients?: Recipient[];
  receivedDateTime?: string;
  bodyPreview?: string;
  body?: { content?: string };
  hasAttachments?: boolean;
  isRead?: boolean;
}
interface OutlookEvent {
  id: string;
  subject?: string;
  start?: { dateTime?: string };
  end?: { dateTime?: string };
  location?: { displayName?: string };
  bodyPreview?: string;
  isAllDay?: boolean;
}
interface TodoList {
  id: string;
  displayName?: string;
  wellknownListName?: string;
}
interface TodoTask {
  id: string;
  title?: string;
  status?: string;
  dueDateTime?: { dateTime?: string };
  body?: { content?: string };
}
interface OutlookContact {
  id: string;
  displayName?: string;
  givenName?: string;
  surname?: string;
  emailAddresses?: Array<{ address?: string; name?: string }>;
  businessPhones?: string[];
  mobilePhone?: string;
  companyName?: string;
  jobTitle?: string;
  personalNotes?: string;
}

const who = (recipient: Recipient | undefined) => {
  const address = recipient?.emailAddress;
  return address ? `${address.name ? `${address.name} ` : ''}<${address.address ?? '?'}>` : '?';
};
const recipients = (list: string) =>
  list
    .split(/[,;]/)
    .map((address) => address.trim())
    .filter(Boolean)
    .map((address) => ({ emailAddress: { address } }));
const id = (value: string) => encodeURIComponent(value);
const two = (value: number) => String(value).padStart(2, '0');

/**
 * Reads a date/time the model gave: `YYYY-MM-DD` or a naive date-time is wall-clock time in the account's
 * zone; a `Z`/offset form (the trained default of many models) is converted to that zone instead of being
 * mislabelled. Anything else fails here with a readable message, not as a Graph 400 later.
 */
function readWhen(value: string, timeZone: string): Date {
  try {
    return parseDate(value, timeZone);
  } catch {
    throw new Error(
      `Cannot read the time "${value}": write 2026-10-13 (a date) or 2026-10-13T14:00:00 (wall-clock in ${timeZone}); a Z/offset UTC form is also accepted.`,
    );
  }
}
/** The wall-clock form Graph wants: the instant read in the account's zone, at second precision. */
function wallClock(instant: Date, timeZone: string) {
  const parts = zoneParts(instant, timeZone);
  return {
    dateTime: `${two(parts.year)}-${two(parts.month)}-${two(parts.day)}T${two(parts.hour)}:${two(parts.minute)}:${two(parts.second)}`,
    timeZone,
  };
}
/** Midnight that follows `instant`'s day in the zone (an all-day event ends there). */
function nextMidnight(instant: Date, timeZone: string): Date {
  const parts = zoneParts(instant, timeZone);
  const last = new Date(Date.UTC(parts.year, parts.month, 0)).getUTCDate();
  const month = parts.day === last ? (parts.month === 12 ? 1 : parts.month + 1) : parts.month;
  const year = parts.day === last && parts.month === 12 ? parts.year + 1 : parts.year;
  return fromZone({ year, month, day: parts.day === last ? 1 : parts.day + 1, hour: 0, minute: 0, second: 0 }, timeZone);
}
/**
 * To Do answers a due time in UTC (its reads carry no zone header), as a naive string; the day the user
 * sees is that instant in the account's zone. An unreadable value shows as it came.
 */
function taskDay(raw: string, timeZone: string): string {
  const clean = raw.replace(/\.\d+$/, '');
  const instant = new Date(/[Zz]|[+-]\d{2}:?\d{2}$/.test(clean) ? clean : `${clean}Z`);
  if (Number.isNaN(instant.getTime())) return raw.slice(0, 10);
  const parts = zoneParts(instant, timeZone);
  return `${two(parts.year)}-${two(parts.month)}-${two(parts.day)}`;
}

function messageLine(message: OutlookMessage): string {
  const flags = `${message.isRead === false ? ' [unread]' : ''}${message.hasAttachments ? ' [attachment]' : ''}`;
  return `[id ${message.id}] ${message.receivedDateTime ?? ''}${flags}\nFrom: ${who(message.from)}\nSubject: ${message.subject ?? '(no subject)'}\n${message.bodyPreview ?? ''}`;
}
function eventLine(event: OutlookEvent): string {
  const place = event.location?.displayName ? ` @ ${event.location.displayName}` : '';
  return `${event.start?.dateTime?.slice(0, 16) ?? '?'} -> ${event.end?.dateTime?.slice(0, 16) ?? '?'}${event.isAllDay ? ' (all day)' : ''} | ${event.subject ?? '(no title)'}${place} [id ${event.id}]`;
}
function taskLine(task: TodoTask, timeZone: string): string {
  const due = task.dueDateTime?.dateTime ? ` (due ${taskDay(task.dueDateTime.dateTime, timeZone)})` : '';
  return `${task.status === 'completed' ? '[x]' : '[ ]'} ${task.title ?? '(untitled)'}${due} [id ${task.id}]`;
}
function contactLine(person: OutlookContact): string {
  const emails = (person.emailAddresses ?? []).map((entry) => entry.address).filter(Boolean).join(', ');
  const phones = [...(person.businessPhones ?? []), ...(person.mobilePhone ? [person.mobilePhone] : [])].filter(Boolean).join(', ');
  return `[id ${person.id}] ${person.displayName ?? '(no name)'}${emails ? ` <${emails}>` : ''}${phones ? ` · ${phones}` : ''}${person.companyName ? ` · ${person.companyName}` : ''}`;
}
/** The Graph contact body built from what the model gave; empty strings clear a field. */
function contactBody(input: {
  name?: string | undefined;
  given_name?: string | undefined;
  family_name?: string | undefined;
  email?: string | undefined;
  phone?: string | undefined;
  company?: string | undefined;
  job_title?: string | undefined;
  notes?: string | undefined;
}): Record<string, unknown> {
  const body: Record<string, unknown> = {};
  if (input.name !== undefined) body.displayName = input.name;
  if (input.given_name !== undefined) body.givenName = input.given_name;
  if (input.family_name !== undefined) body.surname = input.family_name;
  if (input.email !== undefined) body.emailAddresses = input.email.trim() ? [{ address: input.email.trim() }] : [];
  if (input.phone !== undefined) body.businessPhones = input.phone.trim() ? [input.phone.trim()] : [];
  if (input.company !== undefined) body.companyName = input.company;
  if (input.job_title !== undefined) body.jobTitle = input.job_title;
  if (input.notes !== undefined) body.personalNotes = input.notes;
  return body;
}

/**
 * Outlook mail, Outlook calendar and Microsoft To Do through Microsoft Graph. Mail and
 * invitations are written by other people, so the reading tools are marked as untrusted
 * input: an agent that has them cannot have a shell.
 */
export function createMicrosoftTools(source: MicrosoftAuthSource, timezone: TimeZoneSource): ToolDefinition<any>[] {
  const resolve = microsoftAuthResolver(source);
  const client = (settings?: { account?: unknown }) => resolve(accountOf(settings));
  const zone = () => ({ Prefer: `outlook.timezone="${timeZoneName(timezone)}"` });

  /** The id of a To Do list: the one given, else the account's default list. */
  const listId = async (auth: MicrosoftAuth, given: string | undefined): Promise<string> => {
    if (given?.trim()) return given.trim();
    const lists = await auth.request<{ value: TodoList[] }>('/me/todo/lists');
    const chosen = lists.value.find((list) => list.wellknownListName === 'defaultList') ?? lists.value[0];
    if (!chosen) throw new Error('The account has no To Do list.');
    return chosen.id;
  };

  const outlookSearch = defineTool({
    name: 'outlook_search',
    description:
      'List or search the user\'s Outlook mail, newest first. Without a query it lists the inbox; with one it searches all folders (words, or KQL such as "from:bank subject:invoice"). Returns id, sender, subject, date and a preview per message.',
    risk: 'read',
    target: 'core',
    untrustedInput: true,
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      query: z.string().optional(),
      unread_only: z.boolean().optional().describe('Inbox listing only'),
      max_results: z.number().int().positive().max(25).optional(),
    }),
    summarize: (input) => (input.query ? `Search Outlook: ${input.query}` : 'List the Outlook inbox'),
    async execute(input, _context, settings) {
      const auth = client(settings);
      const select = '$select=id,subject,from,receivedDateTime,bodyPreview,hasAttachments,isRead';
      const top = `$top=${input.max_results ?? 10}`;
      const query = input.query?.trim();
      const path = query
        ? `/me/messages?$search=${encodeURIComponent(`"${query.replaceAll('"', '')}"`)}&${top}&${select}`
        : `/me/mailFolders/inbox/messages?$orderby=receivedDateTime desc&${top}&${select}${input.unread_only ? '&$filter=isRead eq false' : ''}`;
      const found = await auth.request<{ value: OutlookMessage[] }>(path);
      return found.value.length > 0 ? found.value.map(messageLine).join('\n\n') : 'No messages match.';
    },
  });

  const outlookRead = defineTool({
    name: 'outlook_read',
    description: 'Read one Outlook message in full, by the id from outlook_search.',
    risk: 'read',
    target: 'core',
    untrustedInput: true,
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({ id: z.string().min(1) }),
    summarize: () => 'Read an Outlook message',
    async execute(input, _context, settings) {
      const auth = client(settings);
      const message = await auth.request<OutlookMessage>(
        `/me/messages/${id(input.id)}?$select=id,subject,from,toRecipients,ccRecipients,receivedDateTime,body,hasAttachments`,
        { headers: TEXT_BODY },
      );
      const body = (message.body?.content ?? '').trim();
      return [
        `From: ${who(message.from)}`,
        `To: ${(message.toRecipients ?? []).map(who).join(', ')}`,
        ...(message.ccRecipients?.length ? [`Cc: ${message.ccRecipients.map(who).join(', ')}`] : []),
        `Date: ${message.receivedDateTime ?? ''}`,
        `Subject: ${message.subject ?? ''}`,
        ...(message.hasAttachments ? ['(has attachments)'] : []),
        '',
        body.length > BODY_LIMIT ? `${body.slice(0, BODY_LIMIT)}\n[cut: ${body.length - BODY_LIMIT} more characters]` : body,
      ].join('\n');
    },
  });

  const outlookSend = defineTool({
    name: 'outlook_send',
    description: 'Send an e-mail from the user\'s Outlook account. Plain text. Several addresses are separated by commas.',
    risk: 'network',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      to: z.string().min(3),
      subject: z.string().min(1),
      body: z.string().min(1),
      cc: z.string().optional(),
    }),
    summarize: (input) => `Send Outlook mail to ${input.to}: ${input.subject}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      await auth.request('/me/sendMail', {
        method: 'POST',
        body: {
          message: {
            subject: input.subject,
            body: { contentType: 'Text', content: input.body },
            toRecipients: recipients(input.to),
            ...(input.cc ? { ccRecipients: recipients(input.cc) } : {}),
          },
          saveToSentItems: true,
        },
      });
      return `Sent to ${input.to}.`;
    },
  });

  const outlookReply = defineTool({
    name: 'outlook_reply',
    description: 'Reply to an Outlook message (id from outlook_search). The original is quoted below your text.',
    risk: 'network',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      id: z.string().min(1),
      body: z.string().min(1),
      reply_all: z.boolean().optional(),
    }),
    summarize: (input) => `Reply${input.reply_all ? ' to all' : ''} in Outlook: ${input.body.replace(/\s+/g, ' ').slice(0, 100)}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      await auth.request(`/me/messages/${id(input.id)}/${input.reply_all ? 'replyAll' : 'reply'}`, {
        method: 'POST',
        body: { comment: input.body },
      });
      return 'Reply sent.';
    },
  });

  const calendarList = defineTool({
    name: 'outlook_calendar_list',
    description: `List events of the user's Outlook calendar between two times, in order. Times are in ${timeZoneName(timezone)}.`,
    risk: 'read',
    target: 'core',
    untrustedInput: true,
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      from: z.string().min(10).describe('Start, e.g. 2026-10-13T00:00:00 (wall-clock in the zone; a Z/offset also works)'),
      to: z.string().min(10).describe('End, after the start, e.g. 2026-10-14T00:00:00'),
      max_results: z.number().int().positive().max(50).optional(),
    }),
    summarize: (input) => `List Outlook calendar ${input.from} to ${input.to}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const zoneName = timeZoneName(timezone);
      // calendarView reads a time without an offset as UTC, whatever the Prefer header says,
      // so the window is sent as an instant (Z), not as the zone's wall clock.
      const from = readWhen(input.from, zoneName);
      const to = readWhen(input.to, zoneName);
      if (to.getTime() <= from.getTime()) throw new Error('"to" must be after "from".');
      const found = await auth.request<{ value: OutlookEvent[] }>(
        `/me/calendarView?startDateTime=${encodeURIComponent(from.toISOString())}&endDateTime=${encodeURIComponent(to.toISOString())}&$orderby=start/dateTime&$top=${input.max_results ?? 20}&$select=id,subject,start,end,location,bodyPreview,isAllDay`,
        { headers: zone() },
      );
      return found.value.length > 0 ? found.value.map(eventLine).join('\n') : 'No events in that period.';
    },
  });

  const calendarCreate = defineTool({
    name: 'outlook_calendar_create',
    description: `Create an event in the user's Outlook calendar. Times are wall-clock times in ${timeZoneName(timezone)}, e.g. 2026-10-13T14:00:00; with all_day they are dates, e.g. 2026-10-13.`,
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      title: z.string().min(1),
      all_day: z.boolean().optional().describe('A whole-day event: start/end are dates, and end may be left at the start day (it runs to the midnight after it)'),
      start: z.string().min(10).describe('Start, e.g. 2026-10-13T14:00:00 (or a date with all_day)'),
      end: z.string().min(10).describe('End, after the start'),
      location: z.string().optional(),
      description: z.string().optional(),
      attendees: z.string().optional().describe('E-mail addresses separated by commas; they receive an invitation'),
    }),
    summarize: (input) => `Create Outlook event "${input.title}"${input.all_day ? ' (all day)' : ''} ${input.start} to ${input.end}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const zoneName = timeZoneName(timezone);
      let start = readWhen(input.start, zoneName);
      let end = readWhen(input.end, zoneName);
      if (input.all_day) {
        // Outlook wants an all-day event to run midnight to midnight of the zone.
        start = fromZone({ ...zoneParts(start, zoneName), hour: 0, minute: 0, second: 0 }, zoneName);
        end = fromZone({ ...zoneParts(end, zoneName), hour: 0, minute: 0, second: 0 }, zoneName);
        if (end.getTime() <= start.getTime()) end = nextMidnight(start, zoneName);
      } else if (end.getTime() <= start.getTime()) {
        throw new Error(`The end (${input.end}) must be after the start (${input.start}).`);
      }
      const event = await auth.request<OutlookEvent>('/me/events', {
        method: 'POST',
        headers: zone(),
        body: {
          subject: input.title,
          ...(input.all_day ? { isAllDay: true } : {}),
          start: wallClock(start, zoneName),
          end: wallClock(end, zoneName),
          ...(input.location ? { location: { displayName: input.location } } : {}),
          ...(input.description ? { body: { contentType: 'Text', content: input.description } } : {}),
          ...(input.attendees
            ? { attendees: recipients(input.attendees).map((attendee) => ({ ...attendee, type: 'required' })) }
            : {}),
        },
      });
      return `Created: ${eventLine(event)}`;
    },
  });

  const calendarUpdate = defineTool({
    name: 'outlook_calendar_update',
    description: 'Change an Outlook calendar event (id from outlook_calendar_list). Only the fields you give are changed.',
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      id: z.string().min(1),
      title: z.string().optional(),
      start: z.string().optional(),
      end: z.string().optional(),
      location: z.string().optional(),
      description: z.string().optional(),
    }),
    summarize: (input) => `Update Outlook event${input.title ? ` "${input.title}"` : ''}${input.start ? ` to ${input.start}` : ''}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const zoneName = timeZoneName(timezone);
      const change: Record<string, unknown> = {};
      if (input.title !== undefined) change.subject = input.title;
      if (input.start !== undefined) change.start = wallClock(readWhen(input.start, zoneName), zoneName);
      if (input.end !== undefined) change.end = wallClock(readWhen(input.end, zoneName), zoneName);
      if (change.start !== undefined && change.end !== undefined && (change.end as { dateTime: string }).dateTime <= (change.start as { dateTime: string }).dateTime) {
        throw new Error('The end must be after the start.');
      }
      if (input.location !== undefined) change.location = { displayName: input.location };
      if (input.description !== undefined) change.body = { contentType: 'Text', content: input.description };
      if (Object.keys(change).length === 0) throw new Error('Nothing to change: give at least one field.');
      const event = await auth.request<OutlookEvent>(`/me/events/${id(input.id)}`, { method: 'PATCH', headers: zone(), body: change });
      return `Updated: ${eventLine(event)}`;
    },
  });

  const calendarDelete = defineTool({
    name: 'outlook_calendar_delete',
    description: 'Delete an Outlook calendar event (id from outlook_calendar_list).',
    risk: 'delete',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({ id: z.string().min(1), title: z.string().optional().describe('Title, shown when asking for approval') }),
    summarize: (input) => `Delete Outlook event${input.title ? ` "${input.title}"` : ''}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      await auth.request(`/me/events/${id(input.id)}`, { method: 'DELETE' });
      return 'Event deleted.';
    },
  });

  const todoLists = defineTool({
    name: 'todo_lists',
    description: 'List the user\'s Microsoft To Do lists with their ids.',
    risk: 'read',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({}),
    summarize: () => 'List To Do lists',
    async execute(_input, _context, settings) {
      const auth = client(settings);
      const lists = await auth.request<{ value: TodoList[] }>('/me/todo/lists');
      if (lists.value.length === 0) return 'There are no lists.';
      return lists.value
        .map((list) => `${list.displayName ?? '(unnamed)'}${list.wellknownListName === 'defaultList' ? ' (default)' : ''} [id ${list.id}]`)
        .join('\n');
    },
  });

  const todoTasks = defineTool({
    name: 'todo_tasks',
    description: 'List the tasks of a Microsoft To Do list (the default list when no list_id is given). Open tasks only, unless include_completed is set.',
    risk: 'read',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({ list_id: z.string().optional(), include_completed: z.boolean().optional() }),
    summarize: () => 'List To Do tasks',
    async execute(input, _context, settings) {
      const auth = client(settings);
      const list = await listId(auth, input.list_id);
      const filter = input.include_completed ? '' : `&$filter=${encodeURIComponent("status ne 'completed'")}`;
      const tasks = await auth.request<{ value: TodoTask[] }>(`/me/todo/lists/${id(list)}/tasks?$top=50${filter}`);
      return tasks.value.length > 0 ? tasks.value.map((task) => taskLine(task, timeZoneName(timezone))).join('\n') : 'No tasks.';
    },
  });

  const todoCreate = defineTool({
    name: 'todo_create',
    description: 'Add a task to Microsoft To Do (the default list when no list_id is given).',
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      title: z.string().min(1),
      list_id: z.string().optional(),
      due: z.string().optional().describe('Due date, e.g. 2026-10-15'),
      note: z.string().optional(),
    }),
    summarize: (input) => `Add To Do task "${input.title}"${input.due ? ` due ${input.due}` : ''}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const list = await listId(auth, input.list_id);
      const task = await auth.request<TodoTask>(`/me/todo/lists/${id(list)}/tasks`, {
        method: 'POST',
        body: {
          title: input.title,
          ...(input.due ? { dueDateTime: wallClock(readWhen(input.due, timeZoneName(timezone)), timeZoneName(timezone)) } : {}),
          ...(input.note ? { body: { content: input.note, contentType: 'text' } } : {}),
        },
      });
      return `Added: ${taskLine(task, timeZoneName(timezone))}`;
    },
  });

  const todoUpdate = defineTool({
    name: 'todo_update',
    description: 'Change a Microsoft To Do task or mark it done (task_id from todo_tasks). Only the fields you give are changed.',
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      task_id: z.string().min(1),
      list_id: z.string().optional(),
      title: z.string().optional(),
      completed: z.boolean().optional(),
      due: z.string().optional(),
      note: z.string().optional(),
    }),
    summarize: (input) =>
      `${input.completed ? 'Complete' : 'Update'} To Do task${input.title ? ` "${input.title}"` : ''}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const change: Record<string, unknown> = {};
      if (input.title !== undefined) change.title = input.title;
      if (input.completed !== undefined) change.status = input.completed ? 'completed' : 'notStarted';
      if (input.due !== undefined) change.dueDateTime = wallClock(readWhen(input.due, timeZoneName(timezone)), timeZoneName(timezone));
      if (input.note !== undefined) change.body = { content: input.note, contentType: 'text' };
      if (Object.keys(change).length === 0) throw new Error('Nothing to change: give at least one field.');
      const list = await listId(auth, input.list_id);
      const task = await auth.request<TodoTask>(`/me/todo/lists/${id(list)}/tasks/${id(input.task_id)}`, { method: 'PATCH', body: change });
      return `Updated: ${taskLine(task, timeZoneName(timezone))}`;
    },
  });

  const todoDelete = defineTool({
    name: 'todo_delete',
    description: 'Delete a Microsoft To Do task for good (task_id from todo_tasks).',
    risk: 'delete',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({ task_id: z.string().min(1), list_id: z.string().optional(), title: z.string().optional().describe('Title, shown when asking for approval') }),
    summarize: (input) => `Delete To Do task${input.title ? ` "${input.title}"` : ''}`,
    async execute(input, _context, settings) {
      const auth = client(settings);
      const list = await listId(auth, input.list_id);
      await auth.request(`/me/todo/lists/${id(list)}/tasks/${id(input.task_id)}`, { method: 'DELETE' });
      return 'Task deleted.';
    },
  });

  const outlookContacts = defineTool({
    name: 'outlook_contacts_search',
    description:
      'Search the user\'s Outlook contacts by name, e-mail or company and return names and e-mail addresses. Use this before asking the user to type an address.',
    risk: 'read',
    target: 'core',
    untrustedInput: true,
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      query: z.string().optional().describe('Name, e-mail or company; omit to list recent contacts'),
      max_results: z.number().int().positive().max(50).optional().describe('Default 10'),
    }),
    summarize: (input) => `Search Outlook contacts${input.query ? ` for "${input.query}"` : ''}`,
    async execute(input, _context, settings) {
      const found = await client(settings).request<{ value?: OutlookContact[] }>(
        '/me/contacts?$top=200&$select=id,displayName,emailAddresses,businessPhones,mobilePhone,companyName',
      );
      const needle = input.query?.trim().toLowerCase();
      const max = input.max_results ?? 10;
      const people = (found.value ?? []).filter((person) => {
        if (!needle) return true;
        const text = `${person.displayName ?? ''} ${person.companyName ?? ''} ${(person.emailAddresses ?? []).map((entry) => entry.address ?? '').join(' ')}`.toLowerCase();
        return text.includes(needle);
      });
      if (people.length === 0) return 'No contacts match.';
      return people.slice(0, max).map(contactLine).join('\n');
    },
  });

  const outlookContactsCreate = defineTool({
    name: 'outlook_contacts_create',
    description:
      'Add a person to the user\'s Outlook contacts. Give the name and at least one of e-mail or phone when you know them. Use outlook_contacts_search first so the same person is not added twice.',
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      name: z.string().min(1),
      given_name: z.string().optional(),
      family_name: z.string().optional(),
      email: z.string().optional(),
      phone: z.string().optional(),
      company: z.string().optional(),
      job_title: z.string().optional(),
      notes: z.string().optional(),
    }),
    summarize: (input) => `Add Outlook contact "${input.name}"`,
    async execute(input, _context, settings) {
      if (!input.email?.trim() && !input.phone?.trim()) throw new Error('Give an e-mail address or a phone number.');
      const person = await client(settings).request<OutlookContact>('/me/contacts', {
        method: 'POST',
        body: contactBody(input),
      });
      return `Added: ${contactLine(person)}`;
    },
  });

  const outlookContactsUpdate = defineTool({
    name: 'outlook_contacts_update',
    description:
      'Change an Outlook contact (id from outlook_contacts_search). Only the fields you give are changed; an empty e-mail or phone clears that field.',
    risk: 'write',
    target: 'core',
    settings: [accountSetting('microsoft')],
    inputSchema: z.object({
      id: z.string().min(1).describe('The id from outlook_contacts_search'),
      name: z.string().optional(),
      given_name: z.string().optional(),
      family_name: z.string().optional(),
      email: z.string().optional(),
      phone: z.string().optional(),
      company: z.string().optional(),
      job_title: z.string().optional(),
      notes: z.string().optional(),
    }),
    summarize: (input) => `Update Outlook contact ${input.id}${input.name ? ` -> ${input.name}` : ''}`,
    async execute(input, _context, settings) {
      const body = contactBody(input);
      if (Object.keys(body).length === 0) throw new Error('Nothing to change: give a name, e-mail, phone, company, job title or notes.');
      const person = await client(settings).request<OutlookContact>(`/me/contacts/${id(input.id)}`, { method: 'PATCH', body });
      return `Updated: ${contactLine(person)}`;
    },
  });

  return [
    outlookSearch,
    outlookRead,
    outlookSend,
    outlookReply,
    calendarList,
    calendarCreate,
    calendarUpdate,
    calendarDelete,
    todoLists,
    todoTasks,
    todoCreate,
    todoUpdate,
    todoDelete,
    outlookContacts,
    outlookContactsCreate,
    outlookContactsUpdate,
  ];
}

/** One mail, as a trigger hands it to a workflow run. */
export interface OutlookMailItem {
  id: string;
  from: string;
  to: string;
  date?: string;
  subject: string;
  content: string;
}

/** Unread messages with their text body; used by mail triggers. */
export async function outlookListUnread(auth: MicrosoftAuth, query: string, max: number): Promise<OutlookMailItem[]> {
  const select = '$select=id,subject,from,toRecipients,receivedDateTime,bodyPreview,body';
  const term = query.trim();
  const path = term
    ? `/me/messages?$search=${encodeURIComponent(`"${term.replaceAll('"', '')}"`)}&$top=${max}&${select}`
    : `/me/mailFolders/inbox/messages?$filter=isRead eq false&$orderby=receivedDateTime desc&$top=${max}&${select}`;
  const found = await auth.request<{ value?: OutlookMessage[] }>(path, { headers: { Prefer: 'outlook.body-content-type="text"' } });
  return (found.value ?? []).map((message) => ({
    id: message.id,
    from: who(message.from),
    to: (message.toRecipients ?? []).map((recipient) => who(recipient)).join(', '),
    date: message.receivedDateTime,
    subject: message.subject ?? '(no subject)',
    content: (message.body?.content ?? message.bodyPreview ?? '').trim().slice(0, 4000),
  }));
}

/** Marks the given messages as read. */
export async function outlookMarkRead(auth: MicrosoftAuth, ids: string[]): Promise<void> {
  for (const messageId of ids) {
    await auth.request(`/me/messages/${id(messageId)}`, { method: 'PATCH', body: { isRead: true } });
  }
}
