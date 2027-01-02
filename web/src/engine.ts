import { clientSettings, type Renderer } from './clientSettings';
import { benchmarkAddress, benchmarkText, stoppedByPlayer } from './benchmark';
import { GameIds, type GameInfo, type GameTicket } from './contracts';
import { nextDownload, type LoadProgress } from './download';
import { controlBarChoice, indexWithControlBar, isPatchIndex, PATCH_INDEX } from './controlBar';
import { checkGameFolder, checkStoredFiles, expectedDataChecksum, NOT_KEPT, type CheckProgress, type FolderEntry, type StoredFile } from './gameCheck';
import { touchHelpTexts } from './screen';
import { loadedBuild } from './siteVersion';
import { english, f, languageStore, t } from './text';
import { ZipError, zipEntries } from './zipEntries';

// The game in the browser: the page of the browser port (GeneralsGameCode web/page) in a frame of
// the same site at /engine/, driven through its window.commanders. In the native client (the shell of
// GeneralsGameCode native/shell, docs/native-client/DESIGN.md) the page is the lobby in a webview, and
// window.commandersNative of the shell stands in for window.commanders: the engine runs as a process of
// its own on the player's machine, from the folder of Zero Hour that the shell finds, and no frame is drawn.

/** The seconds a check of a picked folder may take before it reports itself (folder-slow). */
const FOLDER_SLOW_S = 300;

/** window.commanders of the engine page, as far as the lobby uses it. */
export interface Commanders extends EventTarget {
  version: number;
  state: 'idle' | 'loading' | 'ready' | 'match' | 'quit' | 'crashed' | string;
  dataChecksum: string;
  startMatch(ticket: unknown, clientConfigText?: string, options?: { cameraHeight?: number; smoothMotion?: boolean; maxFps?: number }): Promise<void>;
  leaveMatch(options?: { surrender?: boolean }): Promise<void>;
  addMaps(files: { path: string; data: ArrayBuffer }[]): Promise<unknown>;
  listMaps(): Promise<string[]>;
  /** Whether a match on the custom map of this folder would find it, by the engine's own map cache. */
  hasMap?(folder: string): Promise<boolean>;
  setLobby(url: string): void;
  /**
   * The archives of a mod for the next start of the engine, as { name, data }: before a folder is given, its first start
   * takes them. The name of the game goes with them for the texts of the page, where the page reads it.
   */
  useMod?(archives: { name: string; data: Blob }[], options?: { name?: string }): Promise<string | null>;
  /** A file of the folder of the game that the player picked, when the page has it. */
  readGameFile?(path: string): Promise<Blob | null>;
  /** Starts the engine on the files of the folder of the game that the lobby picked. */
  useFolder?(files: FileList | File[] | FolderEntry[]): Promise<void>;
  /** What of the game this browser keeps (the private file system of the site), or null. */
  hasStoredData?(): Promise<StoredData | null>;
  /** Keeps the files of the folder the engine runs on in this browser; events storeprogress. */
  storeData?(options?: { leaveOut?: string[] }): Promise<{ persisted: boolean; bytes: number }>;
  /** Starts the engine on the files kept in this browser, as useFolder does. */
  useStoredData?(options?: { verify?: boolean }): Promise<unknown>;
  clearStoredData?(): Promise<unknown>;
  /** The session of the player for the problem reports that the page sends, or null without one. */
  setReportAuth?(token: string | null): void;
  /** The words of the help of the keys of the fingers over a match in the language shown (screen.ts touchHelpTexts). */
  setTouchHelp?(texts: Record<string, string>): void;
  /** The version of the protocol of the engine, once it is up. */
  protocolVersion?: number;
  /**
   * What the engine draws with, once it is up: 'webgpu' or 'webgl'. A page asked for WebGPU in a browser that does not
   * draw with it starts on WebGL 2 by itself, and says 'webgl'.
   */
  renderer?: string;
  /** Why WebGPU does not draw though the page was asked for it, '' when it does: for a look at the page. */
  webGpuFailure?: string;
  /** That was a start on WebGPU that stopped or never ended (the engine started again), not a browser without it. */
  webGpuStopped?: boolean;
  /** The engine page plays the relay's stream of a match for a spectator's ticket. */
  canSpectate?: boolean;
  /** Plays a recorded battle and measures how this browser draws it (events benchmarkprogress, benchmarkresult). */
  runBenchmark?(url: string, options?: { renderer?: string; detail?: string | number; width?: number; height?: number; report?: boolean }): Promise<BenchmarkResult>;
  /** Ends the benchmark that runs, with no result: runBenchmark rejects with "stopped" and the engine starts again as it was. */
  stopBenchmark?(): void;
  /** A report of a problem with the log of the engine; null when it did not go. */
  reportProblem?(reason: string, text: string): Promise<{ reason: string; id: string | null; status: number } | null>;
  /** Whether the engine draws and would connect: its protocol, renderer, frames drawn and what is wrong. */
  selfCheck?(): Promise<{ ok: boolean; problems?: string[]; protocol?: number; renderer?: string; gpu?: string }>;
  /** A message of the lobby to the game, as over the socket of LobbyFrontend on the desktop. */
  frontendSend?(kind: number, payload: Uint8Array): void;
  /** No frames and no sound while the player is in the lobby; a match resumes it. */
  pause?(): boolean;
  resume?(): void;
}

/** window.commandersNative of the shell of the native client: the calls of the engine page, and its own. */
export interface NativeBridge extends Commanders {
  kind: 'native';
  bridgeVersion: number;
  platform: string;
  /**
   * Finds the game, brings the patch and the engine of this build of the site, and starts the engine. From bridge 2, a page
   * loaded again keeps the game that useGame chose, which the reply names.
   */
  useEngine(engineUrl: string, patchIndexUrl: string): Promise<NativeReply | undefined>;
  /**
   * Bridge 2: the engine with another game. The shell downloads and checks the archives of a mod into a folder of its own
   * and keeps them, with loadprogress meanwhile, and starts the engine with that folder as -mod; the patch as with
   * useEngine; none for Zero Hour 1.04. The game it runs already changes nothing; a later call cancels an unfinished one.
   */
  useGame?(game: NativeGame): Promise<NativeReply | undefined>;
  /** The folder of Zero Hour that the shell found or was given, and what is wrong with it. */
  gameFolder(): Promise<NativeFolder>;
  /** The folder dialog of the system; the engine starts again on the folder chosen. */
  chooseGameFolder(): Promise<NativeFolder>;
  /** The engine starts again, as after a crash. */
  restart(): Promise<unknown>;
  focus(): void;
  /** Set by the shell with its events: what it says of the folder and of the engine. */
  gameFolderPath?: string;
  userDataFolder?: string;
  userDataInGame?: boolean;
  folderError?: string;
  engineError?: string;
  /** Bridge 2: the game that the engine runs, also after the page loaded again, before any call. */
  game?: { id: string; version?: string };
  /** Bridge 2: the mods the shell keeps, and the removal of one (rejected while the engine runs it). */
  keptGames?(): Promise<{ id: string; version: string; bytes: number; folder: string }[]>;
  removeGame?(id: string): Promise<unknown>;
  /** The app ends as when its window closes: the engine gets Quit and ends by itself. */
  quit?(): Promise<unknown>;
  /** The shell's window in the full screen or out of it, with the state it reached; fullscreen and its event say it. */
  setFullscreen?(on: boolean): Promise<boolean>;
  fullscreen?: boolean;
  /** Why the game of the last useGame could not be had, until the next useGame; null otherwise (a later shell of bridge 2). */
  gameError?: { id: string; name?: string; message: string } | null;
}

