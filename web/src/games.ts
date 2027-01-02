// The games of the lobby in the page: who plays each now, whether this browser has it, and the game of the engine
// kept in step with the room and the match of the player, which the lobby hears of (SetGame).
import { GameIds, SlotState, type GameInfo } from './contracts';
import { engine, ENGINE_PATH, nativeShell, shellGames, ticketPin } from './engine';
import { lobby, type LobbyView } from './lobby';
import { siteArchive, type ArchiveFile } from './mapArt';
import { mapArt } from './maps';
import { modStore } from './modStore';
import { decimal, f, t } from './text';

const PLAIN = { background: '#1A2029', border: '#3A4452', text: '#C4CCD6', swatch: '#8A95A3', tile: '#2A323D', tileText: '#E9EDF2' };

/** A game by its id, or a plain stand-in for one the page does not know: a lobby of before the games names none. */
export function gameOf(id: string | undefined | null): GameInfo {
  const wanted = id || GameIds.Default;
  return lobby.findGame(wanted) ?? {
    id: wanted, name: wanted === GameIds.Default ? 'Community Patch' : wanted, tag: wanted === GameIds.Default ? 'Community Patch' : wanted,
    short: '', tagline: '', version: '', byline: '', description: '', status: 'builtin', size: 0, dataChecksum: '', index: '',
    isDefault: wanted === GameIds.Default, ladder: wanted === GameIds.Default, year: 0, authors: [], creditsNote: '', links: [], source: null,
    needs: '', permission: '', colors: PLAIN, armies: [], maps: [], playingNow: 0, rooms: 0, thisWeek: 0,
  };
}

// The pictures of the games, bundled with the page, by the file name that the catalog gives (GameInfo.icon).
const ICONS = import.meta.glob('./assets/games/*.{png,webp}', { eager: true, query: '?url', import: 'default' }) as Record<string, string>;

/** The address of a game's picture; null for a game without one, which shows its initials or its color instead. */
export function gameIcon(game: GameInfo): string | null {
  return game.icon ? ICONS[`./assets/games/${game.icon}`] ?? null : null;
}

/** The games that rooms may play: all but those that are coming. */
export const playable = (games: GameInfo[]) => games.filter((g) => g.status !== 'soon');

/** Who plays each game now, from the rooms and matches the page has: the people of its rooms and running matches. */
export function liveCounts(view: LobbyView): Map<string, { playing: number; rooms: number }> {
  const counts = new Map<string, { playing: number; rooms: number }>();
  const add = (game: string, playing: number) => {
    const count = counts.get(game) ?? { playing: 0, rooms: 0 };
    counts.set(game, { playing: count.playing + playing, rooms: count.rooms + 1 });
  };
  for (const room of view.rooms)
    add(room.game || GameIds.Default, room.slots.filter((s) => s.state === SlotState.Player).length);
  for (const match of view.matches)
    add(match.game || GameIds.Default, match.players.length);
  return counts;
}

/**
 * Whether this client runs the game at all. A browser runs each of them, and so does the native client whose shell gets
 * them (bridge 2, shellGames). An older shell starts the engine with the patch of the site alone, so 1.04 and the mods
 * are for the browser there. A game with an engine of its own (enginePath) is one page of the site, which a shell has not.
 */
export const runsHere = (game: GameInfo) => !nativeShell
  || (!game.enginePath && (shellGames || game.id === GameIds.Default));

/**
 * Whether this client can play the game now: the patch comes with the site, 1.04 from the folder; a mod once kept in this
 * browser. The shell of the native client gets each when a room or a match wants it.
 */
export function inBrowser(game: GameInfo): boolean {
  return runsHere(game) && (shellGames || game.status === 'builtin' || game.status === 'folder'
    || (game.status === 'download' && modStore.state(game.id).status === 'ready'));
}

/** A size in GB or MB, as "1.7 GB". */
export function sizeText(bytes: number): string {
  return bytes >= 1e9 ? f('Common.Gigabytes', decimal(bytes / 1e9)) : f('Common.Megabytes', Math.max(1, Math.round(bytes / 1e6)));
}

/**
 * Keeps the engine on the game of the player's room, or of the match that starts for him, and tells the lobby the game it
 * runs and how far it is with that of the room: the room holds his seat meanwhile, and starts no match without it.
 */
class GameSync {
  /** The game whose data the engine last came up with: it runs that one until it is up with another. */
  private ready = '';
  private sent = '';
  private switching = false;
  /** The game that could not be had for the room or match that wants it now: not tried again until RETRY. */
  private failed = '';
  /** Why, for the room to say. */
  private failure: GameFailure | null = null;
  /** RETRY: the shell's reason of the try before counts no more. */
  private retrying = false;
  private readonly listeners = new Set<() => void>();

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  getFailure = () => this.failure;

  /**
   * A match that the player chose to WATCH, of a game that the engine gets first: the mod where this browser downloads
   * it (getMod, in the click), then the engine on its game, then the ticket of a spectator.
   */
  private watch: WatchRequest | null = null;

  getWatch = () => this.watch;

