// The settings that the lobby keeps itself rather than the game, as AppSettings of the desktop client:
// how high the camera goes, the smooth motion of units and the frame limit of a match. The lobby starts
// a match with them, and the settings page sends them to the running game too. The resolution and full
// screen of the desktop are not here: the game in the browser takes the size of the window. The renderer
// is the browser's own: the engine page draws with WebGPU or WebGL 2, which it takes when it starts (below). The control bar
// (controlBar.ts) the engine takes when it starts too, with the archives of the patch. The hotkey scheme the game takes
// as a setting, for the Community Patch and Zero Hour 1.04 only (engine.ts engineHotkeyScheme): the lobby keeps the
// player's choice, which a mod's engine does not run with.

import { CONTROL_BAR_SIZES, type ControlBar } from './controlBar';

export interface ClientSettings {
  /** How high the camera may go in a game, in percent of the original game. */
  cameraHeight: number;
  /** Units move smoothly between the frames of the server, and its snapshots play evenly, a frame or two later. */
  smoothMotion: boolean;
  /** The frame limit of the game in a match, 0 for none. */
  matchFps: number;
  /**
   * What the game draws with, which the engine page is asked for: WebGPU where this browser draws with it, WebGL 2
   * where it does not and for a player who chose it. Worked out from the two below, and not kept in the browser: an
   * entry that has it is one from before WebGPU was the default.
   */
  renderer: Renderer;
  /** The renderer the player chose on the settings page; without a choice it is the default of the browser. */
  rendererChosen?: Renderer;
  /**
   * WebGPU did not start in this browser: the browser it was, as it names itself (navigator.userAgent), so that
   * another version of it tries again; WEBGPU_NEVER when the start stopped or never ended, which only the player's
   * own choice tries again.
   */
  webGpuFailed?: string;
  /** The control bar of the Community Patch: the game's own, or Control Bar Pro of TheSuperHackers. */
  controlBar: ControlBar;
  /** The player chose the control bar on the settings page; without it, the bar is the default, Control Bar Pro. */
  controlBarChosen?: boolean;
  /** The preset of Control Bar Pro by the lines of the screen it is made for, 0 for the one of the size of the game. */
  controlBarSize: number;
  /** The keys of the buttons of the control bar (HOTKEY_SCHEMES): the game's own, Leikeze Grid, Legionnaire or the player's. */
  hotkeyScheme: number;
}

export type Renderer = 'webgl' | 'webgpu';

/**
 * The hotkey schemes of the engine (GameClient/HotkeySchemes.h, Options.ini HotkeyScheme): 0 the keys of the game's own
 * texts, 1 Leikeze Grid of Leikeze, 2 Legionnaire of Legionnaire, both as GenPatcher ships them, 3 the player's own keys
 * over one of those (customHotkeys.ts, the setting HotkeyCustom).
 */
export const HOTKEY_SCHEMES = [0, 1, 2, 3] as const;

/** The scheme of the player's own keys. */
export const CUSTOM_HOTKEYS = 3;

/** Whether the browser has WebGPU at all; whether it draws here only the engine finds out, and draws with WebGL 2 if not. */
export const hasWebGpu = typeof navigator !== 'undefined' && 'gpu' in navigator;

/**
 * Whether WebGPU is the default in this browser: wherever the browser has it, else
 * WebGL 2. The engine's device of WebGPU has run in the browsers of Chromium only; in Safari
 * and Firefox, whose WebGPU is another's work, nobody has run it yet. What a player has there is the engine page's own
 * way to WebGL 2 (a device that does not prove itself, a start that stops) and the choice of the settings page. To
 * keep WebGL 2 the default where the device was not run, this is the one place: && a browser of Chromium
 * (navigator.userAgentData's brands, as renderThreadWanted of the engine page).
 */
export const webGpuByDefault = hasWebGpu;

/** The browser as it names itself, which changes with its version: WebGPU that did not start is kept for this one. */
const browserName = (typeof navigator !== 'undefined' && navigator.userAgent) || 'a browser without a name';

/** webGpuFailed of a start on WebGPU that stopped or never ended: for every version of the browser. */
export const WEBGPU_NEVER = 'never';

/** What a store runs in. The page's own browser; a test gives another. */
export interface Browser {
  /** The browser has WebGPU at all. */
  webGpu: boolean;
  /** WebGPU is the default in it (webGpuByDefault). */
  byDefault: boolean;
  /** As it names itself, with its version. */
  name: string;
}