export interface NativeFolder { folder: string; generals: string; language: string; source: string; found: boolean; error: string }

/** A game for the shell: its index, an absolute address, in the form of the patch's or of a mod's (make-mod-index.py). */
export interface NativeGame { id: string; name: string; kind: 'patch' | 'mod' | 'none'; index: string; dataChecksum: string }

export interface NativeReply { build?: unknown; kept?: boolean; game?: { id: string; version?: string } }

/** The bridge of the shell that runs each game of the lobby (useGame): an older one runs the Community Patch alone. */
export const NATIVE_GAMES_BRIDGE = 2;

/** The shell of the native client, when this page runs in it. */
export const nativeShell: NativeBridge | null =
  (window as Window & { commandersNative?: NativeBridge }).commandersNative?.kind === 'native'
    ? (window as Window & { commandersNative?: NativeBridge }).commandersNative! : null;

/** The shell of the native client gets each game itself, mods included (games.ts runsHere). */
export const shellGames = !!nativeShell && nativeShell.bridgeVersion >= NATIVE_GAMES_BRIDGE && typeof nativeShell.useGame === 'function';

/** The copy of the game that the engine page keeps in this browser. */
export interface StoredData { language: string; storedAt: string | number; bytes: number; persisted: boolean; files: StoredFile[] }

/** How far keeping the game in this browser has come. */
export interface StoreProgress { file: string; bytes: number; totalBytes: number }

export type EngineState = 'none' | 'idle' | 'loading' | 'ready' | 'match' | 'quit' | 'crashed';

export interface EngineView {
  state: EngineState;
  dataChecksum: string;
  /** The last error of the engine: a match that did not start, a crash. */
  error: string;
  /** The match shows on the canvas, after its load. */
  shown: boolean;
  /** Why the folder that the player picked holds no game. */
  folderError: string;
  /** The check of the archives of the folder while it runs. */
  checking: CheckProgress | null;
  /** What is wrong with the archives of the folder, one line for each. */
  problems: string[];
  /** Archives in the folders of the games that are not of the game and stay out. */
  leftOut: string[];
  /** Archives of a language without a reference, not checked. */
  unchecked: string[];
  /** What this browser keeps of the game, once looked at; null when nothing or not known. */
  stored: StoredData | null;
  /** The engine runs on the copy in this browser, not on a folder picked in this visit. */
  fromStore: boolean;
  /** The engine page loads again on purpose, as for another renderer: the pages of the lobby stay meanwhile. */
  restarting: boolean;
  /** The engine starts from the copy in this browser, after the gate looked at it. */
  startingFromStore: boolean;
  /** Keeping the game in this browser while it runs. */
  storing: StoreProgress | null;
  /** Why the copy in this browser could not be used or made. */
  storeError: string;
  /** The run of the benchmark of the settings, kept here so that its result outlives the pages over the engine. */
  benchmark: BenchmarkRun | null;
  /** What the engine downloads while it loads (the Community Patch and its own code), as its page tells; null otherwise. */
  download: LoadProgress | null;
  /** In the native client: the folder of Zero Hour that the engine runs on, empty while none was found. */
  nativeFolder: string;
  /** In the native client: where the settings of the game (Options.ini), its maps and replays are kept, and whether that is
   *  the game folder; empty before the engine started. */
  nativeUserData: string;
  nativeUserDataInGame: boolean;
  /** In the native client: why the game could not start, in the shell's words, until it starts again. */
  nativeError: string;
}

export type { LoadProgress } from './download';

/**
 * A run of the benchmark: running until the engine is up again after it, then its result or why it failed. Stopped: the
 * player stopped it before its end, and it has no result.
 */
export interface BenchmarkRun { running: boolean; stopped: boolean; progress: BenchmarkProgress | null; result: BenchmarkResult | null; error: string }

declare const __ENGINE_PATH__: string;

/** The engine page of this build: each version at a path of its own, so that no cache mixes the files of two. */
export const ENGINE_PATH = __ENGINE_PATH__;

/**
 * TheSuperHackers @feature tedovichka 10/11/2026 The engine page the frame runs: this build's, or that of a match the player
 * joins that runs on another build, as one that began before a deploy (GameTicket.enginePath): the site keeps the engine
 * page of every build, and the game server of a match takes only the engine of its own.
 */
let enginePath = ENGINE_PATH;

/** The versions of a match that the engine joins it with (GameTicket): its engine page and the archives of its game. */
export interface EnginePin { enginePath: string; index: string; dataChecksum: string }

/** What a ticket pins, or none from a lobby or of a match before the pins: then the page's own. */
export function ticketPin(ticket: GameTicket | null | undefined): EnginePin | undefined {
  if (!ticket || !(ticket.enginePath || ticket.gameIndex || ticket.dataChecksum))
    return undefined;
  return { enginePath: ticket.enginePath ?? '', index: ticket.gameIndex ?? '', dataChecksum: ticket.dataChecksum ?? '' };
}

/**
 * Whether a match runs on this page's own engine page (GameTicket.enginePath): one that a lobby of this page's build began,
 * as in the seconds of a deploy between the new site and the lobby's restart. Its game server takes this page's engine
 * also after the site was updated (siteVersion), so the page plays it, and loads again after it.
 */
export function onOwnEngine(ticket: GameTicket | null | undefined): boolean {
  return !!ticket?.enginePath && ticket.enginePath === ENGINE_PATH;
}

/** The folder of an engine page, beside which the kit puts the native engine of its build. */
function engineFolder(path: string): string {
  return new URL('.', new URL(path, location.href)).href;
}

/**
 * The game that the engine page runs: its id, the index of its archives (?mod=, none for Zero Hour 1.04) and the data
 * checksum its engine reports. The page keeps the last one for its next visit, so that the engine starts with it.
 */
