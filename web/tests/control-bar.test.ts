// The control bar of a match (src/controlBar.ts): the preset of Control Bar Pro for the size of the game, the index of the
// patch with it that the engine page and the native client load, and the texts of its settings in every language.
// node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { test } from 'node:test';
import { controlBarChoice, indexWithControlBar, isPatchIndex, PATCH_INDEX, presetFor } from '../src/controlBar.ts';
import { strings } from '../src/strings.ts';

const SITE = 'https://play.commanders-online.net/app/';
const pro = (controlBarSize = 0) => ({ controlBar: 'pro' as const, controlBarSize });

test('the preset of Pro for a game is the 16:9 height that fits it, to the nearest one the add-on has', () => {
  assert.equal(presetFor(1280, 720), 720);
  assert.equal(presetFor(1600, 900), 900);
  assert.equal(presetFor(1920, 1080), 1080);
  assert.equal(presetFor(2560, 1440), 1440);
  assert.equal(presetFor(3840, 2160), 2160);
  // A wide screen goes by its height, a narrow one by its width.
  assert.equal(presetFor(3440, 1440), 1440);
  assert.equal(presetFor(1600, 1200), 900);
  // A laptop in full screen at a ratio of 2, a phone of a ratio of 3 on its side or upright, the smallest game.
  assert.equal(presetFor(3024, 1964), 1440);
  assert.equal(presetFor(2556, 1179), 1080);
  assert.equal(presetFor(1179, 2556), 1080);
  assert.equal(presetFor(800, 600), 720);
});

test('with Pro the Community Patch loads from the index of its preset, chosen or for the size of the game', () => {
  const size = { width: 1920, height: 1080 };
  assert.equal(indexWithControlBar(PATCH_INDEX, { controlBar: 'original', controlBarSize: 0 }, size, SITE), PATCH_INDEX);
  assert.equal(indexWithControlBar(PATCH_INDEX, pro(), size, SITE), '/patch/controlbar-pro-1080.json');
  assert.equal(indexWithControlBar(PATCH_INDEX, pro(2160), size, SITE), '/patch/controlbar-pro-2160.json');
  // The 900 of the add-on has the archives of 720.
  assert.equal(indexWithControlBar(PATCH_INDEX, pro(), { width: 1600, height: 900 }, SITE), '/patch/controlbar-pro-720.json');
  // The patch by its full address too; any other game keeps its own index, and Zero Hour 1.04 none.
  assert.equal(indexWithControlBar('https://play.commanders-online.net/patch/index.json', pro(1440), size, SITE), '/patch/controlbar-pro-1440.json');
  assert.equal(indexWithControlBar('/mods/contra/index.json', pro(), size, SITE), '/mods/contra/index.json');
  assert.equal(indexWithControlBar('', pro(), size, SITE), '');
  assert.equal(isPatchIndex('/patch/controlbar-pro-1080.json', SITE), false);
});

test('a match on a version of the patch takes the bar of that version, beside its index', () => {
  const size = { width: 1920, height: 1080 };
  const version = '/patch/0123456789abcdef/index.json';
  assert.equal(isPatchIndex(version, SITE), true);
  assert.equal(isPatchIndex('https://play.commanders-online.net/patch/0123456789abcdef/index.json', SITE), true);
  assert.equal(indexWithControlBar(version, pro(), size, SITE), '/patch/0123456789abcdef/controlbar-pro-1080.json');
  assert.equal(indexWithControlBar(version, { controlBar: 'original', controlBarSize: 0 }, size, SITE), version);
  // Neither a bar's index nor a deeper path nor a mod's version is the patch.
  assert.equal(isPatchIndex('/patch/0123456789abcdef/controlbar-pro-1080.json', SITE), false);
  assert.equal(isPatchIndex('/patch/a/b/index.json', SITE), false);
  assert.equal(isPatchIndex('/mods/contra/r2/index.json', SITE), false);
});

test('the choice that starts the engine again changes with the bar and its preset, not with the size of the window', () => {
  assert.equal(controlBarChoice({ controlBar: 'original', controlBarSize: 1440 }), '');
  assert.equal(controlBarChoice(pro()), 'pro');
  assert.equal(controlBarChoice(pro(1440)), 'pro-1440');
});

test('the texts of the control bar are in every language of the lobby', () => {
  const keys = Object.keys(strings).filter((key) => key.startsWith('Settings.ControlBar') || key === 'Notice.ControlBarMissing');
  assert.equal(keys.length, 10);
  const folder = new URL('../src/i18n/', import.meta.url);
  const codes = readdirSync(folder).filter((name) => name.endsWith('.json'));
  assert.equal(codes.length, 10);
  for (const code of codes) {
    const table: Record<string, string> = JSON.parse(readFileSync(new URL(code, folder), 'utf8'));
    for (const key of keys)
      assert.ok(typeof table[key] === 'string' && table[key].trim().length > 0, `${code} has no ${key}`);
  }
});

test('the texts of the hotkey schemes are in every language of the lobby', () => {
  const keys = Object.keys(strings).filter((key) => key.startsWith('Settings.Hotkey') || key.startsWith('Hotkeys.'));
  assert.equal(keys.length, 19);
  const folder = new URL('../src/i18n/', import.meta.url);
  for (const code of readdirSync(folder).filter((name) => name.endsWith('.json'))) {
    const table: Record<string, string> = JSON.parse(readFileSync(new URL(code, folder), 'utf8'));
    for (const key of keys) {
      assert.ok(typeof strings[key] === 'string', `English has no ${key}`);
      assert.ok(typeof table[key] === 'string' && table[key].trim().length > 0, `${code} has no ${key}`);
    }
  }
});
