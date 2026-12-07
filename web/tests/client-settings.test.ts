// What the lobby keeps itself in the browser (src/clientSettings.ts: the camera, the frame limit, the smooth motion, the
// renderer, the control bar, the hotkey scheme), with a fake localStorage: what was the lobby's half of the suite's case settings-ui (the camera height of
// one visit is the next visit's), and which values of the settings page go to the game. The renderer: WebGPU by default
// where the browser has it, the player's choice of the settings page, and WebGL 2 where WebGPU did not start.
import assert from 'node:assert/strict';
import { beforeEach, test } from 'node:test';

const storage = new Map<string, string>();
(globalThis as { window?: unknown }).window = {
  localStorage: {
    getItem: (key: string) => storage.get(key) ?? null,
    setItem: (key: string, value: string) => void storage.set(key, value),
  },
};
const { BROWSER_KEYS, ClientSettingsStore, LOBBY_KEYS, toGame, WEBGPU_NEVER } = await import('../src/clientSettings.ts');

beforeEach(() => storage.clear());

// The browser of the test itself (Node) has no WebGPU; these have it, in two versions, and one has it without it being
// the default there (as webGpuByDefault could keep a browser where the engine's device was not run).
const CHROME = { webGpu: true, byDefault: true, name: 'Chrome/141' };
const NEXT_CHROME = { webGpu: true, byDefault: true, name: 'Chrome/142' };
const NOT_DEFAULT = { webGpu: true, byDefault: false, name: 'Another/1' };
const kept = () => JSON.parse(storage.get('commanders.settings') ?? '{}') as Record<string, unknown>;
// The values of the settings page, with the renderer its control shows.
const page = (renderer: number, more: Record<string, number> = {}) => ({ CameraHeight: 300, MatchFps: 0, SmoothMotion: 1, Renderer: renderer, ControlBar: 1,
  ControlBarSize: 0, HotkeyScheme: 0, ...more });

test('a first visit: the camera at 300%, no frame limit, smooth motion, Control Bar Pro, the game\'s own hotkeys; WebGL 2 in a browser without WebGPU', () => {
  assert.deepEqual(new ClientSettingsStore().pageValues(), { CameraHeight: 300, MatchFps: 0, SmoothMotion: 1, Renderer: 0, ControlBar: 1, ControlBarSize: 0,
    HotkeyScheme: 0 });
});

test('a first visit in a browser with WebGPU: WebGPU', () => {
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgpu');
  assert.equal(new ClientSettingsStore(CHROME).pageValues().Renderer, 1);
});

test('a player from before WebGPU was the default: the WebGL 2 kept with their other settings was the default of then, and they get WebGPU', () => {
  storage.set('commanders.settings', JSON.stringify({ cameraHeight: 150, smoothMotion: true, matchFps: 0, renderer: 'webgl', controlBar: 'pro', controlBarSize: 0 }));
  const store = new ClientSettingsStore(CHROME);
  assert.equal(store.get().renderer, 'webgpu');
  assert.equal(store.get().cameraHeight, 150, 'the rest as it was');
  // Another setting saved from the page, which shows WebGPU, is no choice of it.
  store.keepPageValues(page(1, { CameraHeight: 200 }));
  assert.equal(kept().rendererChosen, undefined);
  assert.equal(kept().renderer, undefined, 'the renderer itself is not kept any more: an entry with one is of before');
  // In a browser without WebGPU it is WebGL 2.
  assert.equal(new ClientSettingsStore().get().renderer, 'webgl');
});

test('a player from before who had picked WebGPU keeps it as their choice, also where WebGPU is not the default', () => {
  storage.set('commanders.settings', JSON.stringify({ cameraHeight: 150, smoothMotion: true, matchFps: 0, renderer: 'webgpu', controlBar: 'pro', controlBarSize: 0 }));
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgpu');
  const store = new ClientSettingsStore(NOT_DEFAULT);
  assert.equal(store.get().renderer, 'webgpu');
  store.keepPageValues(page(1, { CameraHeight: 200 }));
  assert.equal(kept().rendererChosen, 'webgpu', 'kept as a choice from then on');
  assert.equal(new ClientSettingsStore(NOT_DEFAULT).get().renderer, 'webgpu');
});