export interface EngineGame {
  id: string;
  index: string;
  dataChecksum: string;
  /** A mod kept by the page (modStore.ts): its archives go to the engine as files, not by ?mod=. */
  mod?: boolean;
  /** The version of the kept mod. */
  version?: string;
  /** Its name, for the start screen. */
  name?: string;
}

const GAME_KEY = 'commanders.engineGame';

/** The Community Patch of the site, the game of a page that has not run another. */
const DEFAULT_GAME: EngineGame = { id: GameIds.Default, index: PATCH_INDEX, dataChecksum: expectedDataChecksum, name: 'Community Patch' };

function storedGame(): EngineGame {
  // The native client starts with the Community Patch of the site, or the game its shell names (adoptNative).
  if (nativeShell)
    return DEFAULT_GAME;
  try {
    const kept = JSON.parse(window.localStorage.getItem(GAME_KEY) ?? 'null') as EngineGame | null;
    // A kept mod starts again only once its files are read, when a room or a match wants it: a visit starts without.
    if (kept && typeof kept.id === 'string' && typeof kept.index === 'string' && typeof kept.dataChecksum === 'string' && !kept.mod)
      return kept;
  } catch {
    // The default game.
  }
  return DEFAULT_GAME;
}

let engineGame: EngineGame = storedGame();

/**
 * The size in pixels of the picture of a match, for the preset of a control bar: the window's in a browser, whose frame
 * the match fills, and the screen's in the native client, whose engine has a window of its own.
 */
function matchSize() {
  const ratio = window.devicePixelRatio || 1;
  return nativeShell ? { width: screen.width * ratio, height: screen.height * ratio } : { width: window.innerWidth * ratio, height: window.innerHeight * ratio };
}

/** The index of a game's archives with the control bar of the settings: the patch's with Control Bar Pro (controlBar.ts). */
export function engineIndex(index: string): string {
  return indexWithControlBar(index, clientSettings.get(), matchSize(), location.href);
}

/** The control bar that an engine of this game would run with: that of the settings for the Community Patch, none else. */
export function engineControlBar(game: EngineGame = engineGame): string {
  return isPatchIndex(game.index, location.href) && !game.mod ? controlBarChoice(clientSettings.get()) : '';
}

/**
 * The hotkey scheme that an engine of this game runs with (clientSettings.ts HOTKEY_SCHEMES): the player's for the
 * Community Patch, the Tedovichka Patch over it and Zero Hour 1.04, whose texts its letters are made for, and the game's
 * own keys (0) for a mod, whose texts are its own.
 */
export function engineHotkeyScheme(scheme: number, game: EngineGame = engineGame): number {
  return !game.mod && (game.id === GameIds.Default || game.id === GameIds.TedovichkaPatch || game.id === GameIds.ZeroHour) ? scheme : 0;
}

/** The address of the engine page: embedded, with this lobby for the tunnel and the archives of its game, if any. */
export function engineUrl(): string {
  const url = new URL(enginePath, location.href);
  url.searchParams.set('embed', '1');
  url.searchParams.set('lobby', location.origin);
  // The dev server with /app/?dev: the game folder and the patch of this machine, from web/serve.py of the port.
  if (import.meta.env.DEV && new URLSearchParams(location.search).has('dev')) {
    url.searchParams.set('dev', '1');
    if (engineGame.id === GameIds.Default)
      url.searchParams.set('mod', 'devpatch/index.json');
  } else if (engineGame.index && !engineGame.mod) {
    url.searchParams.set('mod', new URL(engineIndex(engineGame.index), location.href).href);
    // The name of the game it loads, for the texts of the engine page, where the page reads it.
    if (engineGame.name)
      url.searchParams.set('modName', engineGame.name);
  }
  url.searchParams.set('gpu', engineRenderer());
  // For tests: the seconds the engine page lets a start say nothing before it gives up on it, as /app/?startwatch=5,
  // and the render thread on or off, as /app/?renderthread=0.
  const asked = new URLSearchParams(location.search);
  const startWatch = asked.get('startwatch');
  if (startWatch && /^\d+$/.test(startWatch))
    url.searchParams.set('startwatch', startWatch);
  const renderThread = asked.get('renderthread');
  if (renderThread === '0' || renderThread === '1')
    url.searchParams.set('renderthread', renderThread);
  return url.pathname + url.search;
}

/** The renderer that the address of the page names, as /app/?gpu=webgpu, for tests; null without one. */
function addressRenderer(): Renderer | null {
  const asked = new URLSearchParams(location.search).get('gpu');
  return asked === 'webgpu' || asked === 'webgl' ? asked : null;
}

/** The renderer of the settings (WebGPU by default, clientSettings.ts), or of the address of the page. */
export function engineRenderer(): Renderer {
  return addressRenderer() ?? clientSettings.get().renderer;
}

/** What the benchmark measured, as the engine page gives it; text is the result on one line. */
export interface BenchmarkResult {
  benchmark: string;
  fps: number;
  low1: number;
  low01: number;
  renderer: string;
  gpu: string;
  detail: string;
  width: number;
  height: number;
  text: string;
  /** The game and the map of the recording, which the lobby adds. */
  game?: string;
  map?: string;
}

/** The progress of a run of the benchmark. */
export interface BenchmarkProgress { seconds: number; of: number; fps: number }

const KEPT_KEY = 'commanders.keptGame';

/**
 * Whether this browser kept the game when last looked at: the gate of a page loaded again shows the start of the kept
 * game at once, not the folder for the moment it takes to look.
 */
export function keptGameHint(): boolean {
  try {
    return window.localStorage.getItem(KEPT_KEY) === '1';
  } catch {
    return false;
  }
}

function setKeptGameHint(kept: boolean) {
  try {
    if (kept)
      window.localStorage.setItem(KEPT_KEY, '1');
    else
      window.localStorage.removeItem(KEPT_KEY);
  } catch {
    // The gate looks at the copy all the same.
  }
}

/** The texts of the detail levels of a benchmark by their codes. */
export const BENCHMARK_DETAIL: Record<string, string> = { low: 'Settings.Low', medium: 'Settings.Medium', high: 'Settings.High', veryhigh: 'Settings.BenchmarkVeryHigh' };

export class Engine {
  /** The game that the engine page was loaded with. */
  get game(): EngineGame {
    return engineGame;
  }

  /** The engine page the engine runs: this build's, or a match's of another build (ticketPin). */
  get enginePath(): string {
    return enginePath;
  }

  /** The data checksum of the servers of the game the engine runs; empty when not known, which any engine passes. */
  get expectedChecksum(): string {
    return engineGame.dataChecksum;
  }

