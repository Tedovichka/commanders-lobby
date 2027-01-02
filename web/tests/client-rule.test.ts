// What each client does with mods and the full screen (src/clientRule.ts): the native client's shell gets the mods, the
// Linux app (WebKitGTK, no folder picker) and the Windows app (WebView2, which has one) alike, and nothing there names a
// browser; the full screen is the shell's window, or none under a shell without it. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fullscreenOf, modNoteOf, modSupportOf } from '../src/clientRule.ts';
import { strings } from '../src/strings.ts';

const linuxApp = { native: true, picker: false, brave: false };
const windowsApp = { native: true, picker: true, brave: false };
const chrome = { native: false, picker: true, brave: false };
const braveOff = { native: false, picker: false, brave: true };
const firefox = { native: false, picker: false, brave: false };

test('the mods of the native client are its shell\'s, in the Linux app and in the Windows app alike', () => {
  assert.equal(modSupportOf(linuxApp), 'native');
  assert.equal(modSupportOf(windowsApp), 'native', 'WebView2\'s own picker is not the way: the shell downloads');
  assert.equal(modSupportOf(chrome), 'yes');
  assert.equal(modSupportOf(braveOff), 'brave');
  assert.equal(modSupportOf(firefox), 'no');
});

test('under the app a mod needs no note, but with an older shell; no browser is ever named', () => {
  assert.equal(modNoteOf('native', true), null);
  assert.equal(modNoteOf('native', false), 'old-shell');
  // The note of an older shell names no browser.
  assert.ok(!/Chrome|Edge|Opera|Brave/.test(strings['Games.NativePatchOnly']));
  // In browsers, as before.
  assert.equal(modNoteOf('yes', true), null);
  assert.equal(modNoteOf('brave', true), 'brave');
  assert.equal(modNoteOf('no', true), 'no-mods');
  // A game with an engine of its own: for the browsers alone.
  assert.equal(modNoteOf('native', false, true), 'browser-only');
  assert.equal(modNoteOf('yes', true, true), null);
});

test('the full screen is the shell\'s window, hidden under a shell without the call, the browser\'s in a browser', () => {
  assert.equal(fullscreenOf({ native: true, shellFullscreen: true }), 'shell');
  assert.equal(fullscreenOf({ native: true, shellFullscreen: false }), 'hidden', 'WebKitGTK aborts on the page\'s own request');
  assert.equal(fullscreenOf({ native: false, shellFullscreen: false }), 'browser');
});
