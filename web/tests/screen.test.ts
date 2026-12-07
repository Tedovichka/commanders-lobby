// The screen of a phone or a tablet in a match (src/screen.ts): the full screen where the browser has one, the sign to turn
// the device held upright, and nothing of either on a computer. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { pageLayout, PHONE_QUERY, phoneLayout, TOUCH_HELP_WORDS, touchHelpKey, touchHelpTexts, touchScreen, wantsFullscreen, wantsLandscape, type ScreenState } from '../src/screen.ts';
import { strings } from '../src/strings.ts';
import { LANGUAGES } from '../src/text.ts';

const phone: ScreenState = { touch: true, inMatch: true, standalone: false, canFullscreen: true, fullscreen: false, portrait: false };

test('a phone or a tablet is a touch screen whose main pointer is a finger; a laptop with a mouse is not', () => {
  assert.equal(touchScreen({ coarsePointer: true, maxTouchPoints: 5 }), true);
  assert.equal(touchScreen({ coarsePointer: false, maxTouchPoints: 10 }), false, 'a touch laptop: its mouse is the main pointer');
  assert.equal(touchScreen({ coarsePointer: false, maxTouchPoints: 0 }), false);
  assert.equal(touchScreen({ coarsePointer: true, maxTouchPoints: 0 }), false);
});

test('a match on a touch screen goes into the full screen, until it is there', () => {
  assert.equal(wantsFullscreen(phone), true);
  assert.equal(wantsFullscreen({ ...phone, fullscreen: true }), false);
});

test('no full screen out of a match, on a computer, from the home screen, or where the browser has none (Safari of the iPhone)', () => {
  assert.equal(wantsFullscreen({ ...phone, inMatch: false }), false);
  assert.equal(wantsFullscreen({ ...phone, touch: false }), false);
  assert.equal(wantsFullscreen({ ...phone, standalone: true }), false);
  assert.equal(wantsFullscreen({ ...phone, canFullscreen: false }), false);
});

test('a match held upright on a touch screen shows the sign to turn the device; landscape and computers do not', () => {
  assert.equal(wantsLandscape({ ...phone, portrait: true }), true);
  assert.equal(wantsLandscape({ ...phone, portrait: true, canFullscreen: false, standalone: true }), true, 'the iPhone too');
  assert.equal(wantsLandscape(phone), false);
  assert.equal(wantsLandscape({ ...phone, portrait: true, touch: false }), false);
  assert.equal(wantsLandscape({ ...phone, portrait: true, inMatch: false }), false);
});

test('a computer\'s window shows the pages whole, smaller down to half; a phone or an upright tablet lays them out at their size', () => {
  assert.deepEqual(pageLayout(1920, 1080), { compact: false, scale: 1 });
  assert.deepEqual(pageLayout(1600, 900), { compact: false, scale: 1 });
  assert.deepEqual(pageLayout(1280, 720), { compact: false, scale: 0.8 });
  assert.deepEqual(pageLayout(1180, 820), { compact: false, scale: 1180 / 1600 }, 'an iPad held sideways');
  assert.deepEqual(pageLayout(1600, 600), { compact: false, scale: 2 / 3 });
  assert.deepEqual(pageLayout(852, 393), { compact: true, scale: 1 }, 'a phone held sideways');
  assert.deepEqual(pageLayout(393, 852), { compact: true, scale: 1 }, 'a phone held upright');
  assert.deepEqual(pageLayout(820, 1180), { compact: true, scale: 1 }, 'an iPad held upright');
  assert.deepEqual(pageLayout(1366, 500), { compact: true, scale: 1 }, 'a window lower than 560');
});

// The sizes of common iPhones and of Safari's window on them with its bars, either way held.
const phones: [number, number, string][] = [
  [375, 667, 'iPhone SE upright'], [667, 375, 'iPhone SE sideways'], [375, 553, 'iPhone SE upright in Safari'], [667, 320, 'iPhone SE sideways in Safari'],
  [390, 844, 'iPhone 15 upright'], [844, 390, 'iPhone 15 sideways'], [734, 343, 'iPhone 15 sideways in Safari'],
  [430, 932, 'iPhone 15 Pro Max upright'], [932, 430, 'iPhone 15 Pro Max sideways'], [814, 380, 'iPhone 15 Pro Max sideways in Safari'],
];
const notPhones: [number, number, string][] = [
  [820, 1180, 'iPad upright'], [1180, 820, 'iPad sideways'], [1180, 740, 'iPad sideways in Safari'], [744, 1133, 'iPad mini upright'],
  [1133, 744, 'iPad mini sideways'], [1024, 1366, 'iPad Pro upright'], [1366, 1024, 'iPad Pro sideways'], [1600, 900, 'a computer'], [1280, 720, 'a laptop'],
];

test('a phone either way it is held takes the layout of a phone, a tablet or a computer never', () => {
  for (const [width, height, what] of phones) {
    assert.equal(phoneLayout(width, height), true, what);
    assert.equal(pageLayout(width, height).compact, true, `${what}: the phone's rules are of the compact pages`);
  }
  for (const [width, height, what] of notPhones)
    assert.equal(phoneLayout(width, height), false, what);
});

test('the styles lay the pages out for a phone by the same window as phoneLayout', () => {
  const css = readFileSync(new URL('../src/styles.css', import.meta.url), 'utf8');
  assert.equal(PHONE_QUERY, '(max-width: 699px), (max-height: 500px)');
  assert.ok(css.includes(`@media ${PHONE_QUERY} {`), 'the rules of every phone');
  assert.ok(css.includes('@media (max-width: 699px) and (min-height: 501px) {'), 'held upright');
  assert.ok(css.includes('@media (max-height: 500px) {'), 'held sideways');
  // Nothing else of the styles goes by the size of the window: a tablet keeps its layout.
  const queries = [...css.matchAll(/@media ([^{]+)\{/g)].map((m) => m[1].trim());
  assert.deepEqual(queries.filter((q) => q.includes('width') || q.includes('height')),
    [PHONE_QUERY, '(max-width: 699px) and (min-height: 501px)', '(max-height: 500px)']);
});

test('the help of the keys of the fingers has every word in English, sent left to right, and in every language of the lobby', () => {
  const english = touchHelpTexts();
  assert.equal(english.dir, 'ltr');
  assert.equal(touchHelpKey('teamsTap'), 'TouchHelp.TeamsTap');
  for (const word of TOUCH_HELP_WORDS) {
    assert.ok(strings[touchHelpKey(word)], word);
    assert.equal(english[word], strings[touchHelpKey(word)]);
  }
  for (const { code } of LANGUAGES.filter((l) => l.code !== 'en')) {
    const table: Record<string, string> = JSON.parse(readFileSync(new URL(`../src/i18n/${code}.json`, import.meta.url), 'utf8'));
    for (const word of TOUCH_HELP_WORDS)
      assert.ok(table[touchHelpKey(word)], `${code}: ${word}`);
  }
});
