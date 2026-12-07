// The choice of a map (src/mapChoice.ts): the sections of the maps (played lately, marked, the game's own, ours,
// defense, coop, community), a search across all of them by the words of a name or a number of players, the players
// and the size of the field to filter by, the orders, and the map a new room offers. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import {
  filterMaps, kindOf, mapsOf, offeredMap, openingSection, playerCounts, searchMaps, sectionsOf, sizeOf, sortMaps,
} from '../src/mapChoice.ts';
import { Army, type MapInfo } from '../src/contracts.ts';

const map = (id: string, name: string, maxPlayers: number, extra: Partial<MapInfo> = {}): MapInfo =>
  ({ id, name, maxPlayers, folder: name, files: null, sides: null, ...extra } as MapInfo);
const files = [{ name: 'x.map', size: 1, sha256: '' }];
const maps = [
  map('desert', 'Tournament Desert', 2, { kind: 'official', field: [204, 270], plays: 9, order: 0 }),
  map('tundra', 'Tournament Tundra', 2, { kind: 'official', field: [300, 300], plays: 2, order: 1 }),
  map('alpine', 'Alpine Assault', 8, { kind: 'official', field: [400, 400], order: 2 }),
  map('ds32', 'Destruction Station 32', 32, { kind: 'own', files, field: [840, 840], order: 3 }),
  map('massacre', 'AOD - Massacre Final!', 5, { kind: 'defense', files, order: 4,
    bot: { slot: 4, army: Army.Gla, startPosition: 4, team: -1, difficulty: true } }),
  map('coop', 'CO-OP_GC_SupW_Hard_v2', 2, { kind: 'coop', files, order: 5 }),
  map('sin', 'Sin City', 8, { kind: 'community', files, field: [450, 450], plays: 4, order: 6 }),
  map('cafe', 'Café Clash', 4, { kind: 'community', files, field: [451, 450], order: 7 }),
];

test('each map is of its kind; a list of an older lobby without kinds shows them by what it has', () => {
  assert.deepEqual(maps.map(kindOf), ['official', 'official', 'official', 'own', 'defense', 'coop', 'community', 'community']);
  assert.equal(kindOf(map('old', 'Old', 2)), 'official');
  assert.equal(kindOf(map('old', 'Old', 32, { files, sides: [[0], [1]] })), 'own');
  assert.equal(kindOf(map('old', 'Old', 5, { files, bot: maps[4].bot })), 'defense');
  assert.equal(kindOf(map('old', 'Old', 4, { files })), 'community');
});

test('the sections: played lately in their order, the marked ones the latest first, then the kinds; none empty', () => {
  assert.deepEqual(sectionsOf(maps, ['sin', 'gone', 'desert'], ['massacre', 'sin']), [
    { id: 'recent', count: 2 }, { id: 'favorites', count: 2 }, { id: 'official', count: 3 }, { id: 'own', count: 1 },
    { id: 'defense', count: 1 }, { id: 'coop', count: 1 }, { id: 'community', count: 2 },
  ]);
  assert.deepEqual(sectionsOf(maps.slice(0, 3), [], []).map((s) => s.id), ['official']);
  assert.deepEqual(mapsOf('recent', maps, ['sin', 'gone', 'desert'], []).map((m) => m.id), ['sin', 'desert']);
  assert.deepEqual(mapsOf('favorites', maps, [], ['massacre', 'sin']).map((m) => m.id), ['sin', 'massacre']);
  assert.deepEqual(mapsOf('community', maps, [], []).map((m) => m.id), ['sin', 'cafe']);
});

test('the choice opens on the section of the map chosen, else on the first that has maps', () => {
  assert.equal(openingSection(maps, 'massacre', [], []), 'defense');
  assert.equal(openingSection(maps, 'gone', ['desert'], []), 'recent');
  assert.equal(openingSection(maps, 'gone', [], []), 'official');
});

test('a search finds across the sections by every word of a name, without care for case and accents, or by a number of players', () => {
  assert.deepEqual(searchMaps(maps, 'tournament').map((m) => m.id), ['desert', 'tundra']);
  assert.deepEqual(searchMaps(maps, 'TOURN tun').map((m) => m.id), ['tundra']);
  assert.deepEqual(searchMaps(maps, 'cafe').map((m) => m.id), ['cafe']);
  assert.deepEqual(searchMaps(maps, '8').map((m) => m.id), ['alpine', 'sin']);
  assert.deepEqual(searchMaps(maps, 'nothing'), []);
});

test('the players and the size of the field filter; a map whose field is not known is of no size', () => {
  assert.deepEqual(playerCounts(maps), [{ players: 2, count: 3 }, { players: 4, count: 1 }, { players: 5, count: 1 }, { players: 8, count: 2 }, { players: 32, count: 1 }]);
  assert.deepEqual(filterMaps(maps, 8, 'all').map((m) => m.id), ['alpine', 'sin']);
  assert.deepEqual(maps.map(sizeOf), ['small', 'small', 'medium', 'large', null, null, 'medium', 'large']);
  assert.deepEqual(filterMaps(maps, 'all', 'large').map((m) => m.id), ['ds32', 'cafe']);
  assert.deepEqual(filterMaps(maps, 8, 'medium').map((m) => m.id), ['alpine', 'sin']);
});

test('the orders: by name, the most played lately first, the latest to come first; by name among equals', () => {
  assert.deepEqual(sortMaps(maps, 'name').map((m) => m.id), ['alpine', 'massacre', 'cafe', 'coop', 'ds32', 'sin', 'desert', 'tundra']);
  assert.deepEqual(sortMaps(maps, 'popular').map((m) => m.id).slice(0, 4), ['desert', 'sin', 'tundra', 'alpine']);
  assert.deepEqual(sortMaps(maps, 'new').map((m) => m.id), ['cafe', 'sin', 'coop', 'massacre', 'ds32', 'alpine', 'tundra', 'desert']);
});

test('a new room offers the map played last of the game, else the preferred one it has, else its first', () => {
  assert.equal(offeredMap(maps, ['tundra', 'desert'], ['desert']), 'tundra');
  assert.equal(offeredMap(maps, ['not-of-this-game'], ['desert']), 'desert');
  assert.equal(offeredMap(maps, [], ['not-here']), 'desert');
  assert.equal(offeredMap([], [], ['desert']), '');
});
