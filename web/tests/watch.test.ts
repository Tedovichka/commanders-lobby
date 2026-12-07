// WATCH on a match of any game (src/watchRule.ts): watched at once where this client has the game, after the download of
// the mod where it can get it, greyed with the reason where it cannot. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { watchClick, watchVerdict, type WatchClient } from '../src/watchRule.ts';

const patch = { status: 'builtin', ready: true, isDefault: true };
const zh104 = { status: 'folder', ready: true, isDefault: false };
const contra = { status: 'download', ready: false, isDefault: false };
const contraKept = { ...contra, ready: true };
const coming = { status: 'soon', ready: false, isDefault: false };

const chrome: WatchClient = { native: false, shellGames: false, folder: 'yes' };
const brave: WatchClient = { native: false, shellGames: false, folder: 'brave' };
const firefox: WatchClient = { native: false, shellGames: false, folder: 'no' };
const app: WatchClient = { native: true, shellGames: true, folder: 'no' };
const oldApp: WatchClient = { native: true, shellGames: false, folder: 'no' };

test('the Community Patch and 1.04 are watched at once by every client that plays them', () => {
  for (const client of [chrome, brave, firefox, app])
    for (const game of [patch, zh104])
      assert.equal(watchVerdict(game, client), 'watch');
  assert.equal(watchVerdict(patch, oldApp), 'watch');
});

test('a mod this browser lacks must download first where it may write the game folder', () => {
  assert.equal(watchVerdict(contra, chrome), 'get');
  assert.equal(watchVerdict(contra, brave), 'get', 'Brave without its setting gets the steps to it on the click');
  assert.equal(watchVerdict(contraKept, chrome), 'watch');
});

test('in the app of bridge 2 a mod its shell does not keep is a download too; one it keeps is watched at once', () => {
  assert.equal(watchVerdict(contra, app), 'get');
  assert.equal(watchVerdict(contraKept, app), 'watch');
});

test('WATCH without the mod opens the question and starts nothing; with it, it watches; greyed, it does nothing', () => {
  for (const client of [chrome, brave, app]) {
    const calls: string[] = [];
    watchClick(watchVerdict(contra, client), { ask: () => calls.push('ask'), watch: () => calls.push('watch') });
    assert.deepEqual(calls, ['ask'], 'no download, no switch of the engine, before DOWNLOAD AND WATCH');
  }
  const kept: string[] = [];
  watchClick(watchVerdict(contraKept, chrome), { ask: () => kept.push('ask'), watch: () => kept.push('watch') });
  assert.deepEqual(kept, ['watch']);
  const greyed: string[] = [];
  watchClick(watchVerdict(contra, firefox), { ask: () => greyed.push('ask'), watch: () => greyed.push('watch') });
  assert.deepEqual(greyed, []);
});

test('WATCH is greyed, with the reason, where the client cannot play the game', () => {
  assert.equal(watchVerdict(contra, firefox), 'no-mods');
  assert.equal(watchVerdict(contra, oldApp), 'old-shell');
  assert.equal(watchVerdict(zh104, oldApp), 'old-shell');
  assert.equal(watchVerdict(coming, chrome), 'soon');
});