  /** WATCH: the match of that game, watched once the engine runs its game; with replay, the replay of that id, which a game server plays. */
  startWatch(matchId: string, game: string, replay = false) {
    this.setWatch({ matchId, game, downloading: false, replay });
    this.update();
  }

  /** The player gave up waiting, or the match went: the engine stays as it is. */
  cancelWatch(why = '') {
    if (!this.watch)
      return;
    this.setWatch(null);
    if (why)
      lobby.showNotice(why);
  }

  private setWatch(watch: WatchRequest | null) {
    this.watch = watch;
    for (const listener of this.listeners)
      listener();
  }

  /**
   * The benchmark that the player started on a game: its mod first where this browser downloads it (getMod, in the click),
   * then the engine on its game, then its recording played on this client (engine.runBenchmark).
   */
  private bench: BenchRequest | null = null;

  getBench = () => this.bench;

  /** RUN THE BENCHMARK on that game, at that detail or the player's. */
  startBench(game: string, detail?: string) {
    this.setBench({ game, detail, downloading: false });
    this.update();
  }

  /** The mod could not be had, or the player stopped it: no benchmark. */
  cancelBench(why = '') {
    if (!this.bench)
      return;
    this.setBench(null);
    if (why)
      engine.benchmarkFailed(why);
  }

  private setBench(bench: BenchRequest | null) {
    this.bench = bench;
    for (const listener of this.listeners)
      listener();
  }

  /** The steps of a benchmark: its mod's download, which may end without it, then the run once the engine has its game. */
  private followBench() {
    const bench = this.bench;
    if (!bench)
      return;
    const info = lobby.findGame(bench.game);
    if (!info) {
      this.cancelBench(f('Error.GameNotInLobby', bench.game));
      return;
    }
    if (info.status === 'download' && !nativeShell) {
      const mod = modStore.state(info.id);
      if (mod.status === 'downloading' && !bench.downloading)
        this.bench = { ...bench, downloading: true };
      if (mod.status === 'error' || (mod.status === 'missing' && bench.downloading)) {
        this.cancelBench(mod.error);
        return;
      }
    }
    const engineView = engine.get();
    if (engine.game.id === bench.game && engine.readyWithGame && engineView.state === 'ready' && !engineView.restarting && !this.switching) {
      this.setBench(null);
      void engine.runBenchmark(info, bench.detail);
    }
  }

  /** The game of the room, tried again. */
  retry() {
    this.failed = '';
    this.retrying = true;
    this.setFailure(null);
    this.update();
  }

  private setFailure(failure: GameFailure | null) {
    if (failure?.game === this.failure?.game && failure?.message === this.failure?.message)
      return;
    this.failure = failure;
    for (const listener of this.listeners)
      listener();
  }

  /** The steps of a match to watch: its mod's download, which may end without it, and the ticket once the engine runs its game. */
  private followWatch() {
    const watch = this.watch;
    if (!watch)
      return;
    const view = lobby.get();
    // A replay stays to watch; a match may end meanwhile.
    if (!watch.replay && !view.matches.some((m) => m.id === watch.matchId)) {
      this.cancelWatch(t('Games.WatchEnded'));
      return;
    }
    const info = lobby.findGame(watch.game);
    if (info?.status === 'download' && !nativeShell) {
      const mod = modStore.state(info.id);
      if (mod.status === 'downloading' && !watch.downloading)
        this.watch = { ...watch, downloading: true };
      // Stopped (CANCEL of the download) or failed: no match to watch without it.
      if (mod.status === 'error' || (mod.status === 'missing' && watch.downloading)) {
        this.cancelWatch(mod.error);
        return;
      }
    }
    const engineView = engine.get();
    if (engine.game.id === watch.game && engine.readyWithGame && engineView.state === 'ready' && !engineView.restarting && !this.switching) {
      this.setWatch(null);
      void lobby.run(() => (watch.replay ? lobby.watchReplay(watch.matchId) : lobby.spectate(watch.matchId)));
    }
  }

  private looked = new Set<string>();
  /** The mods whose archives the pictures of the maps have. */
  private pictured = new Set<string>();

  start() {
    lobby.subscribe(() => this.update());
    engine.subscribe(() => this.update());
    modStore.subscribe(() => this.update());
  }

  /** How far the page is with the game it gets, 0 to 95: the download of a mod, then that of the engine as it loads. */
  private loadPercent(game: string): number {
    const mod = modStore.state(game);
    if (mod.status === 'downloading')
      return Math.min(90, Math.floor((mod.done / Math.max(1, mod.total)) * 90));
    // A kept mod: the engine starts again with it, from the files here.
    if (mod.status === 'ready')
      return engine.game.id === game ? 95 : 90;
    if (engine.game.id !== game)
      return 0;
    const download = engine.get().download;
    if (!download || download.totalBytes <= 0)
      return 5;
    return Math.min(95, 5 + Math.floor((download.bytes / download.totalBytes) * 90));
  }