  /** The engine is up with the data of its game, which its servers take. */
  get readyWithGame(): boolean {
    const { state, dataChecksum } = this.view;
    return (state === 'ready' || state === 'match') && (engineGame.dataChecksum === '' || dataChecksum === '' || dataChecksum === engineGame.dataChecksum);
  }

  /**
   * The engine page loads again with the archives of another game, on the folder or the copy in this browser it ran on,
   * as for another renderer: the pages of the lobby stay. Not in a match. Nothing happens for the game it runs.
   */
  async useGame(game: GameInfo, mod?: { version: string; files: File[] }, pin?: EnginePin) {
    // A match of another build than the page's runs on its own engine page and archives (ticketPin), and a game with an
    // engine of its own on that.
    const path = pin?.enginePath || game.enginePath || ENGINE_PATH;
    const next: EngineGame = { id: game.id, index: pin?.index || game.index, dataChecksum: pin?.dataChecksum || game.dataChecksum, name: game.name,
      ...(mod ? { mod: true, version: mod.version } : {}) };
    if (path === enginePath && next.id === engineGame.id && next.index === engineGame.index && next.dataChecksum === engineGame.dataChecksum
      && next.version === engineGame.version)
      return;
    if (this.view.state === 'match' || this.view.benchmark?.running)
      throw new Error(t('Error.GameChangeInMatch'));
    if (nativeShell) {
      await this.useNativeGame(game, next, path);
      return;
    }
    const sameEngine = path === enginePath && next.id === engineGame.id && next.index === engineGame.index && next.version === engineGame.version;
    engineGame = next;
    enginePath = path;
    this.modFiles = mod?.files ?? null;
    try {
      // The next visit starts on the page's own engine, which a game with another one does not run on.
      if (!game.enginePath)
        window.localStorage.setItem(GAME_KEY, JSON.stringify(next));
    } catch {
      // The next visit starts with the default game, and changes again.
    }
    // A newer checksum of the same archives needs no new engine.
    if (sameEngine) {
      this.set({});
      return;
    }
    // Without a folder or a copy given yet, the gate gives one to the page of the new game.
    if (!this.files && !this.view.fromStore)
      this.reload();
    else
      await this.restart();
  }

  private view: EngineView = { state: 'none', dataChecksum: '', error: '', shown: false, folderError: '', checking: null, problems: [], leftOut: [], unchecked: [],
    stored: null, fromStore: false, restarting: false, startingFromStore: false, storing: null, storeError: '', benchmark: null, download: null, nativeFolder: '', nativeUserData: '', nativeUserDataInGame: false,
    nativeError: '' };
  private readonly listeners = new Set<() => void>();
  private frame: HTMLIFrameElement | null = null;
  private api: Commanders | null = null;
  private poll = 0;
  /** Called when a match of the engine ends, by the end of the game or by leaving it. */
  onMatchEnded: ((detail: unknown) => void) | null = null;
  /** Called when the engine starts a match, with what the page says of it (its matchId among it). */
  onMatchStarted: ((detail: unknown) => void) | null = null;
  /** Called when the engine did not take a match it was to start. */
  onMatchFailed: (() => void) | null = null;
  /** The messages of the game to the lobby (frontend.ts). */
  onFrontend: ((kind: number, payload: Uint8Array) => void) | null = null;
  /** The Chat key of the fingers over the match was touched: true when the lobby opened its chat line itself. */
  onTouchChat: (() => boolean) | null = null;

  get = () => this.view;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  private set(change: Partial<EngineView>) {
    this.view = { ...this.view, ...change };
    for (const listener of this.listeners)
      listener();
  }

  private reportAuth: string | null = null;

  /** The session of the signed-in player, which the problem reports of the engine page carry; null at sign-out. */
  setReportAuth(token: string | null) {
    this.reportAuth = token;
    this.api?.setReportAuth?.(token);
  }

  /** The words of the help of the keys of the fingers go to the engine page in the language shown, again when it changes. */
  private sendTouchHelp() {
    this.api?.setTouchHelp?.(touchHelpTexts());
  }

  constructor() {
    languageStore.subscribe(() => this.sendTouchHelp());
  }

  /** The frame of the engine page, once React has drawn it. */
  attach(frame: HTMLIFrameElement | null) {
    if (nativeShell || frame === this.frame)
      return;
    this.frame = frame;
    this.api = null;
    window.clearInterval(this.poll);
    if (!frame)
      return;
    // The page sets up window.commanders when its module runs; the frame says nothing of it.
    this.poll = window.setInterval(() => this.find(), 250);
  }

  private find() {
    let api: Commanders | undefined;
    try {
      api = (this.frame?.contentWindow as (Window & { commanders?: Commanders }) | null)?.commanders;
    } catch {
      return; // Not of this site: the frame is still loading another page.
    }
    if (!api || api === this.api)
      return;
    window.clearInterval(this.poll);
    this.connect(api);
  }

  /**
   * The shell of the native client: its bridge is there from the start, and the shell is asked for the engine of this
   * build of the site, with the patch of the site, on the folder of the game that it finds by itself.
   */
  attachNative(api: NativeBridge) {
    this.connect(api);
    const folder = () => this.set({ nativeFolder: api.gameFolderPath ?? '', folderError: api.folderError ?? '',
      nativeUserData: api.userDataFolder ?? '', nativeUserDataInGame: api.userDataInGame === true,
      error: api.state === 'crashed' ? (api.engineError || this.view.error) : this.view.error });
    for (const name of ['state', 'ready', 'crashed', 'loadprogress'])
      api.addEventListener(name, folder);
    // A start that stopped says why, whatever the state of an engine that never ran: the event and the rejected call, both
    // of that start (the view's engineError stays until the next one has begun).
    api.addEventListener('crashed', (event) => this.nativeStopped(((event as CustomEvent).detail as { message?: string } | undefined)?.message
      || api.engineError || ''));
    api.addEventListener('ready', () => this.set({ nativeError: '' }));
    // The shell keeps the game it ran over a page that loads again.
    this.adoptNative({ game: api.game });
    // The folder of the engine page of this build, /engine/<commit>/, beside which the kit puts the native engine; the patch
    // with the control bar of the settings. The bar is that of the game the shell kept, none for a mod.
    this.controlBar = engineControlBar();
    void api.useEngine(engineFolder(enginePath), new URL(engineIndex(PATCH_INDEX), location.href).href)
      .then((reply) => this.adoptNative(reply)).catch((error: unknown) => this.nativeStopped(error)).finally(folder);
  }

