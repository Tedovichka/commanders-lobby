import { useEffect, useMemo, useRef, useState, type KeyboardEvent, type RefObject } from 'react';
import { isCustom, type MapInfo } from '../contracts';
import { mapArt } from '../maps';
import {
  filterMaps, kindOf, mapsOf, openingSection, playerCounts, searchMaps, sectionsOf, sortMaps,
  type MapSection, type MapSort, type PlayersFilter, type SizeFilter,
} from '../mapChoice';
import { fingerFirst } from '../screen';
import { armyName, count, f, t } from '../text';
import { MapPreview } from './MapPreview';
import { Segmented } from './Segmented';

/** The picture of a map in a list: loaded once it comes near the view, a sketch before it and without one. */
export function MapThumb({ map, size }: { map: MapInfo | null; size?: number }) {
  const [url, setUrl] = useState<string | null>(null);
  const box = useRef<HTMLDivElement>(null);
  useEffect(() => {
    setUrl(null);
    const element = box.current;
    if (!map || !element)
      return;
    let live = true;
    const observer = new IntersectionObserver((entries) => {
      if (!entries.some((entry) => entry.isIntersecting))
        return;
      observer.disconnect();
      void mapArt.thumbnail(map).then((found) => live && setUrl(found));
    }, { rootMargin: '240px' });
    observer.observe(element);
    return () => {
      live = false;
      observer.disconnect();
    };
  }, [map?.id]);
  return (
    <div className="map-thumb" ref={box} style={size ? { width: size, height: size } : undefined}>
      {url ? <img src={url} alt="" draggable={false} /> : <div className="map-thumb-sketch" />}
    </div>
  );
}

/** The button of the choice of a map, in place of its select: the picture, the name and the players of the map. */
export function MapButton({ map, fallbackName, disabled, onClick, buttonRef }: {
  map: MapInfo | null;
  /** The name of a map that the list has not, as one of a room of another game. */
  fallbackName?: string;
  disabled?: boolean;
  onClick: () => void;
  /** The button, for the focus to come back to when the choice closes. */
  buttonRef?: RefObject<HTMLButtonElement | null>;
}) {
  return (
    <button ref={buttonRef} type="button" className="map-button" disabled={disabled} onClick={onClick} aria-haspopup="dialog"
      aria-label={`${t('MapPicker.Change')}: ${map?.name ?? fallbackName ?? ''}`}>
      <MapThumb map={map} size={44} />
      <span className="stack" style={{ gap: 2, minWidth: 0, flex: 1 }}>
        <span className="semibold ellipsis">{map?.name ?? fallbackName ?? '—'}</span>
        <span className="faint" style={{ fontSize: 13 }}>
          {map ? count('Common.Players', map.maxPlayers) : ''}{map && isCustom(map) ? ` · ${t('MapPicker.CustomMap')}` : ''}
        </span>
      </span>
      {!disabled && <span className="map-button-change">{t('MapPicker.Change')}</span>}
    </button>
  );
}

/** The name of a section of the choice. */
const sectionName = (section: MapSection) => t('MapPicker.Section.' + section);

/** The maps a grid shows at first, and the more it shows each time its end comes into view. */
const PAGE = 120;

/** The lock of a map's own bot, as the room shows it. */
function LockMark({ size = 12 }: { size?: number }) {
  return (
    <svg width={size} height={size} viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="2.4" strokeLinecap="round" aria-hidden="true">
      <rect x="5" y="11" width="14" height="10" rx="2" /><path d="M8 11V7a4 4 0 0 1 8 0v4" />
    </svg>
  );
}

/**
 * The choice of a map (some 1300 maps): a window over the page with the sections of the maps on its
 * side (played lately, marked, the game's own, ours, defense, coop, community), a search across all of them, the
 * numbers of players, the size of the field and the order to show them in, the maps of the section in a grid of
 * pictures, and the map in hand beside them, with its starts, its field and the bot of its own. A card takes the map
 * in hand; a double click, Enter or the button chooses it. The arrows move between the maps, Esc closes; a map for
 * fewer players than the room has cannot be taken.
 */
