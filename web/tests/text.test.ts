// The texts in the language shown (src/text.ts): a server's error in English with its values comes out in the words of
// the table with those values, the problems of a browser's check come in English and show in the language shown, and a
// counted text takes the form of the plural category of its number. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { armyName, count, english, errorText, hasZeroHourArmies, problemText, setLanguage, valuesIn } from '../src/text.ts';
import { Army, type GameInfo } from '../src/contracts.ts';
import { strings } from '../src/strings.ts';

// setLanguage sets the language and the direction of the page.
(globalThis as { document?: unknown }).document = { documentElement: {} };

test('the values of a text made from a template, or null when the text is not of it', () => {
  assert.deepEqual(valuesIn('{0} does not have {1} in the browser yet.', 'Bob does not have Contra X in the browser yet.'), ['Bob', 'Contra X']);
  assert.deepEqual(valuesIn('This map has room for {0}; there are more in the room.', 'This map has room for 8; there are more in the room.'), ['8']);
  assert.equal(valuesIn('{0} has no such map.', 'There is no such map.'), null);
  // The literal parts are not patterns.
  assert.equal(valuesIn('No game server has {0} now.', 'No game server has Contra now!'), null);
});

test('in English an error shows as the server wrote it, and one the table does not know as it came', () => {
  assert.equal(errorText('game_missing', 'Bob does not have Contra X in the browser yet.'), 'Bob does not have Contra X in the browser yet.');
  assert.equal(errorText('room_full', 'The room is full!'), strings['Error.room_full']);
  assert.equal(errorText('no_such_code', 'As it came.'), 'As it came.');
  // A newer server's wording of a known code shows as it came, not as a template with {0} in it.
  assert.equal(errorText('map_too_small', 'Another wording.'), 'Another wording.');
});

test('a check sends its problems in English, the engine\'s in their brackets', () => {
  const sent = [english('Room.CheckNotUp'), english('Room.CheckNoDraw', 'no WebGL; ' + english('Room.CheckNoReason'))].join('; ');
  assert.equal(problemText(sent), sent, 'in English they show as they came');
  assert.match(sent, /^the game is not up in this tab; the game does not draw in this browser \(no WebGL; no reason given\): /);
});

test('in Russian a server error, the problems of a check and a counted text show in Russian', async () => {
  await setLanguage('ru', false);
  try {
    const missing = errorText('game_missing', 'Bob does not have Contra X in the browser yet.');
    assert.ok(missing.includes('Bob') && missing.includes('Contra X'), missing);
    assert.notEqual(missing, 'Bob does not have Contra X in the browser yet.');
    assert.match(missing, /[\u0410-\u044f]/);

    const sent = [english('Room.CheckNotUp'), english('Room.CheckNoDraw', 'no WebGL; ' + english('Room.CheckNoReason'))].join('; ');
    const shown = problemText(sent);
    assert.match(shown, /[\u0410-\u044f]/);
    // The engine's own words stay as they came; the check's are translated, inside the brackets too.
    assert.ok(shown.includes('no WebGL'), shown);
    assert.ok(!shown.includes('no reason given') && !shown.includes('the game is not up'), shown);
    const cannot = errorText('cannot_play', 'Bob cannot play: ' + sent);
    assert.ok(cannot.includes('Bob') && cannot.includes(shown), cannot);

    // One, few and many: 1 and 21 alike, 2 and 4 alike, 5 and 11 alike, each with its number.
    const form = (n: number) => count('Games.Rooms', n).replace(String(n), '#');
    assert.equal(form(1), form(21));
    assert.equal(form(2), form(4));
    assert.equal(form(5), form(11));
    assert.notEqual(form(1), form(2));
    assert.notEqual(form(2), form(5));
    assert.ok(count('Games.Rooms', 21).includes('21'));
  } finally {
    await setLanguage('en', false);
  }
  assert.equal(count('Games.Rooms', 1), '1 room');
  assert.equal(count('Games.Rooms', 5), '5 rooms');
});

test('Zero Hour\'s armies that the lobby names in English show in the language shown; a mod\'s keep its names', async () => {
  const zeroHour = { armies: [{ template: Army.Usa, name: 'USA' }, { template: Army.UsaSuperweapon, name: 'USA · Superweapon' }] } as GameInfo;
  const mod = { armies: [{ template: 5, name: 'USA Cybernetic General' }, { template: 6, name: 'China Tank General' }] } as GameInfo;
  assert.equal(hasZeroHourArmies(zeroHour), true);
  assert.equal(hasZeroHourArmies(mod), false);
  assert.equal(hasZeroHourArmies(null), true);
  assert.equal(armyName(Army.UsaSuperweapon, zeroHour), 'USA · Superweapon');
  await setLanguage('ru', false);
  try {
    assert.match(armyName(Army.UsaSuperweapon, zeroHour), /^\u0421\u0428\u0410 · /);
    assert.equal(armyName(5 as Army, mod), 'USA Cybernetic General');
    assert.notEqual(armyName(Army.Random, zeroHour), 'Random');
  } finally {
    await setLanguage('en', false);
  }
});
