// The settings of an account on the browser and in the native client (src/accountSettings.ts): the defaults of each,
// the picture each keeps apart, and the shared settings; then the account as the page uses it, with a fake lobby and
// clock: what was the suite's case settings-account (a new player's defaults, another browser of the same player) and
// the account's half of settings-ui (a change goes to the account a second after the last one). npm test.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ACCOUNT_DELAY, AccountSettings, accountWith, DEFAULTS, hasOwnPicture, NATIVE_PREFIX, platformSettings, type AccountDeps,
  type Platform } from '../src/accountSettings.ts';

// The picture section of the settings page (Settings.tsx).
const PICTURE = new Set(['StaticGameLOD', 'Gamma', 'Renderer', 'TextureReduction', 'MaxParticleCount', 'TextureFilter', 'AnisotropyLevel',
  'UseShadowVolumes', 'UseShadowDecals', 'UseCloudMap', 'UseLightMap', 'ShowSoftWaterEdge', 'ExtraAnimations', 'HeatEffects',
  'BuildingOcclusion', 'ShowTrees', 'DynamicLOD']);

// An account from before the split: one dictionary, which the browser wrote.
const BEFORE = { MusicVolume: 40, ScrollFactor: 80, CameraHeight: 250, StaticGameLOD: 2, UseShadowVolumes: 1, Gamma: 60, Renderer: 1 };

test('an account without settings starts at Medium in the browser and Very High in the native client, the camera at 300%', () => {
  assert.equal(DEFAULTS.browser.StaticGameLOD, 1);
  assert.equal(DEFAULTS.native.StaticGameLOD, 3);
  assert.deepEqual(platformSettings(null, PICTURE, 'browser'), { CameraHeight: 300, StaticGameLOD: 1 });
  assert.deepEqual(platformSettings(null, PICTURE, 'native'), { CameraHeight: 300, StaticGameLOD: 3 });
});

test('an account from before keeps its picture as the browser\'s; the native client takes its own default', () => {
  assert.ok(hasOwnPicture(BEFORE, PICTURE, 'browser'));
  assert.ok(!hasOwnPicture(BEFORE, PICTURE, 'native'));
  assert.deepEqual(platformSettings(BEFORE, PICTURE, 'browser'), BEFORE);
  const native = platformSettings(BEFORE, PICTURE, 'native');
  assert.equal(native.StaticGameLOD, 3, 'Very High, not the browser\'s High');
  assert.equal(native.UseShadowVolumes, undefined);
  assert.equal(native.Gamma, undefined);
  assert.equal(native.MusicVolume, 40, 'the sound is shared');
  assert.equal(native.CameraHeight, 250, 'the camera is shared');
});

test('a picture setting changed in the native client does not move the browser\'s, and the reverse', () => {
  const fromNative = accountWith({ ...platformSettings(BEFORE, PICTURE, 'native'), StaticGameLOD: 4, UseShadowVolumes: 0, Gamma: 30, MusicVolume: 10 },
    BEFORE, PICTURE, 'native');
  assert.equal(fromNative[NATIVE_PREFIX + 'StaticGameLOD'], 4);
  const browser = platformSettings(fromNative, PICTURE, 'browser');
  assert.equal(browser.StaticGameLOD, 2);
  assert.equal(browser.UseShadowVolumes, 1);
  assert.equal(browser.Gamma, 60);
  assert.equal(browser.Renderer, 1);
  assert.equal(browser.MusicVolume, 10, 'the sound changed for both');

  const fromBrowser = accountWith({ ...browser, StaticGameLOD: 0, Gamma: 90 }, fromNative, PICTURE, 'browser');
  const native = platformSettings(fromBrowser, PICTURE, 'native');
  assert.equal(native.StaticGameLOD, 4);
  assert.equal(native.UseShadowVolumes, 0);
  assert.equal(native.Gamma, 30);
  assert.equal(platformSettings(fromBrowser, PICTURE, 'browser').StaticGameLOD, 0);
});

