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
export const CARD_TYPES = ['comparison_products', 'places', 'code_report', 'side_session'] as const;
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
  /** The page the picture came from, as a host name ("en.wikipedia.org"); shown small under the picture. */
  imageSource?: string;
  /** The shop's page (http or https). Never loaded by a client: only opened when the person presses it. */
  url?: string;
  /** Name of the shop, or the host of `url`. */
  shop?: string;
  /** Against the budget the person gave; worked out by the core, never by the model. */
  budget?: 'within' | 'over';
  /** How far over the budget, with its currency ("฿50"); only with `budget: 'over'`. */
  overBy?: string;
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
  /** When the prices were looked up (ISO time); shown as "prices checked on". */
  checkedAt?: string;
}

/** One place of a `places` card. */
export interface PlaceItem {
  /** The number on its pin and in the list, from 1. */
  n: number;
  name: string;
  address?: string;
  lat: number;
  lon: number;
  category?: string;
  hours?: string;
  phone?: string;
  /** 0-5. */
  rating?: number;
  reviews?: number;
  /** Metres from the middle of the area that was asked for. */
  distance?: number;
}

/** The map picture of a `places` card: square tiles the core stored, laid in a frame. All numbers are pixels of the frame. */
export interface PlacesMap {
  width: number;
  height: number;
  /** Side of one tile. */
  tileSize: number;
  /** `image` is an attachment id. `x`/`y` is the tile's top left corner; it may lie outside the frame, which cuts it. */
  tiles: Array<{ image: string; x: number; y: number }>;
  /** Where the point of each pin is. */
  pins: Array<{ n: number; x: number; y: number }>;
  /** Must be shown on the map ("© OpenStreetMap contributors"). */
  attribution: string;
}

/** `data` of a `places` card. Without `map` (the tiles could not be fetched) only the list is shown. */
export interface PlacesData {
  query: string;
  items: PlaceItem[];
  map?: PlacesMap;
}