  /**
   * Why the shell could not start the game: not a call that another replaced, nor the folder that it lacks (folderError
   * says that).
   */
  private nativeStopped(reason: unknown) {
    const message = reason instanceof Error ? reason.message : String(reason ?? '');
    if (!message || message === 'replaced by another game' || message === 'no game folder')
      return;
    this.set({ nativeError: message, download: null });
  }

  /** The shell starts the game again (RETRY), the reason of the stop before forgotten. */
  private restartNative() {
    this.set({ nativeError: '', download: null });
    return nativeShell!.restart().catch((error: unknown) => this.nativeStopped(error));
  }

  /** While the shell of the native client gets another game: its engine may still run the one before. */
  private nativeSwitch = false;

  /**
   * The game of the native client through its shell (bridge 2): the shell downloads a mod itself, and restarts the engine.
   * An engine page of another build (a match's, ticketPin) is the shell's useEngine first: it downloads the native engine
   * of that build from beside the page, and keeps the one of this build too.
   */
  private async useNativeGame(game: GameInfo, next: EngineGame, path: string) {
    const before = engineGame;
    const gameChanges = next.id !== before.id || next.index !== before.index || next.dataChecksum !== before.dataChecksum || next.version !== before.version;
    if (!shellGames && gameChanges)
      throw new Error(f('Error.NativeOldShell', game.name));
    const pathBefore = enginePath;
    const barBefore = this.controlBar;
    engineGame = next;
    enginePath = path;
    this.controlBar = engineControlBar(next);
    this.nativeSwitch = true;
    this.set({ restarting: true, error: '' });
    try {
      const index = next.index ? new URL(engineIndex(next.index), location.href).href : '';
      // The engine of the build, with the patch: the match's for the Community Patch, else the site's, under a mod.
      if (path !== pathBefore)
        await nativeShell!.useEngine(engineFolder(path), next.id === GameIds.Default && index ? index : new URL(engineIndex(PATCH_INDEX), location.href).href);
      if (shellGames && gameChanges)
        await nativeShell!.useGame!({
          id: game.id, name: game.name, kind: game.status === 'download' ? 'mod' : next.index ? 'patch' : 'none',
          index, dataChecksum: next.dataChecksum,
        });
    } catch (error) {
      engineGame = before;
      enginePath = pathBefore;
      this.controlBar = barBefore;
      throw error instanceof Error ? error : new Error(String(error));
    } finally {
      this.nativeSwitch = false;
      // Over once the engine is up with the data of the game, or stopped; else at its next ready.
      if (this.view.state !== 'loading' && (this.view.state !== 'ready' || this.readyWithGame))
        this.set({ restarting: false });
    }
  }

  /** A page loaded again in the shell takes the game that the shell kept running; the catalog tells its data later. */
  private adoptNative(reply: NativeReply | undefined) {
    const id = reply?.game?.id;
    if (!id || id === engineGame.id)
      return;
    engineGame = { id, index: '', dataChecksum: '', name: '', ...(reply.game?.version ? { version: reply.game.version } : {}) };
    // Another game than the patch runs with no bar of the lobby's: nothing to start again for it.
    this.controlBar = engineControlBar();
    this.set({});
  }

  /** The game folder of the native client: the system's dialog, and the engine on the folder chosen. */
  async chooseNativeFolder() {
    if (!nativeShell)
      return;
    this.set({ folderError: '', nativeError: '', download: null });
    const chosen = await nativeShell.chooseGameFolder().catch((error) => ({ error: String(error) }) as Partial<NativeFolder>);
    this.set({ nativeFolder: chosen.folder ?? this.view.nativeFolder, folderError: chosen.error ?? '' });
  }

  /** The engine page of another game than the lobby's started again once this visit (checkGame). */
  private healedWrongGame = false;

  /**
   * The engine page, ready, against the game of the lobby. A page of another game (its address without the archives of
   * the patch that the lobby wants, or with them for a game that has none) starts again with the lobby's, once a visit:
   * an iPad's engine ran Zero Hour 1.04 while the gate wanted the Community Patch and said that the data of
   * the game differed. Either that or data that differ for the same game go out as a report, with what each side had.
   */
  private checkGame(api: Commanders) {
    if (nativeShell || !this.frame)
      return;
    let hasMod: boolean;
    try {
      hasMod = new URL(this.frame.src, location.href).searchParams.has('mod');
    } catch {
      return;
    }
    const wantsMod = !!engineGame.index && !engineGame.mod;
    const data = api.dataChecksum ?? '';
    const wrongData = data !== '' && engineGame.dataChecksum !== '' && data !== engineGame.dataChecksum;
    if (hasMod === wantsMod && !wrongData)
      return;
    let kept = '';
    try {
      kept = window.localStorage.getItem(GAME_KEY) ?? '';
    } catch {
      // None to tell.
    }
    void api.reportProblem?.(hasMod === wantsMod ? 'wrong-data' : 'wrong-game',
      `The engine page ${this.frame.src} is ready with data ${data}; the lobby wants ${engineGame.id} (data ${engineGame.dataChecksum}, `
      + `archives ${engineGame.index || 'none'}${engineGame.mod ? ', a mod' : ''}); kept ${kept || 'nothing'}`);
    if (hasMod !== wantsMod && !this.healedWrongGame && this.view.state !== 'match') {
      this.healedWrongGame = true;
      void this.restart();
    }
  }

  /**
   * The engine page is up: one that was asked for WebGPU and draws with WebGL 2 found that WebGPU does not start in
   * this browser, and went to WebGL 2 by itself. The lobby keeps that (clientSettings.engineDraws): the next start asks
   * for WebGL 2 at once, and the settings show it. The page already draws with what the settings then say, so it does
   * not load again for it (App.tsx); a renderer that the address names is asked for whatever happened. Not in the
   * native client, whose engine draws with a device of its own.
   */
  private keepRenderer(api: Commanders) {
    if (nativeShell || this.renderer !== 'webgpu' || api.renderer !== 'webgl')
      return;
    if (!addressRenderer())
      this.renderer = 'webgl';
    clientSettings.engineDraws('webgpu', api.renderer, api.webGpuStopped === true);
  }

