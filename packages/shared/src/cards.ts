/**
 * Cards: components a reply can show next to its text (a product comparison, later a list of
 * places). A card is plain data. The model never writes it as text: a tool checks the input
 * and sends it, and each client draws the `type` from its own catalog of components. No HTML,
 * no code, and no link a client would load by itself (a picture is an attachment id).
 */
export interface CardView {
  /** The component to draw, from Mimi's catalog (see CARD_TYPES). */
  type: string;
  /** The same content as markdown, for a client that does not know `type` (an older app). */
  fallback: string;
  /** What the component draws; its shape depends on `type`. */
  data: unknown;
}

/** The types of the catalog. A client treats any other `type` as unknown and shows `fallback`. */
export const CARD_TYPES = ['comparison_products', 'code_report', 'side_session'] as const;
export type CardType = (typeof CARD_TYPES)[number];

/** Most cards a single message keeps; more are dropped. */
export const MAX_CARDS_PER_MESSAGE = 4;

export interface ComparisonItem {
  name: string;
  /** Id of an attachment the core stored from the product picture; there is no raw picture link. */
  image?: string;
  /** The price as the shop shows it, with its currency. */
  price?: string;
  /** 0-5. */
  rating?: number;
  /** How many reviews the rating is from. */
  reviews?: number;
}

export interface ComparisonRow {
  label: string;
  /** One value per item, in the order of `items`. */
  values: string[];
}

/** `data` of a `code_report` card: news of a coding session, with a way to open it. */
export interface CodeReportData {
  /** The coding session to open. */
  codeId: number;
  title: string;
  folder: string;
  /** finished | failed | stopped | waiting (for a permission) | paused */
  status: string;
}

/** `data` of a `side_session` card: the side room to open, opened (`opened`) or reported back (`report`). */
export interface SideSessionData {
  chatId: number;
  /** The side session to open. */
  sessionId: number;
  title: string;
  kind: 'opened' | 'report';
  /** Finish round of a `report` card (1-based); 0 on the `opened` card. */
  round: number;
}

/** `data` of a `comparison_products` card. */
export interface ComparisonProductsData {
  items: ComparisonItem[];
  rows: ComparisonRow[];
}
