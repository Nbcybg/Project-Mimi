// Cards: components an agent shows under its message (see packages/shared/src/cards.ts).
// A card is plain data { type, fallback, data }; this file is the catalog that draws each `type`.
// A type this app does not know, or data that does not have the expected shape, is drawn from
// the card's `fallback` (markdown) instead, so an older app never shows an empty hole.
// Everything is built with DOM text nodes; nothing from a card is ever parsed as HTML, and a
// picture is only ever an attachment id fetched from the core.
(() => {
  'use strict';
  const M = () => window.Mimi;
  const el = (tag, cls, text) => M().el(tag, cls, text);

  const isText = (value) => typeof value === 'string';
  const isObject = (value) => typeof value === 'object' && value !== null && !Array.isArray(value);

  const isFileId = (value) => isText(value) && /^[0-9a-f-]{36}$/.test(value);

  /**
   * The picture of a product: the stored file. Media is removed after a while, so a picture that is gone
   * leaves an empty frame (the names of the other products stay level with it).
   */
  function picture(id, name) {
    const box = el('div', 'cmp-pic');
    if (!isFileId(id)) {
      box.classList.add('gone');
      return box;
    }
    const image = el('img');
    image.alt = name;
    image.loading = 'lazy';
    const lost = () => {
      box.classList.add('gone');
      image.remove();
    };
    image.onerror = lost;
    M()
      .blobUrl(`/api/files/${id}`)
      .then((url) => {
        image.src = url;
      })
      .catch(lost);
    box.append(image);
    return box;
  }

  const stars = (rating, reviews) => {
    if (typeof rating !== 'number' || !Number.isFinite(rating)) return '';
    const text = `★ ${rating.toFixed(1)}`;
    return typeof reviews === 'number' && Number.isFinite(reviews) ? `${text} (${reviews.toLocaleString()})` : text;
  };

  /** `comparison_products`: a product per column (picture, name, price, stars) and a row per property. */
  function comparisonProducts(data) {
    if (!isObject(data) || !Array.isArray(data.items) || data.items.length < 2 || data.items.length > 4) return null;
    if (!data.items.every((item) => isObject(item) && isText(item.name))) return null;
    const rows = Array.isArray(data.rows) ? data.rows : [];
    if (!rows.every((row) => isObject(row) && isText(row.label) && Array.isArray(row.values) && row.values.every(isText))) return null;

    const table = el('table', 'cmp-table');
    // Equal columns that never get narrower than a readable width; the box scrolls sideways on a phone.
    table.style.minWidth = `${84 + data.items.length * 150}px`;
    const withPictures = data.items.some((item) => isFileId(item.image));
    const head = el('tr');
    head.append(el('th', 'cmp-corner'));
    for (const item of data.items) {
      const cell = el('th', 'cmp-item');
      if (withPictures) cell.append(picture(item.image, item.name));
      cell.append(el('div', 'cmp-name', item.name));
      if (isText(item.price) && item.price) cell.append(el('div', 'cmp-price', item.price));
      const rating = stars(item.rating, item.reviews);
      if (rating) cell.append(el('div', 'cmp-stars', rating));
      head.append(cell);
    }
    table.append(head);
    for (const row of rows) {
      const line = el('tr');
      line.append(el('th', 'cmp-label', row.label));
      data.items.forEach((_, index) => line.append(el('td', '', row.values[index] ?? '-')));
      table.append(line);
    }
    const wrap = el('div', 'card cmp');
    const scroll = el('div', 'cmp-scroll');
    scroll.append(table);
    wrap.append(scroll);
    return wrap;
  }

  const CATALOG = { comparison_products: comparisonProducts };

  /** The node of a card; unknown or damaged cards are drawn as their markdown fallback. */
  function node(card) {
    const draw = isObject(card) && isText(card.type) ? CATALOG[card.type] : undefined;
    if (draw) {
      try {
        const drawn = draw(card.data);
        if (drawn) return drawn;
      } catch {
        // fall through to the fallback
      }
    }
    const bubble = el('div', 'tx');
    M().renderText(bubble, isObject(card) && isText(card.fallback) ? card.fallback : '', null);
    return bubble;
  }

  /** A box with the cards of one message, or null when it has none. */
  function box(cards) {
    if (!Array.isArray(cards) || cards.length === 0) return null;
    const wrap = el('div', 'cards');
    for (const card of cards) wrap.append(node(card));
    return wrap;
  }

  window.MimiCards = { node, box, types: Object.keys(CATALOG) };
})();
