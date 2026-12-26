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
  const isNumber = (value) => typeof value === 'number' && Number.isFinite(value);

  const isFileId = (value) => isText(value) && /^[0-9a-f-]{36}$/.test(value);

  /**
   * The full-size view of a picture: the same dark overlay chat pictures open in (app.css
   * `.lightbox`), closed by a tap, the button or Escape. The app's own helper is not on
   * `window.Mimi`, so cards build the same one here.
   */
  function bigPicture(url) {
    if (!url) return;
    const box = el('div', 'lightbox');
    const image = el('img');
    image.src = url;
    image.alt = '';
    const close = () => {
      document.removeEventListener('keydown', onKey);
      box.remove();
    };
    const onKey = (event) => {
      if (event.key === 'Escape') close();
    };
    box.append(M().button('btn ghost lightbox-close', '✕', close, t('card.close')), image);
    box.onclick = close;
    image.onerror = close;
    document.addEventListener('keydown', onKey);
    document.body.append(box);
  }

  /**
   * The picture of a product: the stored file on a white frame. Media is removed after a while,
   * so a picture that is gone says so instead of leaving an empty frame (the names of the other
   * products stay level with it). A tap opens it large.
   */
  function picture(id, name) {
    const box = el('div', 'cmp-pic');
    const missing = () => {
      box.classList.add('gone');
      box.replaceChildren(el('span', 'cmp-nopic', t('card.noPicture')));
    };
    if (!isFileId(id)) {
      missing();
      return box;
    }
    const image = el('img');
    image.alt = name;
    image.loading = 'lazy';
    image.onerror = missing;
    image.onclick = () => bigPicture(image.src);
    M()
      .blobUrl(`/api/files/${id}`)
      .then((url) => {
        image.src = url;
      })
      .catch(missing);
    box.append(image);
    return box;
  }

  const stars = (rating, reviews) => {
    if (!isNumber(rating)) return '';
    const text = `★ ${rating.toFixed(1)}`;
    return isNumber(reviews) ? `${text} (${reviews.toLocaleString()})` : text;
  };

  /** The budget badge the core worked out: green when within, warm when over. */
  function budgetBadge(item) {
    if (item.budget === 'within') return el('span', 'cmp-badge within', t('card.withinBudget'));
    if (item.budget !== 'over') return null;
    const overBy = isText(item.overBy) && item.overBy ? item.overBy : '';
    return el('span', 'cmp-badge over', overBy ? t('card.overBudget', { overBy }) : t('card.overBudgetShort'));
  }

  /** The shop's page as a small button: only http(s) is ever offered, and only opens when pressed. */
  function shopLink(item) {
    if (!isText(item.url) || !/^https?:\/\//i.test(item.url)) return null;
    let host = '';
    try {
      host = new URL(item.url).host;
    } catch {
      return null;
    }
    const link = el('a', 'cmp-shop', isText(item.shop) && item.shop ? item.shop : host);
    link.href = item.url;
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    if (host) link.title = host;
    return link;
  }

  /** One product's column of the table: picture, source, name, price, badge, stars, shop. */
  function productHead(item, withPictures) {
    const cell = el('th', 'cmp-item');
    if (withPictures) cell.append(picture(item.image, item.name));
    if (isText(item.imageSource) && item.imageSource) cell.append(el('div', 'cmp-source', item.imageSource));
    cell.append(el('div', 'cmp-name', item.name));
    if (isText(item.price) && item.price) cell.append(el('div', 'cmp-price', item.price));
    const badge = budgetBadge(item);
    if (badge) cell.append(badge);
    const rating = stars(item.rating, item.reviews);
    if (rating) cell.append(el('div', 'cmp-stars', rating));
    const shop = shopLink(item);
    if (shop) cell.append(shop);
    return cell;
  }

  /** One product as a card of the narrow layout: the same parts, then each property as label: value. */
  function productCard(item, rows, index, withPictures) {
    const card = el('div', 'cmp-card');
    if (withPictures) card.append(picture(item.image, item.name));
    if (isText(item.imageSource) && item.imageSource) card.append(el('div', 'cmp-source', item.imageSource));
    card.append(el('div', 'cmp-name', item.name));
    if (isText(item.price) && item.price) card.append(el('div', 'cmp-price', item.price));
    const badge = budgetBadge(item);
    if (badge) card.append(badge);
    const rating = stars(item.rating, item.reviews);
    if (rating) card.append(el('div', 'cmp-stars', rating));
    const shop = shopLink(item);
    if (shop) card.append(shop);
    for (const row of rows) {
      const line = el('div', 'cmp-spec');
      line.append(el('span', 'cmp-spec-label', row.label), el('span', 'cmp-spec-value', row.values[index] ?? '-'));
      card.append(line);
    }
    return card;
  }

  /**
   * `comparison_products`: a product per column (picture, name, price, stars) and a row per
   * property on a wide screen; on a narrow one each product is a card of its own, so nothing
   * needs sideways scrolling.
   */
  function comparisonProducts(data) {
    if (!isObject(data) || !Array.isArray(data.items) || data.items.length < 2 || data.items.length > 4) return null;
    if (!data.items.every((item) => isObject(item) && isText(item.name))) return null;
    const rows = Array.isArray(data.rows) ? data.rows : [];
    if (!rows.every((row) => isObject(row) && isText(row.label) && Array.isArray(row.values) && row.values.every(isText))) return null;

    const wrap = el('div', 'card cmp');
    const withPictures = data.items.some((item) => isFileId(item.image));

    const table = el('table', 'cmp-table');
    // Equal columns that never get narrower than a readable width; the box scrolls sideways on a wide screen.
    table.style.minWidth = `${84 + data.items.length * 170}px`;
    const head = el('tr');
    head.append(el('th', 'cmp-corner'));
    for (const item of data.items) head.append(productHead(item, withPictures));
    table.append(head);
    for (const row of rows) {
      const line = el('tr');
      line.append(el('th', 'cmp-label', row.label));
      data.items.forEach((_, index) => line.append(el('td', '', row.values[index] ?? '-')));
      table.append(line);
    }
    const scroll = el('div', 'cmp-scroll cmp-wide');
    scroll.append(table);
    wrap.append(scroll);

    const narrow = el('div', 'cmp-narrow');
    data.items.forEach((item, index) => narrow.append(productCard(item, rows, index, withPictures)));
    wrap.append(narrow);

    if (isText(data.checkedAt) && data.checkedAt && Number.isFinite(new Date(data.checkedAt).getTime())) {
      wrap.append(el('div', 'cmp-checked', t('card.checked', { date: M().fmtDate(data.checkedAt) })));
    }
    return wrap;
  }

  /**
   * `side_session`: a side room of this chat, offered (`opened`, under the agent's opening
   * words in the main room) or reported back (`report`, under the summary in the main room,
   * `round` counting finishes from 1). The button opens the room itself; reopening a
   * finished room is how play continues there.
   */
  function sideSession(data) {
    if (!isObject(data)) return null;
    if (!Number.isInteger(data.chatId) || !Number.isInteger(data.sessionId)) return null;
    if (data.kind !== 'opened' && data.kind !== 'report') return null;
    const round = Number.isInteger(data.round) && data.round > 0 ? data.round : 0;
    const wrap = el('div', 'card side-card');
    wrap.append(el('div', 'side-title', isText(data.title) && data.title ? data.title : t('side.title')));
    if (data.kind === 'report' && round > 0) wrap.append(el('div', 'side-round', t('side.finishedRound', { round })));
    const open = M().button('btn', t('side.enter'), () => M().openChat(data.chatId, data.sessionId));
    wrap.append(open);
    return wrap;
  }

  const isPlace = (item) => isObject(item) && isNumber(item.n) && isText(item.name) && isNumber(item.lat) && isNumber(item.lon);

  /** The map when the core sent one of the right shape; a half map is no map. */
  function placesMapData(map) {
    if (!isObject(map)) return null;
    if (!isNumber(map.width) || map.width <= 0 || !isNumber(map.height) || map.height <= 0) return null;
    if (!isNumber(map.tileSize) || map.tileSize <= 0) return null;
    if (!Array.isArray(map.tiles) || !Array.isArray(map.pins) || !isText(map.attribution)) return null;
    if (!map.tiles.every((tile) => isObject(tile) && isText(tile.image) && isNumber(tile.x) && isNumber(tile.y))) return null;
    if (!map.pins.every((pin) => isObject(pin) && isNumber(pin.n) && isNumber(pin.x) && isNumber(pin.y))) return null;
    return map;
  }

  /** One tile: an attachment id loaded like a product picture, placed in percent so the map scales. */
  function mapTile(tile, map) {
    const image = el('img', 'places-tile');
    image.alt = '';
    image.loading = 'lazy';
    image.style.left = `${(tile.x / map.width) * 100}%`;
    image.style.top = `${(tile.y / map.height) * 100}%`;
    image.style.width = `${(map.tileSize / map.width) * 100}%`;
    image.style.height = `${(map.tileSize / map.height) * 100}%`;
    const lost = () => image.remove();
    image.onerror = lost;
    M()
      .blobUrl(`/api/files/${tile.image}`)
      .then((url) => {
        image.src = url;
      })
      .catch(lost);
    return image;
  }

  /** The map frame: tiles under numbered pins, with the attribution always readable in a corner. */
  function placesMap(map, focus) {
    const box = el('div', 'places-map');
    box.style.aspectRatio = `${map.width} / ${map.height}`;
    for (const tile of map.tiles) if (isFileId(tile.image)) box.append(mapTile(tile, map));
    for (const pin of map.pins) {
      const label = t('card.pin', { n: pin.n });
      const marker = el('button', 'places-pin', String(pin.n));
      marker.style.left = `${(pin.x / map.width) * 100}%`;
      marker.style.top = `${(pin.y / map.height) * 100}%`;
      marker.title = label;
      marker.setAttribute('aria-label', label);
      marker.onclick = () => focus(pin.n);
      box.append(marker);
    }
    if (isText(map.attribution) && map.attribution.trim()) box.append(el('div', 'places-attrib', map.attribution));
    return box;
  }

  /** Metres in the app's language: metres under a kilometre, kilometres above. */
  const distanceText = (metres) =>
    metres >= 1000 ? t('card.kilometres', { n: (metres / 1000).toFixed(1) }) : t('card.metres', { n: Math.round(metres) });

  /** The "Directions" button: a Google Maps link built from the two numbers only. */
  function directions(item) {
    if (!isNumber(item.lat) || !isNumber(item.lon)) return null;
    const coord = (value) => String(Number(value.toFixed(6)));
    const link = el('a', 'btn places-go', t('card.directions'));
    link.href = `https://www.google.com/maps/dir/?api=1&destination=${coord(item.lat)},${coord(item.lon)}`;
    link.target = '_blank';
    link.rel = 'noopener noreferrer';
    return link;
  }

  /**
   * The kind of a place, [Thai, English]. The map data says "convenience" or "fast_food" whatever
   * the language is. (The Windows app holds the same list: Mimi.Core/Chat/PlaceCategories.cs.)
   */
  const PLACE_KINDS = {
    convenience: ['ร้านสะดวกซื้อ', 'Convenience store'],
    supermarket: ['ซูเปอร์มาร์เก็ต', 'Supermarket'],
    mall: ['ห้างสรรพสินค้า', 'Shopping mall'],
    department_store: ['ห้างสรรพสินค้า', 'Department store'],
    marketplace: ['ตลาด', 'Market'],
    restaurant: ['ร้านอาหาร', 'Restaurant'],
    fast_food: ['อาหารจานด่วน', 'Fast food'],
    food_court: ['ศูนย์อาหาร', 'Food court'],
    cafe: ['คาเฟ่', 'Café'],
    bar: ['บาร์', 'Bar'],
    pub: ['ผับ', 'Pub'],
    nightclub: ['ไนต์คลับ', 'Nightclub'],
    ice_cream: ['ร้านไอศกรีม', 'Ice cream'],
    bakery: ['ร้านเบเกอรี่', 'Bakery'],
    hotel: ['โรงแรม', 'Hotel'],
    hostel: ['โฮสเทล', 'Hostel'],
    guest_house: ['เกสต์เฮาส์', 'Guest house'],
    motel: ['โมเทล', 'Motel'],
    apartments: ['อพาร์ตเมนต์', 'Apartments'],
    clothes: ['ร้านเสื้อผ้า', 'Clothes shop'],
    shoes: ['ร้านรองเท้า', 'Shoe shop'],
    electronics: ['ร้านเครื่องใช้ไฟฟ้า', 'Electronics shop'],
    mobile_phone: ['ร้านมือถือ', 'Phone shop'],
    computer: ['ร้านคอมพิวเตอร์', 'Computer shop'],
    hardware: ['ร้านวัสดุก่อสร้าง', 'Hardware shop'],
    furniture: ['ร้านเฟอร์นิเจอร์', 'Furniture shop'],
    books: ['ร้านหนังสือ', 'Bookshop'],
    stationery: ['ร้านเครื่องเขียน', 'Stationery shop'],
    florist: ['ร้านดอกไม้', 'Florist'],
    jewelry: ['ร้านเครื่องประดับ', 'Jewellery shop'],
    optician: ['ร้านแว่นตา', 'Optician'],
    pet: ['ร้านสัตว์เลี้ยง', 'Pet shop'],
    hairdresser: ['ร้านทำผม', 'Hairdresser'],
    beauty: ['ร้านเสริมสวย', 'Beauty salon'],
    massage: ['ร้านนวด', 'Massage'],
    laundry: ['ร้านซักรีด', 'Laundry'],
    car: ['ร้านขายรถ', 'Car dealer'],
    car_repair: ['อู่ซ่อมรถ', 'Car repair'],
    car_wash: ['ล้างรถ', 'Car wash'],
    car_rental: ['รถเช่า', 'Car rental'],
    motorcycle: ['ร้านมอเตอร์ไซค์', 'Motorcycle shop'],
    bicycle: ['ร้านจักรยาน', 'Bicycle shop'],
    pharmacy: ['ร้านขายยา', 'Pharmacy'],
    hospital: ['โรงพยาบาล', 'Hospital'],
    clinic: ['คลินิก', 'Clinic'],
    doctors: ['คลินิกแพทย์', 'Doctor'],
    dentist: ['คลินิกทันตกรรม', 'Dentist'],
    veterinary: ['คลินิกสัตว์', 'Vet'],
    bank: ['ธนาคาร', 'Bank'],
    atm: ['ตู้ ATM', 'ATM'],
    bureau_de_change: ['ร้านแลกเงิน', 'Currency exchange'],
    post_office: ['ไปรษณีย์', 'Post office'],
    police: ['สถานีตำรวจ', 'Police station'],
    fire_station: ['สถานีดับเพลิง', 'Fire station'],
    townhall: ['ที่ทำการท้องถิ่น', 'Town hall'],
    embassy: ['สถานทูต', 'Embassy'],
    fuel: ['ปั๊มน้ำมัน', 'Petrol station'],
    charging_station: ['สถานีชาร์จรถไฟฟ้า', 'EV charging station'],
    parking: ['ที่จอดรถ', 'Parking'],
    bus_station: ['สถานีขนส่ง', 'Bus station'],
    bus_stop: ['ป้ายรถเมล์', 'Bus stop'],
    station: ['สถานีรถไฟ', 'Station'],
    ferry_terminal: ['ท่าเรือ', 'Ferry terminal'],
    aerodrome: ['สนามบิน', 'Airport'],
    taxi: ['จุดเรียกแท็กซี่', 'Taxi stand'],
    school: ['โรงเรียน', 'School'],
    kindergarten: ['โรงเรียนอนุบาล', 'Kindergarten'],
    college: ['วิทยาลัย', 'College'],
    university: ['มหาวิทยาลัย', 'University'],
    library: ['ห้องสมุด', 'Library'],
    museum: ['พิพิธภัณฑ์', 'Museum'],
    gallery: ['แกลเลอรี', 'Gallery'],
    attraction: ['สถานที่ท่องเที่ยว', 'Attraction'],
    viewpoint: ['จุดชมวิว', 'Viewpoint'],
    theme_park: ['สวนสนุก', 'Theme park'],
    zoo: ['สวนสัตว์', 'Zoo'],
    park: ['สวนสาธารณะ', 'Park'],
    garden: ['สวน', 'Garden'],
    playground: ['สนามเด็กเล่น', 'Playground'],
    beach: ['ชายหาด', 'Beach'],
    sports_centre: ['ศูนย์กีฬา', 'Sports centre'],
    fitness_centre: ['ฟิตเนส', 'Gym'],
    swimming_pool: ['สระว่ายน้ำ', 'Swimming pool'],
    stadium: ['สนามกีฬา', 'Stadium'],
    cinema: ['โรงภาพยนตร์', 'Cinema'],
    theatre: ['โรงละคร', 'Theatre'],
    place_of_worship: ['ศาสนสถาน', 'Place of worship'],
    coworking_space: ['โคเวิร์กกิงสเปซ', 'Coworking space'],
    toilets: ['ห้องน้ำสาธารณะ', 'Toilets'],
  };
  /** The same kinds as the paid map search writes them. */
  const PLACE_ALIASES = {
    convenience_store: 'convenience',
    shopping_mall: 'mall',
    coffee_shop: 'cafe',
    gas_station: 'fuel',
    gym: 'fitness_centre',
    airport: 'aerodrome',
    apartment: 'apartments',
    train_station: 'station',
    drugstore: 'pharmacy',
    doityourself: 'hardware',
    market: 'marketplace',
  };

  /** What to show for a kind: a name of ours, the word as it came, or nothing for "yes". */
  function placeKind(category) {
    if (!isText(category)) return '';
    const words = category.trim().replaceAll('_', ' ');
    if (words.toLowerCase() === 'yes') return '';
    const key = words.toLowerCase().replaceAll(' ', '_');
    const id = Object.hasOwn(PLACE_ALIASES, key) ? PLACE_ALIASES[key] : key;
    return Object.hasOwn(PLACE_KINDS, id) ? PLACE_KINDS[id][window.MimiI18n?.current() === 'en' ? 1 : 0] : words;
  }

  /** One place of the list: its number, name and address, then what is known of it and a way there. */
  function placeRow(item) {
    const row = el('div', 'places-row');
    row.append(el('span', 'places-n', String(item.n)));
    const body = el('div', 'places-body');
    body.append(el('div', 'places-name', item.name));
    if (isText(item.address) && item.address) body.append(el('div', 'places-addr', item.address));
    const meta = el('div', 'places-meta');
    const kind = placeKind(item.category);
    if (kind) meta.append(el('span', 'places-tag', kind));
    if (isText(item.hours) && item.hours) meta.append(el('span', '', item.hours));
    if (isText(item.phone) && item.phone) meta.append(el('span', '', item.phone));
    const rating = stars(item.rating, item.reviews);
    if (rating) meta.append(el('span', 'places-stars', rating));
    if (isNumber(item.distance)) meta.append(el('span', '', distanceText(item.distance)));
    if (meta.childNodes.length > 0) body.append(meta);
    const go = directions(item);
    if (go) body.append(go);
    row.append(body);
    return row;
  }

  /**
   * `places`: the map of the area (tiles and numbered pins) and the numbered list under it.
   * A pin jumps to its row. Without a map (the tiles could not be fetched) the list stays and
   * a short line says so; a card of the wrong shape is drawn as its fallback.
   */
  function places(data) {
    if (!isObject(data) || !Array.isArray(data.items) || data.items.length === 0) return null;
    if (!data.items.every(isPlace)) return null;
    const hasMap = data.map !== undefined && data.map !== null;
    const map = hasMap ? placesMapData(data.map) : null;
    if (hasMap && !map) return null;

    const wrap = el('div', 'card places-card');
    const rowByN = new Map();
    const focus = (n) => {
      const row = rowByN.get(n);
      if (!row) return;
      if (row.scrollIntoView) row.scrollIntoView({ behavior: 'smooth', block: 'nearest' });
      row.classList.remove('flash');
      void row.offsetWidth; // restart the highlight when the same pin is pressed again
      row.classList.add('flash');
      setTimeout(() => row.classList.remove('flash'), 1800);
    };
    if (map) wrap.append(placesMap(map, focus));
    else wrap.append(el('div', 'places-nomap', t('card.mapFailed')));
    const list = el('div', 'places-list');
    for (const item of data.items) {
      const row = placeRow(item);
      rowByN.set(item.n, row);
      list.append(row);
    }
    wrap.append(list);
    return wrap;
  }

  const CATALOG = { comparison_products: comparisonProducts, places, side_session: sideSession };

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