  private connect(api: Commanders) {
    this.api = api;
    api.setReportAuth?.(this.reportAuth);
    this.sendTouchHelp();
    // The download of a launch counts only while the engine loads.
    // A restart on purpose is over once the engine is up again, or gone.
    const update = () => this.set({ state: (api.state as EngineState) ?? 'idle', dataChecksum: api.dataChecksum ?? '',
      download: api.state === 'loading' || this.nativeSwitch ? this.view.download : null,
      // The shell of the native client may run the engine of the game before while it gets the next.
      restarting: this.view.restarting && (this.nativeSwitch || (api.state !== 'ready' && api.state !== 'crashed' && api.state !== 'quit')) });
    for (const name of ['ready', 'quit', 'state'])
      api.addEventListener(name, update);
    api.addEventListener('ready', () => this.keepRenderer(api));
    api.addEventListener('ready', () => this.checkGame(api));
    api.addEventListener('loadprogress', (event) => {
      this.set({ download: nextDownload(this.view.download, (event as CustomEvent).detail as Partial<LoadProgress> | undefined, performance.now()) });
    });
    api.addEventListener('matchstarted', (event) => {
      update();
      // The engine page may say that the match shows before or right with its start: what the match itself says counts.
      this.set({ error: '', shown: ((event as CustomEvent).detail as { shown?: boolean } | undefined)?.shown === true });
      this.onMatchStarted?.((event as CustomEvent).detail);
      this.focus();
    });
    api.addEventListener('matchshown', () => this.set({ shown: true }));
    // The Chat key of the fingers: the lobby opens its line over the game within the touch, so that the keyboard of the
    // screen comes up with it; the page then gives the game no Enter.
    api.addEventListener('touchchat', (event) => {
      if (this.onTouchChat?.())
        event.preventDefault();
    });
    api.addEventListener('frontend', (event) => {
      const detail = (event as CustomEvent).detail as { kind: number; payload: ArrayLike<number> } | undefined;
      // The bytes come from the frame, whose Uint8Array is not this window's: copied over.
      if (detail)
        this.onFrontend?.(detail.kind, new Uint8Array(detail.payload ?? []));
    });
    api.addEventListener('matchfailed', (event) => {
      update();
      this.set({ error: describe((event as CustomEvent).detail) || t('Error.MatchNotStarted'), shown: false });
      api.pause?.();
      this.onMatchFailed?.();
    });
    api.addEventListener('matchended', (event) => {
      update();
      this.set({ shown: false });
      api.pause?.();
      this.onMatchEnded?.((event as CustomEvent).detail);
    });
    api.addEventListener('crashed', (event) => {
      update();
      // An engine page that gave up on a start that hung (its watchdog) says so with a reason of its own.
      const detail = (event as CustomEvent).detail as { reason?: string } | undefined;
      this.set({ error: detail?.reason === 'start-stalled' ? t('Gate.StartStalled') : describe(detail) || t('Loading.CrashedSpectator'), shown: false });
    });
    update();
    // The engine stands still in the lobby, even while it loads: it stops once it is up.
    api.pause?.();
    // Loading has no event of its own: the state is looked at twice a second besides the events.
    this.poll = window.setInterval(() => {
      if (api.state !== this.view.state)
        update();
    }, 500);
  }

  /** The renderer that the engine page was loaded with. */
  renderer: Renderer = engineRenderer();
  /** The control bar that the engine runs with (engineControlBar): another in the settings starts it again (useControlBar). */
  controlBar = engineControlBar();
  /** While useControlBar looks for the index of the bar and starts the engine with it. */
  private changingBar = false;
  /** How many times the engine page loaded again: what was given to an earlier one, like custom maps, goes again. */
  generation = 0;
  /** The checked files of the folder, for an engine page loaded again, as with another renderer. */
  private files: FolderEntry[] | null = null;
  /** The archives of the kept mod that the engine runs, for each start of its page. */
  private modFiles: File[] | null = null;

  /** The archives of a kept mod to the engine page before it gets the game: its start then takes them. */
  private async giveMod() {
    if (!engineGame.mod)
      return;
    const api = await this.api_((a) => typeof a.useMod === 'function');
    if (!api || !this.modFiles)
      throw new Error(t('Error.ModFilesUnsupported'));
    await api.useMod!(this.modFiles.map((file) => ({ name: file.name, data: file })), { name: engineGame.name });
  }

  /** The folder of the game that the player picked in the lobby: its archives checked, then the engine on it. */
  async useFolder(picked: FolderEntry[]) {
    this.set({ folderError: '', error: '', problems: [], leftOut: [], unchecked: [], checking: { file: '', index: 0, count: 0, bytes: 0, totalBytes: 0 } });
    let result;
    // A check that takes long reports itself once, with where it stands; the engine page's start-slow covers the start
    // after it. On an Android tablet a folder never came to the start, and nothing told why.
    const slow = window.setTimeout(() => {
      const c = this.view.checking;
      void this.api?.reportProblem?.('folder-slow', `The check of the game folder goes on after ${FOLDER_SLOW_S} s: ${picked.length} files, `
        + (c ? `at ${c.file} (${c.index} of ${c.count}, ${c.bytes} of ${c.totalBytes} bytes)` : 'at its end'));
    }, FOLDER_SLOW_S * 1000);
    try {
      result = await checkGameFolder(picked, (progress) => this.set({ checking: progress }));
    } catch (error) {
      this.set({ checking: null, folderError: f('Error.FolderUnreadable', error instanceof Error ? error.message : String(error)) });
      return;
    } finally {
      window.clearTimeout(slow);
    }
    this.set({ checking: null, problems: result.problems, leftOut: result.leftOut, unchecked: result.unchecked });
    if (result.problems.length > 0)
      return;
    this.files = result.files;
    this.set({ fromStore: false });
    await this.giveFolder(result.files);
  }

  /** A zip archive of the game folder, made without compression, as useFolder takes the folder. */
  async useZip(zip: File) {
    let entries;
    try {
      entries = await zipEntries(zip);
    } catch (error) {
      this.set({ folderError: error instanceof ZipError ? f(`Error.Zip${error.reason}`, error.file) : error instanceof Error ? error.message : String(error) });
      return;
    }
    await this.useFolder(entries);
  }

  /** The engine page again, with the renderer of the settings, on the folder that was checked, or on the copy in
   *  this browser it ran on: no new choice of the folder. */
  async restart() {
    if (nativeShell) {
      await this.restartNative();
      return;
    }
    const fromStore = this.view.fromStore;
    this.reload();
    this.set({ restarting: true });
    if (this.files)
      await this.giveFolder(this.files);
    else if (fromStore)
      await this.startFromStore();
    // What did not start shows on the gate.
    if (this.view.folderError || this.view.storeError || this.view.problems.length > 0)
      this.set({ restarting: false });
  }

  /** The calls of the engine page once it is there, if it has the one asked for: an older page has not. */
  private async api_(has: (api: Commanders) => boolean): Promise<Commanders | null> {
    for (let waited = 0; !this.api && waited < 30000; waited += 200)
      await new Promise((resolve) => window.setTimeout(resolve, 200));
    return this.api && has(this.api) ? this.api : null;
  }

