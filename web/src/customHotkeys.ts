// The player's own hotkeys, the custom scheme of the settings page (HotkeyScheme 3): the scheme they go
// over (0 the game's own keys, 1 Leikeze Grid, 2 Legionnaire) and the key the player gave each button, by the label of
// its text in the game, in lower case: a letter or a digit, '' for none. The engine takes them as the setting
// HotkeyCustom, "<scheme>;<label>=<key>;..." (GameClient/HotkeySchemes.h parseHotkeyCustom), and marks them in its
// texts at once. The browser keeps them, and the account (GetHotkeys, SaveHotkeys) for every platform.

export interface CustomHotkeys {
  base: number;
  keys: Record<string, string>;
}

const STORAGE_KEY = 'commanders.hotkeys';

const isKey = (key: unknown): key is string => typeof key === 'string' && /^[A-Z0-9]?$/.test(key);
const isLabel = (label: string) => /^[a-z0-9_:.-]+$/.test(label);

/** The text the engine and the account take. */
export function hotkeysText(hotkeys: CustomHotkeys): string {
  return [String(hotkeys.base), ...Object.keys(hotkeys.keys).sort().map((label) => `${label}=${hotkeys.keys[label]}`)].join(';');
}

/** Hotkeys from their text; what is not of them is left out. */
export function parseHotkeys(text: string): CustomHotkeys {
  const [first, ...parts] = text.split(';');
  const base = Number(first);
  const keys: Record<string, string> = {};
  for (const part of parts) {
    const equals = part.indexOf('=');
    const label = part.slice(0, equals).toLowerCase();
    const key = part.slice(equals + 1).toUpperCase();
    if (equals > 0 && isLabel(label) && isKey(key))
      keys[label] = key;
  }
  return { base: base === 1 || base === 2 ? base : 0, keys };
}

function load(): CustomHotkeys {
  try {
    return parseHotkeys(window.localStorage.getItem(STORAGE_KEY) ?? '0');
  } catch {
    return { base: 0, keys: {} };
  }
}

export interface HotkeysDeps {
  saveToAccount(text: string): Promise<unknown>;
  /** The keys to the running engine, when the player's scheme is the custom one. */
  toEngine(text: string): void;
}

export class CustomHotkeysStore {
  private view: CustomHotkeys = load();
  private readonly listeners = new Set<() => void>();
  private timer = 0;
  deps: HotkeysDeps | null = null;

  get = () => this.view;

  text = () => hotkeysText(this.view);

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  /** New keys from the player: kept here, to the engine at once, to the account a moment after the last change. */
  set(hotkeys: CustomHotkeys, toAccount = true) {
    this.view = hotkeys;
    const text = hotkeysText(hotkeys);
    try {
      window.localStorage.setItem(STORAGE_KEY, text);
    } catch {
      // Nothing kept in the browser: the account has them.
    }
    this.deps?.toEngine(text);
    if (toAccount && this.deps) {
      window.clearTimeout(this.timer);
      const deps = this.deps;
      this.timer = window.setTimeout(() => void deps.saveToAccount(text).catch(() => {}), 1000);
    }
    for (const listener of this.listeners)
      listener();
  }

  /**
   * The keys of the account, once the player signed in: they win over the browser's, as the other settings do; an account
   * without any takes the browser's.
   */
  fromAccount(text: string) {
    if (text === '') {
      if (Object.keys(this.view.keys).length > 0 || this.view.base !== 0)
        void this.deps?.saveToAccount(hotkeysText(this.view)).catch(() => {});
      return;
    }
    if (text !== hotkeysText(this.view))
      this.set(parseHotkeys(text), false);
  }
}

export const customHotkeys = new CustomHotkeysStore();
