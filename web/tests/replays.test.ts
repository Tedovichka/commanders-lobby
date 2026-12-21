// The list of the replays (src/replays.ts): the orders of its columns, the query of a page, the length of a game, the sides
// of its players and the link of a download in a browser and in a native app. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { ReplayPlayer } from '../src/contracts.ts';
import { defaultOrder, downloadLink, nextSort, replayLength, replayQuery, replaySides } from '../src/replays.ts';

test('a column sorts the maps from A and the rest the newest, longest and most first, and the other way at the next click', () => {
  assert.equal(defaultOrder('map'), 'asc');
  assert.equal(defaultOrder('date'), 'desc');
  assert.deepEqual(nextSort({ sort: 'date', order: 'desc' }, 'date'), { sort: 'date', order: 'asc' });
  assert.deepEqual(nextSort({ sort: 'date', order: 'asc' }, 'map'), { sort: 'map', order: 'asc' });
  assert.deepEqual(nextSort({ sort: 'map', order: 'asc' }, 'length'), { sort: 'length', order: 'desc' });
});

test('the query of a page asks for only mine when it is on', () => {
  assert.equal(replayQuery({ sort: 'players', order: 'desc', offset: 50, limit: 50, mine: false }), '?sort=players&order=desc&offset=50&limit=50');
  assert.equal(replayQuery({ sort: 'date', order: 'asc', offset: 0, limit: 50, mine: true }), '?sort=date&order=asc&offset=0&limit=50&mine=true');
});

test('the length of a game is minutes and seconds, with hours past one, and a dash where the replay does not tell', () => {
  assert.equal(replayLength(425), '7:05');
  assert.equal(replayLength(3729), '1:02:09');
  assert.equal(replayLength(0), '—');
});

test('the players go by their teams, and one of no team is a side alone', () => {
  const player = (name: string, team: number): ReplayPlayer => ({ name, bot: null, army: 2, color: 0, team, result: '' });
  const sides = replaySides([player('a', 1), player('b', 0), player('c', 1), player('d', -1), player('e', -1)]);
  assert.deepEqual(sides.map((side) => side.map((p) => p.name)), [['a', 'c'], ['b'], ['d'], ['e']]);
});

test('a browser saves the file of the link, a native app opens it in the system browser', () => {
  assert.deepEqual(downloadLink('/api/replays/x/file', false), { href: '/api/replays/x/file', download: '' });
  assert.deepEqual(downloadLink('/api/replays/x/file', true), { href: '/api/replays/x/file', target: '_blank', rel: 'noopener' });
});
