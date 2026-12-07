// Whether this client can WATCH a match of a game, and what it does first (Games.tsx). No import here, for node --test
// (tests/watch.test.ts).

/**
 * What of a game the rule needs: its status in the catalog, whether this client has it now (a mod: kept in this browser,
 * or by the shell of the native client), and whether it is the default one.
 */
export interface WatchGame { status: string; ready: boolean; isDefault: boolean }

/**
 * What of this client the rule needs: the native client, whose shell gets every game from bridge 2 (shellGames); a browser,
 * which keeps mods in the game folder where it may write it (folder: File System Access, Brave with its setting, or none).
 */
export interface WatchClient { native: boolean; shellGames: boolean; folder: 'yes' | 'brave' | 'no' | 'native' }

/**
 * watch: WATCH switches the engine to the game and watches; get: the mod must download first, which WATCH asks about
 * before anything starts (watchClick), then the same; old-shell, no-mods, soon: WATCH stays greyed, with the reason.
 */
export type WatchVerdict = 'watch' | 'get' | 'old-shell' | 'no-mods' | 'soon';

export function watchVerdict(game: WatchGame, client: WatchClient): WatchVerdict {
  if (game.status === 'soon')
    return 'soon';
  // The shell of the native client downloads a mod itself, when the engine switches to it: still a download to ask about.
  if (client.native) {
    if (!client.shellGames && !game.isDefault)
      return 'old-shell';
    return game.status === 'download' && !game.ready ? 'get' : 'watch';
  }
  if (game.status !== 'download' || game.ready)
    return 'watch';
  // Brave without its setting gets the steps to it on the click, as for a room.
  return client.folder === 'no' ? 'no-mods' : 'get';
}

/**
 * WATCH pressed: a mod that must download first only opens the question (DOWNLOAD AND WATCH or CANCEL), and nothing
 * starts until its answer; a game this client has is watched at once; a greyed one does nothing.
 */
export function watchClick(verdict: WatchVerdict, steps: { ask(): void; watch(): void }) {
  if (verdict === 'get')
    steps.ask();
  else if (verdict === 'watch')
    steps.watch();
}