  private update() {
    const view = lobby.get();
    const game = engine.get();
    if (engine.readyWithGame && game.state === 'ready')
      this.ready = engine.game.id;
    // Where the mods of the lobby are kept, looked at once a visit without asking the player anything: in the game folder,
    // or among those that the shell of the native client keeps.
    for (const mod of view.games.filter((g) => g.status === 'download' && g.index && (!nativeShell || shellGames) && !this.looked.has(g.id))) {
      this.looked.add(mod.id);
      void modStore.look(mod);
    }
    // The pictures of a mod's own maps come from its archives: those kept in the game folder; in the native client, whose
    // shell keeps them where the page cannot read them, the site's copies of the same archives, read in parts.
    for (const mod of view.games.filter((g) => g.status === 'download' && g.index && !this.pictured.has(g.id)
      && (nativeShell ? shellGames : modStore.state(g.id).status === 'ready'))) {
      this.pictured.add(mod.id);
      const archives: Promise<ArchiveFile[]> = nativeShell
        ? modStore.index(mod).then((index) => index.archives.filter((a) => /\.big$/i.test(a.name))
          .map((a) => siteArchive(new URL(a.url, new URL(mod.index, location.href)).href, a.size)))
        : modStore.files(mod).then((files) => files.filter((f) => /\.big$/i.test(f.name)));
      void archives.then((list) => mapArt.useModArchives(mod.id, list), () => this.pictured.delete(mod.id));
    }

    this.followWatch();
    this.followBench();
    // The game the page must run: that of the match that starts for the player, or that he chose to watch or benchmark,
    // else of his room.
    const wanted = view.starting?.game || this.watch?.game || this.bench?.game || view.myRoom?.game || '';
    // The versions it runs that game with: those of the match that starts, which may be of the build before a deploy
    // (GameTicket.enginePath), else the engine of the game (GameInfo.enginePath), else the page's own; the engine changes
    // for them as for another game.
    const pin = ticketPin(view.starting);
    const wantedPath = pin?.enginePath || lobby.findGame(wanted)?.enginePath || ENGINE_PATH;
    const otherVersions = wantedPath !== engine.enginePath || (!!pin?.index && pin.index !== engine.game.index)
      || (!!pin?.dataChecksum && pin.dataChecksum !== engine.game.dataChecksum);
    if (wanted !== this.failed)
      this.failed = '';
    if (this.failure && this.failure.game !== wanted)
      this.setFailure(null);
    // The shell of the native client keeps why the game of its last useGame could not be had, also over a page that
    // loaded again.
    const shellError = nativeShell?.gameError;
    if (shellError && shellError.id === wanted && wanted !== engine.game.id && !this.switching && !this.retrying) {
      this.failed = wanted;
      this.setFailure({ game: wanted, message: shellError.message });
    }
    if (wanted && (wanted !== engine.game.id || otherVersions) && wanted !== this.failed && !this.switching && game.state === 'ready' && !game.restarting
      && !game.benchmark?.running) {
      const info = lobby.findGame(wanted);
      if (info && inBrowser(info)) {
        this.switching = true;
        // A mod kept in this browser goes to the engine as its files; the shell of the native client gets it itself.
        const mod = info.status === 'download' && !nativeShell
          ? modStore.files(info).then((files) => ({ version: modStore.state(info.id).version, files })) : Promise.resolve(undefined);
        this.retrying = false;
        void mod.then((files) => engine.useGame(info, files, pin))
          .then(() => {
            // The shell of the native client keeps the mod it got: its card and the rooms of it say so now.
            if (nativeShell && info.status === 'download')
              void modStore.nativeDownloaded(info);
          })
          .catch((error: unknown) => {
            // Not again for this room or match until RETRY: the room says why; elsewhere a notice.
            const message = error instanceof Error ? error.message : String(error);
            this.failed = wanted;
            this.setFailure({ game: wanted, message });
            if (this.watch?.game === wanted)
              this.cancelWatch(message);
            else if (this.bench?.game === wanted)
              this.cancelBench(message);
            else if (lobby.get().myRoom?.game !== wanted)
              lobby.showNotice(message);
          })
          .finally(() => {
            this.switching = false;
            this.update();
          });
      }
    }

    if (view.phase !== 'online' || !this.ready) {
      this.sent = '';
      return;
    }
    const room = view.myRoom;
    // Steps of 5 percent are enough for the others to see.
    const progress = !room || room.game === this.ready ? 100 : Math.floor(this.loadPercent(room.game) / 5) * 5;
    const key = `${this.ready}|${progress}|${room?.id ?? ''}`;
    if (key === this.sent)
      return;
    this.sent = key;
    // A lobby of before the games has no SetGame: it is told again at the next change, not at each one before.
    void lobby.setGame(this.ready, progress).catch(() => {});
  }
}

export const gameSync = new GameSync();

/** A game that could not be had for the room or match that wants it, and why. */
export interface GameFailure { game: string; message: string }

/** A match to WATCH while its game comes: downloading, once its mod's download was seen to run. */
/** replay: matchId is that of a replay of the REPLAYS page, not of a match that is on. */
export interface WatchRequest { matchId: string; game: string; downloading: boolean; replay?: boolean }
export interface BenchRequest { game: string; detail?: string; downloading: boolean }
