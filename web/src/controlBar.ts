// The control bar of a match: the game's own, or Control Bar Pro of TheSuperHackers (GeneralsControlBar, MIT), another
// bar for the Community Patch. The kit carries Pro at site/patch/controlbar, built over the patch by the game's
// tools/control-bar/build-control-bar.py, and for each preset of it an index of the patch with the bar's archives after
// the patch's: site/patch/controlbar-pro-<preset>.json (tools/buildhost/remote/make-kit.sh). Kits of after 10 Nov 2026 keep
// each version of the patch at site/patch/<version>/ with those indexes, and the ones at site/patch/ name its files there:
// a match keeps the index of the version it started on through a deploy (GameTicket.gameIndex), and the bar's index of
// that version is beside it. The engine page and the native
// client take that index in place of the patch's own; the bar's archives, named 340_ before the patch's 600_900_, then
// have their files read over the patch's (in the folder of -mod the archive whose name comes first has a file). Its
// presets are made for screens of 720, 900, 1080, 1440 and 2160 lines: the sizes of their fonts and, from 1440 on,
// textures twice as sharp. A kit that has no bar writes those indexes as the patch's own.
//
// No imports: the tests run this file as it is (web/tests, node --test).

export type ControlBar = 'original' | 'pro';

/** The presets of Control Bar Pro by the lines of the screen each is made for; 900 has the fonts of 720. */
export const CONTROL_BAR_PRESETS = [720, 900, 1080, 1440, 2160] as const;

/** The presets a player can choose in the settings, 0 for the one of the size of the game; 900 is the same as 720. */
export const CONTROL_BAR_SIZES = [0, 720, 1080, 1440, 2160] as const;

/** The index of the Community Patch alone, as games.json names it for the default game. */
export const PATCH_INDEX = '/patch/index.json';

/** The index of one version of the patch, site/patch/<version>/index.json, which a match keeps (GameTicket.gameIndex). */
const PATCH_VERSION_INDEX = /^\/patch\/[A-Za-z0-9_-]+\/index\.json$/;

/** The settings of the control bar, as clientSettings.ts keeps them. */
export interface ControlBarSettings {
  controlBar: ControlBar;
  /** The preset of Pro, by its lines, or 0 for the one of the size of the game. */
  controlBarSize: number;
}

/**
 * The preset of Pro for a game of this size in pixels, turned on its side as a match is played: the height of the 16:9
 * picture that fits in it, to the nearest preset by ratio. The add-on makes its fonts for 16:9 screens, so a wide screen
 * goes by its height and a narrow one by its width.
 */
export function presetFor(width: number, height: number): number {
  const lines = Math.min(Math.min(width, height), Math.max(width, height) * 9 / 16);
  let best: number = CONTROL_BAR_PRESETS[0];
  for (const preset of CONTROL_BAR_PRESETS) {
    if (Math.abs(Math.log(lines / preset)) < Math.abs(Math.log(lines / best)))
      best = preset;
  }
  return best;
}

/** What the settings choose, to know when it changes: '' for the game's own bar, 'pro' or 'pro-<preset>'. */
export function controlBarChoice(settings: ControlBarSettings): string {
  if (settings.controlBar !== 'pro')
    return '';
  return settings.controlBarSize > 0 ? `pro-${settings.controlBarSize}` : 'pro';
}

/** Whether an index is that of the Community Patch alone: a bar goes with it, and with no other game. */
export function isPatchIndex(index: string, base: string): boolean {
  if (!index)
    return false;
  try {
    const path = new URL(index, base).pathname;
    return path === PATCH_INDEX || PATCH_VERSION_INDEX.test(path);
  } catch {
    return false;
  }
}

/**
 * The index of the archives of a game with the control bar of the settings: for the Community Patch with Pro, the index
 * of Pro's preset, chosen or for the size of the game, beside the patch's index (of its version, for a match that keeps
 * one); the index as it is for the original bar and for any other game.
 */
export function indexWithControlBar(index: string, settings: ControlBarSettings, size: { width: number; height: number }, base: string): string {
  if (settings.controlBar !== 'pro' || !isPatchIndex(index, base))
    return index;
  const preset = settings.controlBarSize > 0 ? settings.controlBarSize : presetFor(size.width, size.height);
  const folder = new URL(index, base).pathname.slice(0, -'index.json'.length);
  return `${folder}controlbar-pro-${preset === 900 ? 720 : preset}.json`;
}