test('a browser that has WebGPU without it being the default: WebGL 2, and WebGPU by the player\'s choice', () => {
  const store = new ClientSettingsStore(NOT_DEFAULT);
  assert.equal(store.get().renderer, 'webgl');
  storage.set('commanders.settings', JSON.stringify({ cameraHeight: 150, renderer: 'webgl' }));
  assert.equal(new ClientSettingsStore(NOT_DEFAULT).get().renderer, 'webgl', 'a player from before stays on it');
  store.keepPageValues(page(1));
  assert.equal(new ClientSettingsStore(NOT_DEFAULT).get().renderer, 'webgpu');
});

test('the renderer picked on the settings page is the player\'s choice, and stays', () => {
  const store = new ClientSettingsStore(CHROME);
  store.keepPageValues(page(0));
  assert.equal(store.get().renderer, 'webgl');
  assert.equal(kept().rendererChosen, 'webgl');
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgl', 'the next visit');
  // Another save of the page, which shows WebGL 2 now, keeps the choice; so does a newer browser.
  new ClientSettingsStore(CHROME).keepPageValues(page(0, { CameraHeight: 200 }));
  assert.equal(new ClientSettingsStore(NEXT_CHROME).get().renderer, 'webgl');
  // Back to WebGPU: a choice too.
  new ClientSettingsStore(CHROME).keepPageValues(page(1));
  assert.equal(kept().rendererChosen, 'webgpu');
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgpu');
});

test('a settings page without the renderer, as the native client\'s, chooses none', () => {
  const store = new ClientSettingsStore(CHROME);
  store.keepPageValues({ CameraHeight: 150, MatchFps: 0, SmoothMotion: 1, ControlBar: 1, ControlBarSize: 0, HotkeyScheme: 0 });
  assert.equal(store.get().renderer, 'webgpu');
  assert.equal(kept().rendererChosen, undefined);
});

test('WebGPU that did not start in this browser: WebGL 2 from then on, kept for this version of the browser', () => {
  const store = new ClientSettingsStore(CHROME);
  let told = 0;
  store.subscribe(() => told++);
  assert.equal(store.engineDraws('webgpu', 'webgpu'), false, 'it draws');
  assert.equal(store.engineDraws('webgl', 'webgl'), false, 'WebGL 2 was asked for');
  assert.equal(store.engineDraws('webgpu', undefined), false, 'an engine page that does not say');
  assert.equal(told, 0);
  assert.equal(store.engineDraws('webgpu', 'webgl'), true);
  assert.equal(told, 1);
  assert.equal(store.get().renderer, 'webgl');
  assert.equal(store.pageValues().Renderer, 0, 'the settings page shows what draws');
  assert.equal(kept().webGpuFailed, 'Chrome/141');
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgl', 'the next visit asks for WebGL 2 at once');
  // Other settings saved from the page, which shows WebGL 2, are no choice of it.
  new ClientSettingsStore(CHROME).keepPageValues(page(0, { CameraHeight: 200 }));
  assert.equal(kept().rendererChosen, undefined);
  assert.equal(new ClientSettingsStore(NEXT_CHROME).get().renderer, 'webgpu', 'another version of the browser tries again');
});

test('a start on WebGPU that stopped or never ended is not tried again by itself, in any version of the browser', () => {
  const store = new ClientSettingsStore(CHROME);
  assert.equal(store.engineDraws('webgpu', 'webgl', true), true);
  assert.equal(kept().webGpuFailed, WEBGPU_NEVER);
  assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgl');
  assert.equal(new ClientSettingsStore(NEXT_CHROME).get().renderer, 'webgl');
});

test('WebGPU picked on the settings page where it did not start is tried again, and kept as failed again if it fails', () => {
  for (const stopped of [false, true]) {
    storage.clear();
    const store = new ClientSettingsStore(CHROME);
    store.engineDraws('webgpu', 'webgl', stopped);
    store.keepPageValues(page(1));
    assert.equal(store.get().renderer, 'webgpu', 'asked for again');
    assert.equal(kept().webGpuFailed, undefined);
    assert.equal(kept().rendererChosen, 'webgpu');
    assert.equal(store.engineDraws('webgpu', 'webgl', stopped), true);
    assert.equal(store.get().renderer, 'webgl');
    assert.equal(new ClientSettingsStore(CHROME).get().renderer, 'webgl');
    // The choice stays the player's: a browser where it starts draws with it.
    if (!stopped)
      assert.equal(new ClientSettingsStore(NEXT_CHROME).get().renderer, 'webgpu');
  }
});