export function MapPicker({ maps, value, recent, favorites = [], onFavorite, minPlayers = 0, onPick, onClose }: {
  maps: MapInfo[];
  value: string;
  /** The ids of the maps of this game that the player played lately, the latest first. */
  recent: string[];
  /** The ids of the maps the player marked, the latest last. */
  favorites?: string[];
  /** Marks a map or takes the mark away; none where the player cannot mark maps. */
  onFavorite?: (id: string, favorite: boolean) => void;
  /** The players of the room: a map for fewer cannot be taken. */
  minPlayers?: number;
  onPick: (id: string) => void;
  onClose: () => void;
}) {
  const [search, setSearch] = useState('');
  const [section, setSection] = useState<MapSection>(() => openingSection(maps, value, recent, favorites));
  const [players, setPlayers] = useState<PlayersFilter>('all');
  const [size, setSize] = useState<SizeFilter>('all');
  const [sort, setSort] = useState<MapSort>('name');
  const [inHand, setInHand] = useState(value);
  const [shown, setShown] = useState(PAGE);
  const grid = useRef<HTMLDivElement>(null);
  const end = useRef<HTMLDivElement>(null);
  const searchField = useRef<HTMLInputElement>(null);

  const searching = search.trim().length > 0;
  const sections = useMemo(() => sectionsOf(maps, recent, favorites), [maps, recent, favorites]);
  const base = useMemo(() => (searching ? searchMaps(maps, search) : mapsOf(section, maps, recent, favorites)),
    [maps, search, searching, section, recent, favorites]);
  const counts = useMemo(() => playerCounts(base), [base]);
  // A number of players that the list has no map for, after a new search, is as all of them.
  const forPlayers: PlayersFilter = players !== 'all' && counts.some((c) => c.players === players) ? players : 'all';
  // Played lately stays in the order played; every other list in the order chosen.
  const ordered = searching || section !== 'recent';
  const found = useMemo(() => {
    const filtered = filterMaps(base, forPlayers, size);
    return ordered ? sortMaps(filtered, sort) : filtered;
  }, [base, forPlayers, size, sort, ordered]);
  const hand = maps.find((m) => m.id === inHand) ?? null;
  const tooSmall = (map: MapInfo) => map.maxPlayers < minPlayers;
  const marked = hand ? favorites.includes(hand.id) : false;

  // A new list starts from its top, with its first page.
  useEffect(() => {
    setShown(PAGE);
    grid.current?.scrollTo({ top: 0 });
  }, [section, search, players, size, sort]);

  // More of the list as its end comes into view.
  useEffect(() => {
    const element = end.current;
    if (!element || shown >= found.length)
      return;
    const observer = new IntersectionObserver((entries) => {
      if (entries.some((entry) => entry.isIntersecting))
        setShown((n) => n + PAGE);
    }, { root: grid.current, rootMargin: '400px' });
    observer.observe(element);
    return () => observer.disconnect();
  }, [shown, found.length]);

  // The map of the choice in view when the window opens.
  useEffect(() => {
    const at = found.findIndex((m) => m.id === value);
    if (at >= PAGE)
      setShown(at + PAGE);
    requestAnimationFrame(() => grid.current?.querySelector<HTMLElement>('.map-card.chosen')?.scrollIntoView({ block: 'center' }));
    if (!fingerFirst())
      searchField.current?.focus();
  }, []);

  const choose = (map: MapInfo | null) => {
    if (map && !tooSmall(map))
      onPick(map.id);
  };
  const toSection = (next: MapSection) => {
    setSection(next);
    setSearch('');
    setPlayers('all');
    setSize('all');
  };

  /** Arrows between the cards: sideways to the next one, up and down to the nearest one of the row above or below. */
  const onGridKey = (event: KeyboardEvent<HTMLDivElement>) => {
    const cards = [...(grid.current?.querySelectorAll<HTMLButtonElement>('.map-card:not(:disabled)') ?? [])];
    const at = cards.indexOf(document.activeElement as HTMLButtonElement);
    if (at < 0 || !['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown', 'Home', 'End'].includes(event.key))
      return;
    event.preventDefault();
    const rtl = document.documentElement.dir === 'rtl';
    let next = at;
    if (event.key === 'Home')
      next = 0;
    else if (event.key === 'End')
      next = cards.length - 1;
    else if (event.key === 'ArrowLeft' || event.key === 'ArrowRight')
      next = at + ((event.key === 'ArrowRight') !== rtl ? 1 : -1);
    else {
      const here = cards[at].getBoundingClientRect();
      const down = event.key === 'ArrowDown';
      const rows = cards.map((card, index) => ({ index, box: card.getBoundingClientRect() }))
        .filter(({ box }) => (down ? box.top > here.top + 4 : box.top < here.top - 4));
      if (rows.length > 0) {
        const rowTop = down ? Math.min(...rows.map((r) => r.box.top)) : Math.max(...rows.map((r) => r.box.top));
        const row = rows.filter((r) => Math.abs(r.box.top - rowTop) < 4);
        const centre = here.left + here.width / 2;
        next = row.reduce((best, r) => (Math.abs(r.box.left + r.box.width / 2 - centre) < Math.abs(best.box.left + best.box.width / 2 - centre) ? r : best)).index;
      } else if (!down) {
        searchField.current?.focus();
        return;
      }
    }
    cards[Math.max(0, Math.min(cards.length - 1, next))]?.focus();
  };

  return (
    <div className="overlay map-overlay" onMouseDown={(event) => event.target === event.currentTarget && onClose()}
      onKeyDown={(event) => {
        if (event.key === 'Escape') {
          event.preventDefault();
          event.stopPropagation();
          onClose();
        }
      }}>
      <div className="card map-dialog" role="dialog" aria-modal="true" aria-label={t('MapPicker.Title')}>
        <div className="map-head">
          <span className="h3">{t('MapPicker.Title')}</span>
          <input ref={searchField} className="input map-search" type="search" value={search} placeholder={t('MapPicker.Search')}
            aria-label={t('MapPicker.Search')} onChange={(event) => setSearch(event.target.value)}
            onKeyDown={(event) => {
              if (event.key === 'ArrowDown' || (event.key === 'Enter' && found.length > 0)) {
                event.preventDefault();
                if (event.key === 'Enter')
                  choose(found.find((m) => !tooSmall(m)) ?? null);
                else
                  grid.current?.querySelector<HTMLButtonElement>('.map-card:not(:disabled)')?.focus();
              }
            }} />
          <span className="faint map-count">{count('MapPicker.Count', found.length)}</span>
          <button type="button" className="btn secondary map-close" onClick={onClose}>{t('Common.Close')}</button>
        </div>
        <div className="map-body">
          <nav className="map-sections" aria-label={t('MapPicker.Sections')}>
            {sections.map((s) => {
              const active = !searching && s.id === section;
              return (
                <button type="button" key={s.id} className={'map-section' + (active ? ' active' : '') + (s.id === 'official' ? ' first-kind' : '')}
                  aria-pressed={active} onClick={() => toSection(s.id)}>
                  <span className="ellipsis grow">{sectionName(s.id)}</span>
                  <span className="map-section-count">{s.count}</span>
                </button>
              );
            })}
          </nav>
          <section className="map-main">
            <div className="map-filters">
              <div className="map-players" role="group" aria-label={t('MapPicker.Size')}>
                {[{ players: 'all' as PlayersFilter, count: base.length }, ...counts].map((c) => (
                  <button type="button" key={String(c.players)} className={'map-chip' + (forPlayers === c.players ? ' on' : '')}
                    aria-pressed={forPlayers === c.players} onClick={() => setPlayers(c.players)}>
                    {c.players === 'all' ? t('MapPicker.AnySize') : c.players}<span className="map-chip-count">{c.count}</span>
                  </button>
                ))}
              </div>
              <Segmented label={t('MapPicker.Field')} value={size} onChange={setSize} compact
                options={[{ value: 'all' as SizeFilter, label: t('MapPicker.AnyField') }, { value: 'small' as SizeFilter, label: t('MapPicker.Small') },
                  { value: 'medium' as SizeFilter, label: t('MapPicker.Medium') }, { value: 'large' as SizeFilter, label: t('MapPicker.Large') }]} />
              {ordered && (
                <Segmented label={t('MapPicker.Order')} value={sort} onChange={setSort} compact
                  options={[{ value: 'name' as MapSort, label: t('MapPicker.ByName') }, { value: 'popular' as MapSort, label: t('MapPicker.Popular') },
                    { value: 'new' as MapSort, label: t('MapPicker.Newest') }]} />
              )}
            </div>
            <div className="map-grid-scroll" ref={grid} onKeyDown={onGridKey}>
              <div className="map-grid">
                {found.slice(0, shown).map((map) => {
                  const small = tooSmall(map);
                  const tag = searching || section === 'recent' || section === 'favorites';
                  return (
                    <button type="button" key={map.id} data-map={map.id}
                      className={'map-card' + (map.id === inHand ? ' chosen' : '') + (map.id === value ? ' current' : '')}
                      disabled={small} aria-pressed={map.id === inHand}
                      title={small ? f('MapPicker.TooSmall', map.maxPlayers) : map.name}
                      onClick={() => setInHand(map.id)} onFocus={() => setInHand(map.id)} onDoubleClick={() => choose(map)}
                      onKeyDown={(event) => {
                        if (event.key === 'Enter') {
                          event.preventDefault();
                          choose(map);
                        }
                      }}>
                      <MapThumb map={map} />
                      <span className="map-card-name">{map.name}</span>
                      <span className="map-card-note">
                        {count('Common.Players', map.maxPlayers)}
                        {map.bot && <span className="map-card-bot"><LockMark size={10} />{armyName(map.bot.army)}</span>}
                        {tag && <span className="map-card-custom">{sectionName(kindOf(map))}</span>}
                      </span>
                    </button>
                  );
                })}
              </div>
              {shown < found.length && <div ref={end} className="map-grid-end" />}
              {found.length === 0 && <span className="faint" style={{ padding: '24px 4px' }}>{t('MapPicker.NoMap')}</span>}
            </div>
          </section>
          <aside className="map-detail" aria-label={hand?.name ?? t('MapPicker.Title')}>
            <div className="map-detail-picture">
              <MapPreview map={hand} maxPlayers={hand?.maxPlayers ?? 0} slots={[]} height={244} />
            </div>
            <div className="map-detail-head">
              <span className="map-detail-name">{hand?.name ?? '—'}</span>
              {hand && onFavorite && (
                <button type="button" className={'map-star' + (marked ? ' on' : '')} aria-pressed={marked} aria-label={t('MapPicker.Favorite')}
                  title={t('MapPicker.Favorite')} onClick={() => onFavorite(hand.id, !marked)}>
                  <svg width="20" height="20" viewBox="0 0 24 24" fill={marked ? 'currentColor' : 'none'} stroke="currentColor" strokeWidth="2" strokeLinejoin="round" aria-hidden="true">
                    <path d="M12 3l2.7 5.6 6.1.9-4.4 4.3 1 6.1L12 17l-5.4 2.9 1-6.1-4.4-4.3 6.1-.9z" />
                  </svg>
                </button>
              )}
            </div>
            {hand && (
              <div className="map-detail-facts">
                <span>{count('Common.Players', hand.maxPlayers)}</span>
                {hand.field && hand.field.length === 2 && <span>{f('MapPicker.FieldCells', hand.field[0], hand.field[1])}</span>}
              </div>
            )}
            {hand?.bot && (
              <div className="map-detail-bot">
                <LockMark size={16} />
                <span className="semibold">{armyName(hand.bot.army)}</span>
                <span className="faint">{f('MapPicker.Start', hand.bot.startPosition + 1)}</span>
              </div>
            )}
            <div className="grow" />
            <button type="button" className="btn primary map-pick" disabled={!hand || tooSmall(hand)} onClick={() => choose(hand)}>
              {t('MapPicker.Pick')}
            </button>
          </aside>
        </div>
      </div>
    </div>
  );
}