test('a platform without a picture of its own takes its default, not the other platform\'s', () => {
  const nativeOnly = accountWith({ MusicVolume: 50, StaticGameLOD: 3, Gamma: 70 }, null, PICTURE, 'native');
  assert.ok(!hasOwnPicture(nativeOnly, PICTURE, 'browser'));
  const browser = platformSettings(nativeOnly, PICTURE, 'browser');
  assert.equal(browser.StaticGameLOD, 1);
  assert.equal(browser.Gamma, undefined);
  assert.equal(browser.MusicVolume, 50);
});

test('the dictionary of both platforms stays within what the lobby server keeps (100 keys of letters and digits, 40 long)', () => {
  const page: Record<string, number> = { ...BEFORE };
  for (const key of PICTURE)
    page[key] = 1;
  for (let i = 0; Object.keys(page).length < 40; i++)
    page['Shared' + i] = i;
  const both = accountWith(page, accountWith(page, null, PICTURE, 'browser'), PICTURE, 'native');
  assert.ok(Object.keys(both).length <= 100, `${Object.keys(both).length} keys`);
  for (const key of Object.keys(both))
    assert.match(key, /^[A-Za-z][A-Za-z0-9]{0,39}$/);
});

// The account as the page uses it ----------------------------------------------------------------------------------

/** A lobby with one account, and a clock that moves only when the test says. */
function world(account: Record<string, number> | null) {
  const state = { account, login: 'player', asked: 0, failing: false, saved: [] as Record<string, number>[], now: 0 };
  const timers = new Map<number, { work: () => unknown; at: number }>();
  let next = 1;
  const deps: AccountDeps = {
    login: () => state.login,
    getSettings: async () => {
      state.asked++;
      if (state.failing)
        throw new Error('the lobby is not connected');
      return state.account === null ? null : { ...state.account };
    },
    saveSettings: async (settings) => {
      state.saved.push(settings);
      state.account = { ...settings };
    },
    setTimeout: (work, ms) => {
      timers.set(next, { work, at: state.now + ms });
      return next++;
    },
    clearTimeout: (timer) => void timers.delete(timer),
  };
  const advance = async (ms: number) => {
    state.now += ms;
    for (const [id, timer] of [...timers]) {
      if (timer.at <= state.now) {
        timers.delete(id);
        await timer.work();
      }
    }
  };
  const page = (platform: Platform = 'browser', own?: ReadonlySet<string>) => new AccountSettings(deps, PICTURE, platform, own);
  return { state, advance, page };
}
const same = (_key: string, value: number) => value;
// What a browser has before the account's settings reach it: the engine's fresh Low, its own volumes, the original camera.
const FRESH = { MusicVolume: 55, ScrollFactor: 50, CameraHeight: 100, StaticGameLOD: 0, UseShadowVolumes: 0, Gamma: 50, Renderer: 0 };

test('a new player: this browser\'s settings with the camera at 300% and Medium over them, into the account a second later', async () => {
  const w = world(null);
  const values = await w.page().sync('player', FRESH, same);
  assert.deepEqual(values, { ...FRESH, CameraHeight: 300, StaticGameLOD: 1 });
  await w.advance(ACCOUNT_DELAY - 1);
  assert.equal(w.state.saved.length, 0);
  await w.advance(1);
  assert.deepEqual(w.state.saved, [values]);
});

test('another browser of the same player gets the settings of the account, and saves nothing', async () => {
  const w = world({ ...FRESH, MusicVolume: 33, CameraHeight: 150, StaticGameLOD: 0 });
  const values = await w.page().sync('player', { ...FRESH, MusicVolume: 80, CameraHeight: 300, StaticGameLOD: 2 }, same);
  assert.equal(values?.MusicVolume, 33);
  assert.equal(values?.CameraHeight, 150);
  assert.equal(values?.StaticGameLOD, 0);
  await w.advance(ACCOUNT_DELAY * 3);
  assert.equal(w.state.saved.length, 0);
});