/**
 * The renderer by the player's choice and by what WebGPU did here: WebGPU for everyone who did not choose WebGL 2 on
 * the settings page, in a browser where it is the default and did not fail to start. The engine page finds out
 * whether it draws (it starts on WebGL 2 by itself where it does not), and the lobby keeps that (engineDraws), so
 * that the next start asks for WebGL 2 at once and the settings show what draws.
 */
function rendererOf(chosen: Renderer | undefined, failed: string | undefined, browser: Browser): Renderer {
  const wanted = chosen ?? (browser.byDefault ? 'webgpu' : 'webgl');
  return wanted === 'webgpu' && browser.webGpu && failed !== browser.name && failed !== WEBGPU_NEVER ? 'webgpu' : 'webgl';
}

const SETTINGS_KEY = 'commanders.settings';

/** The keys of the settings page for what the lobby keeps itself; the game takes them too. */
export const LOBBY_KEYS = new Set(['CameraHeight', 'MatchFps', 'SmoothMotion', 'Renderer', 'ControlBar', 'ControlBarSize', 'HotkeyScheme']);
/** Of those, what the game does not know: it never goes to the game. */
const LOBBY_ONLY = new Set(['Renderer', 'ControlBar', 'ControlBarSize']);
/**
 * Of those, what is this browser's own and never goes to the player's account (accountSettings.ts): the renderer,
 * which is by what this browser draws with. An account from before keeps a Renderer that was the default of then,
 * WebGL 2, for nearly everyone; it is not taken any more, or it would be every player's choice.
 */
export const BROWSER_KEYS: ReadonlySet<string> = new Set(['Renderer']);

/** The dictionary of the settings page as it goes to the game: without what only the lobby knows. */
export function toGame(values: Record<string, number>): Record<string, number> {
  return Object.fromEntries(Object.entries(values).filter(([key]) => !LOBBY_ONLY.has(key)));
}

// The camera as high as it goes for everyone at first: a player lowers it in the settings. Control Bar
// Pro for everyone who did not choose the game's own bar. The renderer is rendererOf's.
const defaults: Omit<ClientSettings, 'renderer'> = { cameraHeight: 300, smoothMotion: true, matchFps: 0, controlBar: 'pro', controlBarSize: 0, hotkeyScheme: 0 };

/** A preset of the control bar that the settings page has, else the one of the size of the game. */
const controlBarSize = (value: unknown) => (CONTROL_BAR_SIZES as readonly unknown[]).includes(value) ? value as number : 0;

/** A hotkey scheme of the engine, else the game's own keys. */
const hotkeyScheme = (value: unknown) => (HOTKEY_SCHEMES as readonly unknown[]).includes(value) ? value as number : 0;

function load(browser: Browser): ClientSettings {
  const first: ClientSettings = { ...defaults, renderer: rendererOf(undefined, undefined, browser) };
  try {
    const text = window.localStorage.getItem(SETTINGS_KEY);
    if (!text)
      return first;
    const kept = JSON.parse(text) as Partial<ClientSettings>;
    // An entry of another version, or one edited by hand, may lack a value or hold something else: the default then.
    const number = (value: unknown, least: number, fallback: number) =>
      typeof value === 'number' && Number.isFinite(value) && value >= least ? Math.round(value) : fallback;
    // The player's choice of the renderer: rendererChosen, which the settings page has kept since WebGPU is the default.
    // An entry from before has the renderer of then and no choice. Its 'webgl' was the default of then, kept with
    // whatever else the player set, so it is no choice, and such a player gets the default of now, once: what they
    // pick on the settings page from then on is kept as theirs. Its 'webgpu' could only be picked: a choice.
    const chosen = kept.rendererChosen === 'webgl' || kept.rendererChosen === 'webgpu' ? kept.rendererChosen
      : kept.renderer === 'webgpu' ? 'webgpu' : undefined;
    const failed = typeof kept.webGpuFailed === 'string' && kept.webGpuFailed !== '' ? kept.webGpuFailed : undefined;
    return {
      cameraHeight: number(kept.cameraHeight, 1, defaults.cameraHeight),
      smoothMotion: typeof kept.smoothMotion === 'boolean' ? kept.smoothMotion : defaults.smoothMotion,
      matchFps: number(kept.matchFps, 0, defaults.matchFps),
      renderer: rendererOf(chosen, failed, browser),
      ...(chosen ? { rendererChosen: chosen } : {}),
      ...(failed ? { webGpuFailed: failed } : {}),
      // The game's own bar only for a player who chose it: an entry saved for another setting held 'original' too, the
      // old default.
      controlBar: kept.controlBarChosen === true && kept.controlBar === 'original' ? 'original' : defaults.controlBar,
      controlBarChosen: kept.controlBarChosen === true,
      controlBarSize: controlBarSize(kept.controlBarSize),
      hotkeyScheme: hotkeyScheme(kept.hotkeyScheme),
    };
  } catch {
    // A browser without storage, or a broken entry: the settings of a first visit.
    return first;
  }
}

