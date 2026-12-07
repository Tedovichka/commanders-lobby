// The settings of a player's account: one dictionary on the lobby server (GetSettings, SaveSettings), which the page
// of the browser and the page in the native client both read and write. The sound, the controls, the interface and
// the camera are the player's wherever they play; the picture is not: an app that draws at Very High would put a
// browser at it, and a browser's Medium would hold the app back. So each platform keeps the picture section of the
// settings page for itself: the browser by the keys of the game, as accounts kept them before (an account from before
// keeps its picture as the browser's), the native client by the same keys with NATIVE_PREFIX.
// What is a browser's own, by what that browser can do (own: the renderer), is not the account's at all: it neither
// goes there nor comes from there.
//
// No imports: the tests run this file as it is (web/tests, node --test).

export type Platform = 'browser' | 'native';

/** The prefix of the native client's picture settings in the account: NativeStaticGameLOD, NativeGamma, … */
export const NATIVE_PREFIX = 'Native';

/**
 * What a player starts from on a platform that has no picture of their own yet: the camera as high
 * as it goes, the Medium detail in the browser and Very High in the native client.
 */
export const DEFAULTS: Record<Platform, Record<string, number>> = {
  browser: { CameraHeight: 300, StaticGameLOD: 1 },
  native: { CameraHeight: 300, StaticGameLOD: 3 },
};

/** The key of a setting in the account, on a platform: picture holds the keys of the picture section. */
export function accountKey(key: string, picture: ReadonlySet<string>, platform: Platform): string {
  return platform === 'native' && picture.has(key) ? NATIVE_PREFIX + key : key;
}

/** The setting of the page a key of the account is, and of which platform's picture, if of one. */
function settingOf(key: string, picture: ReadonlySet<string>): { key: string; platform: Platform | null } {
  if (key.startsWith(NATIVE_PREFIX) && picture.has(key.slice(NATIVE_PREFIX.length)))
    return { key: key.slice(NATIVE_PREFIX.length), platform: 'native' };
  return { key, platform: picture.has(key) ? 'browser' : null };
}

/** Whether the account keeps a picture of this platform. */
export function hasOwnPicture(kept: Record<string, number> | null, picture: ReadonlySet<string>, platform: Platform): boolean {
  return kept !== null && Object.keys(kept).some((key) => settingOf(key, picture).platform === platform);
}

/**
 * The settings of the account for this platform, by the keys of the page: the shared ones, and its own picture or,
 * when it has none, the defaults of the platform (the other platform's picture never). Null, an account without
 * settings, gives the defaults. A key it has nothing for is missing.
 */
export function platformSettings(kept: Record<string, number> | null, picture: ReadonlySet<string>, platform: Platform): Record<string, number> {
  const own = hasOwnPicture(kept, picture, platform);
  const values: Record<string, number> = {};
  for (const [key, value] of Object.entries(kept ?? {})) {
    const setting = settingOf(key, picture);
    if (setting.platform === null || setting.platform === platform)
      values[setting.key] = value;
  }
  for (const [key, value] of Object.entries(DEFAULTS[platform])) {
    if (kept === null || (picture.has(key) && !own))
      values[key] = value;
  }
  return values;
}

/**
 * The dictionary of the account with the values of the page on this platform: the shared settings and this platform's
 * picture from them, the other platform's picture as the account had it.
 */
export function accountWith(values: Record<string, number>, kept: Record<string, number> | null, picture: ReadonlySet<string>,
  platform: Platform): Record<string, number> {
  const out: Record<string, number> = {};
  for (const [key, value] of Object.entries(kept ?? {})) {
    const setting = settingOf(key, picture);
    if (setting.platform !== null && setting.platform !== platform)
      out[key] = value;
  }
  for (const [key, value] of Object.entries(values))
    out[accountKey(key, picture, platform)] = value;
  return out;
}

/** What the account's settings need of the lobby and of the clock; the page gives the lobby's and the window's. */
export interface AccountDeps {
  /** The login signed in now, '' without one. */
  login(): string;
  /** The account's settings, null when it has none; rejects when it cannot be asked. */
  getSettings(): Promise<Record<string, number> | null>;
  saveSettings(settings: Record<string, number>): Promise<unknown>;
  setTimeout(work: () => void, ms: number): number;
  clearTimeout(timer: number): void;
}

/** How long after the last change the page saves into the account: a slider sends many values while it moves. */
export const ACCOUNT_DELAY = 1000;

/**
 * The settings in the player's account, so that a browser that forgot its own (its site data cleared, another browser,
 * another computer) gets them back: the whole dictionary of the settings page, with the picture apart for this platform.
 * A change goes there a moment after the game takes it (save); a game that starts takes them from there (sync).
 */
export class AccountSettings {
  private readonly deps: AccountDeps;
  private readonly picture: ReadonlySet<string>;
  private readonly platform: Platform;
  /** The keys of the page that are this browser's own: the account neither gets them nor gives them. */
  private readonly own: ReadonlySet<string>;
  private login = '';
  /** What the account has: undefined while not known, null when nothing. */
  private kept: Record<string, number> | null | undefined = undefined;
  private timer = 0;

  constructor(deps: AccountDeps, picture: ReadonlySet<string>, platform: Platform, own: ReadonlySet<string> = new Set()) {
    this.deps = deps;
    this.picture = picture;
    this.platform = platform;
    this.own = own;
  }

  /** The account's settings, asked once a login; undefined when it could not be asked. */
  async settings(login: string): Promise<Record<string, number> | null | undefined> {
    if (this.login !== login) {
      this.login = login;
      this.kept = undefined;
    }
    if (this.kept === undefined)
      this.kept = await this.deps.getSettings().catch(() => undefined);
    return this.kept;
  }

  /**
   * The values of the page into the account, ACCOUNT_DELAY after the last change: the other platform's picture stays
   * as the account has it, so the account is asked first if it is not known yet (nothing goes while it cannot be).
   * Nothing without a login, or once the player signed out or another signed in. What is this browser's own stays
   * here, and one that an account kept from before goes from it.
   */
  save(values: Record<string, number>) {
    const login = this.deps.login();
    if (!login)
      return;
    values = Object.fromEntries(Object.entries(values).filter(([key]) => !this.own.has(key)));
    this.deps.clearTimeout(this.timer);
    this.timer = this.deps.setTimeout(async () => {
      if (this.deps.login() !== login)
        return;
      const kept = await this.settings(login);
      if (kept === undefined || this.deps.login() !== login)
        return;
      this.kept = accountWith(values, kept, this.picture, this.platform);
      void this.deps.saveSettings(this.kept).catch(() => {});
    }, ACCOUNT_DELAY);
  }

  /**
   * Once the game of a signed-in player is up: the values the page should have from the account, over here (what this
   * browser has, by the keys of the page), each made a value of its control by normal. An account without settings
   * gets this browser's, and a platform without a picture of its own its defaults (DEFAULTS), which then go to the
   * account. What is this browser's own stays as it is here, whatever an account from before has for it. Undefined
   * when the account could not be asked, to try again.
   */
  async sync(login: string, here: Record<string, number>, normal: (key: string, value: number) => number):
    Promise<Record<string, number> | undefined> {
    const kept = await this.settings(login);
    if (kept === undefined)
      return undefined;
    const fromAccount = platformSettings(kept, this.picture, this.platform);
    const values: Record<string, number> = {};
    for (const key of Object.keys(here))
      values[key] = this.own.has(key) ? here[key] : normal(key, fromAccount[key] ?? here[key]);
    if (!hasOwnPicture(kept, this.picture, this.platform))
      this.save(values);
    return values;
  }
}
