import type { CardView } from './cards.ts';
import type { SpeechStyle } from './speech.ts';

export const CAPABILITIES = ['chat', 'vision', 'transcript', 'summarize', 'web', 'image', 'speech', 'video'] as const;
export type Capability = (typeof CAPABILITIES)[number];

export type MessageRole = 'user' | 'assistant' | 'tool';

/** A row of the raw, never-deleted message log. */
export interface StoredMessage {
  id: number;
  thread: string;
  traceId: string;
  agent: string;
  role: MessageRole;
  /** Provider-layer message content (string or content parts), stored as JSON. */
  content: unknown;
  /** Plain text used for display and full-text search. */
  text: string;
  /** How this reply should sound when it is read aloud, taken from its direction line. */
  speech?: SpeechStyle;
  /** Volatile prompt block (current time, status) that was sent with this user message. */
  context?: string;
  /** Id of the message this one answers. */
  replyTo?: number;
  /** When forwarded: who wrote the original, and where. */
  forwardFrom?: string;
  forwardChat?: string;
  /** When the user pinned this message. */
  pinnedAt?: string;
  /** Emoji the user reacted with. */
  reactions?: string[];
  /** Cards shown with this reply (a product comparison). */
  cards?: CardView[];
  createdAt: string;
}