export class ClientSettingsStore {
  private readonly browser: Browser;
  private view: ClientSettings;
  private readonly listeners = new Set<() => void>();

  constructor(browser: Browser = { webGpu: hasWebGpu, byDefault: webGpuByDefault, name: browserName }) {
    this.browser = browser;
    this.view = load(browser);
  }

  get = () => this.view;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  set(change: Partial<ClientSettings>) {
    const next = { ...this.view, ...change };
    // Never set for itself: by the choice and by what WebGPU did here. Nor kept: load tells an entry of before by it.
    next.renderer = rendererOf(next.rendererChosen, next.webGpuFailed, this.browser);
    this.view = next;
    try {
      const kept: Partial<ClientSettings> = { ...next };
      delete kept.renderer;
      window.localStorage.setItem(SETTINGS_KEY, JSON.stringify(kept));
    } catch {
      // Nothing kept: the page uses them until it closes, and the next visit starts from the defaults.
    }
    for (const listener of this.listeners)
      listener();
  }

  /** What the lobby keeps, by the keys of the settings page (and of the game). */
  pageValues = (): Record<string, number> => ({ CameraHeight: this.view.cameraHeight, MatchFps: this.view.matchFps,
    SmoothMotion: this.view.smoothMotion ? 1 : 0, Renderer: this.view.renderer === 'webgpu' ? 1 : 0,
    ControlBar: this.view.controlBar === 'pro' ? 1 : 0, ControlBarSize: this.view.controlBarSize, HotkeyScheme: this.view.hotkeyScheme });

  /**
   * What the lobby keeps, from the values of the settings page. The renderer of the page is the player's choice once it
   * is another than the one that draws: the page shows that one, so another is a click on the control. A choice of
   * WebGPU tries it again where it did not start. A page without the control (the native client) gives no renderer.
   */
  keepPageValues(values: Record<string, number>) {
    const controlBar: ControlBar = values.ControlBar === 1 ? 'pro' : 'original';
    const picked: Renderer | undefined = values.Renderer === 1 ? 'webgpu' : values.Renderer === 0 ? 'webgl' : undefined;
    const choice: Partial<ClientSettings> = picked === undefined || picked === this.view.renderer ? {}
      : { rendererChosen: picked, webGpuFailed: picked === 'webgpu' ? undefined : this.view.webGpuFailed };
    this.set({ cameraHeight: values.CameraHeight, matchFps: values.MatchFps, smoothMotion: values.SmoothMotion !== 0, ...choice, controlBar,
      controlBarChosen: this.view.controlBarChosen === true || controlBar !== this.view.controlBar,
      controlBarSize: controlBarSize(values.ControlBarSize), hotkeyScheme: hotkeyScheme(values.HotkeyScheme) });
  }

  /**
   * What an engine page that was asked for a renderer draws with once it is up (engine.ts). A page asked for WebGPU
   * that draws with WebGL 2 found that WebGPU does not start in this browser, and went to WebGL 2 by itself: the lobby
   * keeps that, so that the next start asks for WebGL 2 and the settings show it. stopped: the start on WebGPU stopped
   * or never ended (the engine started again), which is not tried again by itself. True when it was kept.
   */
  engineDraws(asked: Renderer, draws: string | undefined, stopped = false): boolean {
    if (asked !== 'webgpu' || draws !== 'webgl')
      return false;
    this.set({ webGpuFailed: stopped ? WEBGPU_NEVER : this.browser.name });
    return true;
  }

  /** The options of startMatch of the engine page, which knows the frame limit as maxFps. */
  matchOptions = () => ({ cameraHeight: this.view.cameraHeight, smoothMotion: this.view.smoothMotion, maxFps: this.view.matchFps });
}

export const clientSettings = new ClientSettingsStore();