test('what is a browser\'s own, the renderer, stays in the browser: an account from before does not give its Renderer, and no save takes one there', async () => {
  // The Renderer of an account from before WebGPU was the default: WebGL 2, the default of then, for nearly everyone.
  const w = world({ ...FRESH, MusicVolume: 33, Renderer: 0 });
  const page = w.page('browser', new Set(['Renderer']));
  const values = await page.sync('player', { ...FRESH, MusicVolume: 80, Renderer: 1 }, same);
  assert.equal(values?.MusicVolume, 33, 'the account\'s');
  assert.equal(values?.Renderer, 1, 'this browser\'s, whatever the account has');
  await w.advance(ACCOUNT_DELAY * 3);
  assert.equal(w.state.saved.length, 0);
  page.save({ ...values!, MusicVolume: 20 });
  await w.advance(ACCOUNT_DELAY);
  assert.equal(w.state.saved.length, 1);
  assert.equal(w.state.saved[0].MusicVolume, 20);
  assert.ok(!('Renderer' in w.state.saved[0]), 'the one of before is gone from the account');
  assert.equal(w.state.saved[0].Gamma, FRESH.Gamma, 'the picture of the browser otherwise as it was');
});

test('the values are those of the controls (normal), as the page makes them', async () => {
  const w = world({ MusicVolume: 333 });
  const values = await w.page().sync('player', { MusicVolume: 55 }, (key, value) => (key === 'MusicVolume' ? Math.min(100, value) : value));
  assert.equal(values?.MusicVolume, 100);
});

test('changes on the settings page go to the account once, a second after the last', async () => {
  const w = world({ ...FRESH });
  const page = w.page();
  page.save({ ...FRESH, MusicVolume: 40 });
  await w.advance(500);
  page.save({ ...FRESH, MusicVolume: 41 });
  await w.advance(ACCOUNT_DELAY - 1);
  assert.equal(w.state.saved.length, 0);
  await w.advance(1);
  assert.equal(w.state.saved.length, 1);
  assert.equal(w.state.saved[0].MusicVolume, 41);
});

test('a page that saves before it asked the account asks it first, and keeps the other platform\'s picture', async () => {
  const w = world({ ...FRESH, [NATIVE_PREFIX + 'StaticGameLOD']: 3, [NATIVE_PREFIX + 'Gamma']: 70 });
  w.page().save({ ...FRESH, StaticGameLOD: 2 });
  await w.advance(ACCOUNT_DELAY);
  assert.equal(w.state.asked, 1);
  assert.equal(w.state.saved[0].StaticGameLOD, 2);
  assert.equal(w.state.saved[0][NATIVE_PREFIX + 'StaticGameLOD'], 3);
  assert.equal(w.state.saved[0][NATIVE_PREFIX + 'Gamma'], 70);
});

test('an account that cannot be asked: the sync says to try again, and nothing is saved over it', async () => {
  const w = world({ ...FRESH, MusicVolume: 33 });
  w.state.failing = true;
  const page = w.page();
  assert.equal(await page.sync('player', FRESH, same), undefined);
  page.save({ ...FRESH, MusicVolume: 90 });
  await w.advance(ACCOUNT_DELAY);
  assert.equal(w.state.saved.length, 0);
  w.state.failing = false;
  assert.equal((await page.sync('player', FRESH, same))?.MusicVolume, 33, 'the next try gets it');
});

test('a player who signs out before the second saves nothing; without a login nothing waits', async () => {
  const w = world({ ...FRESH });
  const page = w.page();
  page.save({ ...FRESH, MusicVolume: 90 });
  w.state.login = 'another';
  await w.advance(ACCOUNT_DELAY);
  w.state.login = '';
  page.save({ ...FRESH, MusicVolume: 91 });
  await w.advance(ACCOUNT_DELAY);
  assert.equal(w.state.saved.length, 0);
});

test('the native client on an account of the browser: Very High, saved under its own keys, the browser\'s picture as it was', async () => {
  const w = world({ ...FRESH, StaticGameLOD: 1, Gamma: 60 });
  const values = await w.page('native').sync('player', FRESH, same);
  assert.equal(values?.StaticGameLOD, 3);
  await w.advance(ACCOUNT_DELAY);
  const saved = w.state.saved[0];
  assert.equal(saved[NATIVE_PREFIX + 'StaticGameLOD'], 3);
  assert.equal(saved.StaticGameLOD, 1);
  assert.equal(saved.Gamma, 60);
  assert.equal((await w.page('browser').sync('player', FRESH, same))?.StaticGameLOD, 1, 'the browser stays at its Medium');
});