  /**
   * The game from the copy kept in this browser, when there is one that matches the data of the servers: the
   * gate then needs no folder. False when there is none, or it could not be used (storeError says why).
   */
  async startFromStore(): Promise<boolean> {
    if (nativeShell)
      return false;
    const api = await this.api_((a) => typeof a.hasStoredData === 'function');
    if (!api)
      return false;
    let stored: StoredData | null = null;
    try {
      stored = await api.hasStoredData!();
    } catch {
      return false;
    }
    this.set({ stored });
    setKeptGameHint(!!stored);
    if (!stored)
      return false;
    const problems = checkStoredFiles(stored.files ?? [], stored.language);
    if (problems.length > 0) {
      this.set({ storeError: f('Error.StoredUnusable', problems.join(' ')) });
      return false;
    }
    this.set({ startingFromStore: true, storeError: '', folderError: '' });
    try {
      await this.giveMod();
      await api.useStoredData!({ verify: false });
      this.set({ startingFromStore: false, fromStore: true });
      return true;
    } catch (error) {
      this.set({ startingFromStore: false, storeError: (error instanceof Error ? error.message : String(error)) });
      return false;
    }
  }

  /** Keeps the game that runs from a folder in this browser, so that the next visit needs no folder. */
  async keepInBrowser(): Promise<void> {
    // Firefox gives a site about 2 GB unless it may keep its data for good, which it asks the player for. Only the
    // page at the top of the tab can ask, within the click of the player, before anything is awaited: the engine
    // page in its frame cannot. The answer holds for the frame too, which is of the same site.
    const persisted = navigator.storage?.persist ? navigator.storage.persist().catch(() => false) : Promise.resolve(false);
    const api = this.api;
    if (!api?.storeData || this.view.storing)
      return;
    await persisted;
    const progress = (event: Event) => {
      const detail = (event as CustomEvent).detail as StoreProgress | undefined;
      if (detail)
        this.set({ storing: { file: detail.file, bytes: detail.bytes, totalBytes: detail.totalBytes } });
    };
    api.addEventListener('storeprogress', progress);
    this.set({ storing: { file: '', bytes: 0, totalBytes: 0 }, storeError: '' });
    try {
      // What matters only: the music stays in the folder (NOT_KEPT); an engine page from before keeps all.
      await api.storeData({ leaveOut: NOT_KEPT });
      const stored = (await api.hasStoredData?.()) ?? null;
      this.set({ stored });
      setKeptGameHint(!!stored);
    } catch (error) {
      this.set({ storeError: f('Error.StoreFailed', error instanceof Error ? error.message : String(error)) });
    } finally {
      api.removeEventListener('storeprogress', progress);
      this.set({ storing: null });
    }
  }

  /** Removes the copy of the game from this browser. */
  async forgetStored(): Promise<void> {
    await this.api?.clearStoredData?.().catch(() => {});
    setKeptGameHint(false);
    this.set({ stored: null });
  }

  /** Whether this engine page can watch a match from the relay. */
  get canSpectate() {
    return this.api?.canSpectate === true;
  }

  /** Whether this engine page has the benchmark. */
  get canBenchmark() {
    return typeof this.api?.runBenchmark === 'function';
  }

  /** Whether this engine page can stop its benchmark before the end. */
  get canStopBenchmark() {
    return typeof this.api?.stopBenchmark === 'function';
  }

  /** Whether the page runs in a native client, which it can close: the app runs in the full screen with no way out of its own. */
  get canQuit() {
    return typeof nativeShell?.quit === 'function';
  }

  /** Closes the native client, as its window would. */
  quit() {
    void nativeShell?.quit?.().catch(() => {});
  }

  /** Ends the benchmark that runs, with no result and no report: the engine starts again as it was. */
  stopBenchmark() {
    const run = this.view.benchmark;
    if (!run?.running || run.stopped)
      return;
    if (!this.api?.stopBenchmark)
      return;
    this.set({ benchmark: { ...run, stopped: true } });
    this.api.stopBenchmark();
  }

  /** A benchmark that could not start, with why. */
  benchmarkFailed(error: string) {
    this.set({ benchmark: { running: false, stopped: false, progress: null, result: null, error } });
  }

  /**
   * The benchmark of a game (benchmark.ts): its recording for this engine's protocol, played on this client without a game
   * server, at the detail of the player or the one given, and measured. The engine starts again for the run and draws it
   * over the page, then starts again as it was. The result names the game and the map of the recording, goes to the lobby
   * as a report and stays in view.benchmark: the run counts as running until the engine is up again, so that no page of
   * the lobby takes the engine for one gone.
   */
  async runBenchmark(game: GameInfo, detail: string | undefined): Promise<void> {
    const api = this.api;
    const recording = game.benchmark;
    const address = benchmarkAddress(game, api?.protocolVersion, loadedBuild ? loadedBuild.replace(/^.*index-|\.js$/g, '') : '');
    if (!api?.runBenchmark || !recording || !address) {
      this.set({ benchmark: { running: false, stopped: false, progress: null, result: null, error: t('Error.BenchmarkUnsupported') } });
      return;
    }
    if (this.view.benchmark?.running)
      return;
    const listener = (event: Event) => {
      if (this.view.benchmark)
        this.set({ benchmark: { ...this.view.benchmark, progress: (event as CustomEvent).detail as BenchmarkProgress } });
    };
    api.addEventListener('benchmarkprogress', listener);
    this.set({ benchmark: { running: true, stopped: false, progress: null, result: null, error: '' } });
    let result: BenchmarkResult | null = null;
    let error = '';
    let stopped = false;
    try {
      // The report goes from here, with the game and the map in its text.
      result = await api.runBenchmark(address, { detail, report: false });
    } catch (e) {
      const message = e instanceof Error ? e.message : String(e);
      // A run that the player stopped failed in nothing: with STOP of the page, or in the game of the native client.
      if (stoppedByPlayer(message))
        stopped = true;
      else if (!this.view.benchmark?.stopped)
        error = message;
    } finally {
      api.removeEventListener('benchmarkprogress', listener);
    }
    if (result) {
      result = { ...result, game: game.id, map: recording.map, text: benchmarkText(game.name, recording.map, result.text) };
      this.report('benchmark', result.text + '\n' + JSON.stringify(result));
    }
    for (let waited = 0; this.api?.state !== 'ready' && waited < 60000; waited += 250)
      await new Promise((resolve) => window.setTimeout(resolve, 250));
    this.set({ benchmark: { running: false, stopped: stopped || (this.view.benchmark?.stopped ?? false), progress: null, result, error } });
  }

