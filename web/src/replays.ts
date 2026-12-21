// The list of the replays (ui/Replays.tsx): its orders, the address of a page of it, the length of a game, the sides of its
// players and the link of the download. Nothing here touches the browser as it loads: the tests run it as it is.
import type { ReplayPlayer } from './contracts';

/** The orders of the list (ReplaySort of the service). */
export type ReplaySortKey = 'date' | 'length' | 'map' | 'players';
export type ReplayOrder = 'asc' | 'desc';

/** The order a column sorts in at the first click: the maps from A, the rest the newest, the longest and the most first. */
export function defaultOrder(sort: ReplaySortKey): ReplayOrder {
  return sort === 'map' ? 'asc' : 'desc';
}

/** The column clicked: the other order of the column sorted by, else that column in its first order. */
export function nextSort(current: { sort: ReplaySortKey; order: ReplayOrder }, clicked: ReplaySortKey): { sort: ReplaySortKey; order: ReplayOrder } {
  if (clicked === current.sort)
    return { sort: clicked, order: current.order === 'asc' ? 'desc' : 'asc' };
  return { sort: clicked, order: defaultOrder(clicked) };
}

/** The query of a page of the list (/api/replays): only mine with the player's session. */
export function replayQuery(query: { sort: ReplaySortKey; order: ReplayOrder; offset: number; limit: number; mine: boolean }): string {
  const params = new URLSearchParams({ sort: query.sort, order: query.order, offset: String(query.offset), limit: String(query.limit) });
  if (query.mine)
    params.set('mine', 'true');
  return '?' + params.toString();
}

/** The length of a game, as 7:05 or 1:02:09; a dash where the replay does not tell. */
export function replayLength(seconds: number): string {
  if (!(seconds > 0))
    return '—';
  const s = Math.floor(seconds);
  const ss = String(s % 60).padStart(2, '0');
  return s >= 3600 ? `${Math.floor(s / 3600)}:${String(Math.floor(s / 60) % 60).padStart(2, '0')}:${ss}` : `${Math.floor(s / 60)}:${ss}`;
}

/** The players by their teams, in the order the teams first come; a player of no team (-1) is a side alone. */
export function replaySides(players: ReplayPlayer[]): ReplayPlayer[][] {
  const sides: ReplayPlayer[][] = [];
  const byTeam = new Map<number, ReplayPlayer[]>();
  for (const player of players) {
    const side = player.team >= 0 ? byTeam.get(player.team) : undefined;
    if (side) {
      side.push(player);
      continue;
    }
    const fresh = [player];
    sides.push(fresh);
    if (player.team >= 0)
      byTeam.set(player.team, fresh);
  }
  return sides;
}

/**
 * The attributes of the link of a download. A browser saves the file of the link itself. The window of a native app keeps no
 * files, and the WebView of Android downloads nothing without a listener of its own: the link opens in the system's browser
 * there (a new window, which every shell gives to the system's browser), which saves it. The download needs no session.
 */
export function downloadLink(href: string, native: boolean): { href: string; download?: string; target?: string; rel?: string } {
  return native ? { href, target: '_blank', rel: 'noopener' } : { href, download: '' };
}
