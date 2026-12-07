// The maps of a choice of the map (MapPicker): in sections (played lately, marked, the game's own, ours, defense,
// coop, community), found across all of them by the words of their names or their number of players, filtered by
// players and by the size of their field, and put in order by name, by the matches played on them lately or by when
// they came. No imports but types: the tests run this file as it is (web/tests, node --test).
import type { MapInfo, MapKind } from './contracts';

export type MapSection = 'recent' | 'favorites' | MapKind;
export type SizeFilter = 'all' | 'small' | 'medium' | 'large';
export type MapSort = 'name' | 'popular' | 'new';
/** All the maps of a list, or those for that many players. */
export type PlayersFilter = 'all' | number;

/** The sections in the order of the choice: the player's own first, then the kinds of maps. */
export const SECTIONS: MapSection[] = ['recent', 'favorites', 'official', 'own', 'defense', 'coop', 'community'];
const KINDS: MapKind[] = ['official', 'own', 'defense', 'coop', 'community'];

/** A map of the lobby's own files, which the lobby downloads for each player: not of the game. */
const custom = (map: MapInfo) => (map.files?.length ?? 0) > 0;

/** The kind of a map: as the lobby names it, else as an older lobby's list shows it. */
export function kindOf(map: MapInfo): MapKind {
  if (map.kind && KINDS.includes(map.kind))
    return map.kind;
  if (!custom(map))
    return 'official';
  return map.bot ? 'defense' : map.sides ? 'own' : 'community';
}

/** The size of a map's field: small up to 300×300 cells, medium up to 450×450, large beyond; null when not known. */
export function sizeOf(map: MapInfo): Exclude<SizeFilter, 'all'> | null {
  if (!map.field || map.field.length !== 2)
    return null;
  const cells = map.field[0] * map.field[1];
  return cells <= 300 * 300 ? 'small' : cells <= 450 * 450 ? 'medium' : 'large';
}

/** The maps that ids name, in the order of the ids, those the list has not left out. */
function byIds(maps: MapInfo[], ids: string[]): MapInfo[] {
  const found = new Map(maps.map((m) => [m.id, m]));
  return ids.map((id) => found.get(id)).filter((m): m is MapInfo => m !== undefined);
}

/** The maps of a section: those played lately in their order, the marked ones the latest first, a kind's all of it. */
export function mapsOf(section: MapSection, maps: MapInfo[], recentIds: string[], favoriteIds: string[]): MapInfo[] {
  if (section === 'recent')
    return byIds(maps, recentIds);
  if (section === 'favorites')
    return byIds(maps, [...favoriteIds].reverse());
  return maps.filter((m) => kindOf(m) === section);
}

/** The sections that have maps, each with how many. */
export function sectionsOf(maps: MapInfo[], recentIds: string[], favoriteIds: string[]): { id: MapSection; count: number }[] {
  return SECTIONS.map((id) => ({ id, count: mapsOf(id, maps, recentIds, favoriteIds).length })).filter((s) => s.count > 0);
}

/** The section a choice opens on: the one of the map chosen, else the first that has maps. */
export function openingSection(maps: MapInfo[], value: string, recentIds: string[], favoriteIds: string[]): MapSection {
  const chosen = maps.find((m) => m.id === value);
  if (chosen)
    return kindOf(chosen);
  return sectionsOf(maps, recentIds, favoriteIds)[0]?.id ?? 'official';
}

/** Lower case without accents, so that "e" finds "é". */
const plain = (text: string) => text.normalize('NFD').replace(/\p{M}/gu, '').toLowerCase();

/** The maps that the words of a search find: every word in the name, or a word that is a number the maps for that many. */
export function searchMaps(maps: MapInfo[], search: string): MapInfo[] {
  const words = plain(search).split(/\s+/).filter(Boolean);
  return maps.filter((map) => {
    const name = plain(map.name);
    return words.every((word) => name.includes(word) || (/^\d+$/.test(word) && map.maxPlayers === Number(word)));
  });
}

/** The numbers of players of a list's maps, the fewest first, each with how many maps take that many. */
export function playerCounts(maps: MapInfo[]): { players: number; count: number }[] {
  const counts = new Map<number, number>();
  for (const map of maps)
    counts.set(map.maxPlayers, (counts.get(map.maxPlayers) ?? 0) + 1);
  return [...counts].sort((a, b) => a[0] - b[0]).map(([players, count]) => ({ players, count }));
}

/** The maps for that many players and of that size of field. */
export function filterMaps(maps: MapInfo[], players: PlayersFilter, size: SizeFilter): MapInfo[] {
  return maps.filter((m) => (players === 'all' || m.maxPlayers === players) && (size === 'all' || sizeOf(m) === size));
}

const byName = (a: MapInfo, b: MapInfo) => a.name.localeCompare(b.name, undefined, { sensitivity: 'base', numeric: true });

/** The maps in an order: by name, the most played lately first, or the latest to come first; by name among equals. */
export function sortMaps(maps: MapInfo[], sort: MapSort): MapInfo[] {
  const key = (m: MapInfo) => (sort === 'popular' ? m.plays ?? 0 : sort === 'new' ? m.order ?? 0 : 0);
  return [...maps].sort((a, b) => key(b) - key(a) || byName(a, b));
}

/**
 * The map that a new room offers first: the one of the game that the player played last, else the first of the
 * preferred ones the game has, else its first.
 */
export function offeredMap(maps: MapInfo[], recentIds: string[], preferred: string[]): string {
  for (const id of [...recentIds, ...preferred]) {
    if (maps.some((m) => m.id === id))
      return id;
  }
  return maps[0]?.id ?? '';
}