  /** The text of the last result of the benchmark to the clipboard, within a click of the player. */
  copyBenchmark(): Promise<void> {
    const text = this.view.benchmark?.result?.text;
    if (!text)
      return Promise.resolve();
    // The webview of a native shell may give the page no clipboard: then the text selected and copied.
    return (navigator.clipboard?.writeText(text) ?? Promise.reject(new Error('no clipboard'))).catch(() => {
      const area = document.createElement('textarea');
      area.value = text;
      area.style.position = 'fixed';
      area.style.opacity = '0';
      document.body.appendChild(area);
      area.select();
      document.execCommand('copy');
      area.remove();
    });
  }

  /** A report that the page sends by itself, with the log of the engine, about what went wrong (reason) for us to see. */
  report(reason: string, text: string) {
    void this.api?.reportProblem?.(reason, text).catch(() => null);
  }

  /** A report of a problem from the player, with the log of the engine: whether it went. */
  async reportProblem(text: string): Promise<boolean> {
    const sent = await this.api?.reportProblem?.('player', text).catch(() => null);
    return !!sent && sent.status >= 200 && sent.status < 300;
  }

  /** The engine's own check that it draws, when the page has one: null when it has none or did not answer. */
  async selfCheck(): Promise<{ ok: boolean; problems: string[] } | null> {
    const api = this.api;
    if (!api?.selfCheck)
      return null;
    try {
      const check = await Promise.race([api.selfCheck(), new Promise<null>((resolve) => window.setTimeout(() => resolve(null), 5000))]);
      return check ? { ok: check.ok, problems: check.problems ?? [] } : { ok: false, problems: [english('Room.CheckNoAnswer')] };
    } catch (error) {
      return { ok: false, problems: [error instanceof Error ? error.message : String(error)] };
    }
  }

  /** Whether this engine page can keep the game in the browser at all. */
  get canStore() {
    return typeof this.api?.storeData === 'function';
  }

  private async giveFolder(files: FolderEntry[]) {
    // The engine page sets up its calls as it loads: a folder picked before it is up waits for it.
    for (let waited = 0; !this.api?.useFolder && waited < 30000; waited += 200)
      await new Promise((resolve) => window.setTimeout(resolve, 200));
    if (!this.api?.useFolder) {
      this.set({ folderError: t('Error.GamePageNotLoaded') });
      return;
    }
    try {
      await this.giveMod();
      await this.api.useFolder(files);
    } catch (error) {
      this.set({ folderError: error instanceof Error ? error.message : String(error) });
    }
  }

  get ready() {
    return this.view.state === 'ready';
  }

  async startMatch(ticket: unknown, options?: { cameraHeight?: number; smoothMotion?: boolean; maxFps?: number; width?: number; height?: number }) {
    if (!this.api)
      throw new Error(t('Error.GameNotLoaded'));
    this.set({ error: '' });
    await this.api.startMatch(ticket, '', options);
  }

  async leaveMatch(surrender: boolean) {
    await this.api?.leaveMatch({ surrender });
  }

  /** The keys go to the game again: the frame and its canvas take the focus; in the native client its window. */
  focus() {
    if (nativeShell) {
      nativeShell.focus();
      return;
    }
    this.frame?.focus();
    try {
      (this.frame?.contentWindow?.document.getElementById('canvas') as HTMLElement | null)?.focus();
    } catch {
      // A frame still loading another page: the next click gives it the focus.
    }
  }

  frontendSend(kind: number, payload: Uint8Array) {
    this.api?.frontendSend?.(kind, payload);
  }

  async addMaps(files: { path: string; data: ArrayBuffer }[]) {
    if (!this.api)
      throw new Error(t('Error.GameNotLoaded'));
    await this.api.addMaps(files);
  }

  async listMaps(): Promise<string[]> {
    return this.api ? this.api.listMaps() : [];
  }

  /** Whether a match would find the custom map of this folder; null with an engine page that cannot say. */
  async hasMap(folder: string): Promise<boolean | null> {
    return this.api?.hasMap ? this.api.hasMap(folder) : null;
  }

  async readGameFile(path: string): Promise<Blob | null> {
    return this.api?.readGameFile ? this.api.readGameFile(path) : null;
  }

  /**
   * The engine again with the control bar of the settings, once its index is on the site (a kit of before has none), as
   * for another renderer: in a browser the engine page loads again on the folder or the copy it ran on; in the native
   * client the shell gets the patch with the bar as another game (useGame; useEngine of a shell of before). Not in a match.
   * False when the site has no index for it: the settings then go back to the game's own bar.
   */
  async useControlBar(): Promise<boolean> {
    const wanted = engineControlBar();
    if (wanted === this.controlBar || this.changingBar || this.view.state === 'match')
      return true;
    // Only the Community Patch has a bar of the lobby's: another game runs on as it is.
    if (!isPatchIndex(engineGame.index, location.href) || engineGame.mod) {
      this.controlBar = wanted;
      return true;
    }
    this.changingBar = true;
    try {
      const index = engineIndex(engineGame.index);
      if (index !== engineGame.index) {
        const there = await fetch(index, { method: 'HEAD', cache: 'no-store' }).then((response) => response.ok, () => false);
        if (!there) {
          clientSettings.set({ controlBar: 'original' });
          return false;
        }
      }
      if (!nativeShell) {
        await this.restart();
        return true;
      }
      this.controlBar = wanted;
      this.nativeSwitch = true;
      this.set({ restarting: true, error: '' });
      try {
        const absolute = new URL(index, location.href).href;
        if (shellGames)
          await nativeShell.useGame!({ id: engineGame.id, name: engineGame.name || 'Community Patch', kind: 'patch', index: absolute, dataChecksum: engineGame.dataChecksum });
        else
          await nativeShell.useEngine(engineFolder(enginePath), absolute);
      } catch (error) {
        this.nativeStopped(error);
      } finally {
        this.nativeSwitch = false;
        if (this.view.state !== 'loading' && (this.view.state !== 'ready' || this.readyWithGame))
          this.set({ restarting: false });
      }
      return true;
    } finally {
      this.changingBar = false;
    }
  }

  /** The page of the engine reloads, as after a crash. */
  reload() {
    if (nativeShell) {
      void this.restartNative();
      return;
    }
    this.set({ state: 'none', error: '', shown: false });
    const frame = this.frame;
    if (!frame)
      return;
    this.renderer = engineRenderer();
    this.controlBar = engineControlBar();
    this.generation++;
    frame.src = engineUrl();
    this.frame = null;
    this.attach(frame);
  }
}

function describe(detail: unknown): string {
  if (!detail)
    return '';
  if (typeof detail === 'string')
    return detail;
  const value = detail as { message?: unknown; error?: unknown; reason?: unknown };
  return String(value.message ?? value.error ?? value.reason ?? '');
}

export const engine = new Engine();

if (nativeShell)
  engine.attachNative(nativeShell);