test('WebGL 2 chosen where WebGPU did not start stays chosen when the browser changes', () => {
  const store = new ClientSettingsStore(CHROME);
  store.engineDraws('webgpu', 'webgl');
  // The page shows WebGL 2 there, which a click cannot pick again: the player picks WebGPU, then WebGL 2.
  store.keepPageValues(page(1));
  store.keepPageValues(page(0));
  assert.equal(kept().rendererChosen, 'webgl');
  assert.equal(new ClientSettingsStore(NEXT_CHROME).get().renderer, 'webgl');
});

test('the renderer is this browser\'s own: not a key of the player\'s account', () => {
  assert.ok(BROWSER_KEYS.has('Renderer') && LOBBY_KEYS.has('Renderer'));
  assert.equal(BROWSER_KEYS.size, 1);
});

test('the game\'s own bar stays only for a player who chose it: an entry saved for another setting gets Control Bar Pro', () => {
  storage.set('commanders.settings', JSON.stringify({ cameraHeight: 150, smoothMotion: true, matchFps: 0, renderer: 'webgl', controlBar: 'original', controlBarSize: 0 }));
  assert.equal(new ClientSettingsStore().get().controlBar, 'pro');
  const store = new ClientSettingsStore();
  store.keepPageValues({ CameraHeight: 150, MatchFps: 0, SmoothMotion: 1, Renderer: 0, ControlBar: 0, ControlBarSize: 0 });
  assert.equal(new ClientSettingsStore().get().controlBar, 'original');
  // Another save of the page keeps the choice.
  new ClientSettingsStore().keepPageValues({ CameraHeight: 200, MatchFps: 0, SmoothMotion: 1, Renderer: 0, ControlBar: 0, ControlBarSize: 0 });
  assert.equal(new ClientSettingsStore().get().controlBar, 'original');
});

test('what a visit sets on the settings page is the next visit\'s', () => {
  const first = new ClientSettingsStore();
  first.keepPageValues({ CameraHeight: 150, MatchFps: 144, SmoothMotion: 0, Renderer: 0, ControlBar: 1, ControlBarSize: 1440, HotkeyScheme: 1 });
  assert.deepEqual(new ClientSettingsStore().pageValues(), { CameraHeight: 150, MatchFps: 144, SmoothMotion: 0, Renderer: 0, ControlBar: 1, ControlBarSize: 1440,
    HotkeyScheme: 1 });
  assert.equal(new ClientSettingsStore().get().controlBar, 'pro');
  assert.deepEqual(new ClientSettingsStore().matchOptions(), { cameraHeight: 150, smoothMotion: false, maxFps: 144 });
});

test('an entry edited by hand or of another version: the defaults where it holds nothing usable', () => {
  storage.set('commanders.settings', JSON.stringify({ cameraHeight: -5, smoothMotion: 'yes', matchFps: 60, renderer: 'webgpu', controlBar: 'gold', controlBarSize: 1000,
    hotkeyScheme: 4 }));
  assert.deepEqual(new ClientSettingsStore().pageValues(), { CameraHeight: 300, MatchFps: 60, SmoothMotion: 1, Renderer: 0, ControlBar: 1, ControlBarSize: 0,
    HotkeyScheme: 0 });
  storage.set('commanders.settings', '{broken');
  assert.equal(new ClientSettingsStore().get().cameraHeight, 300);
});

test('the game gets every value of the page but the renderer and the control bar, which the lobby takes care of', () => {
  assert.ok(LOBBY_KEYS.has('CameraHeight') && LOBBY_KEYS.has('ControlBar') && LOBBY_KEYS.has('HotkeyScheme'));
  // The hotkey scheme the lobby keeps, and the game takes it too (Settings.tsx: the game's own keys for a mod).
  assert.deepEqual(toGame({ MusicVolume: 40, CameraHeight: 150, Renderer: 1, Retaliation: 0, ControlBar: 1, ControlBarSize: 1080, HotkeyScheme: 2 }),
    { MusicVolume: 40, CameraHeight: 150, Retaliation: 0, HotkeyScheme: 2 });
});
