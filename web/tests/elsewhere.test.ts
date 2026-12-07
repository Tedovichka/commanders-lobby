// The page whose lobby is in another window or app (src/ui/Elsewhere.tsx, SignedInElsewhere and PlayingElsewhere of the
// hub): its texts in every language of the lobby. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { LANGUAGES } from '../src/text.ts';
import { strings } from '../src/strings.ts';

test('the texts of the lobby in another window or app, in every language of the lobby', () => {
  const keys = Object.keys(strings).filter((key) => key.startsWith('Elsewhere.'));
  assert.deepEqual(keys.sort(), ['Elsewhere.ContinueHere', 'Elsewhere.Lobby', 'Elsewhere.Match', 'Elsewhere.UseHere']);
  for (const { code } of LANGUAGES.filter((language) => language.code !== 'en')) {
    const table = JSON.parse(readFileSync(new URL(`../src/i18n/${code}.json`, import.meta.url), 'utf8')) as Record<string, string>;
    for (const key of keys)
      assert.ok(table[key], `${code} has no ${key}`);
  }
});
