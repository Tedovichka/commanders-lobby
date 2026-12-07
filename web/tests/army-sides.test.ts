// The armies of a game in the columns of their sides (src/armySides.ts): Zero Hour's in USA, China and GLA, a mod's by
// the first word of its names, a word of one army alone being no side. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { armySides } from '../src/armySides.ts';
import { Army, type GameInfo } from '../src/contracts.ts';

(globalThis as { document?: unknown }).document = { documentElement: {} };

const mod = (...names: string[]) => ({ armies: names.map((name, i) => ({ template: i + 2, name })) }) as GameInfo;
const shape = (game: GameInfo | null) => {
  const { columns, rest } = armySides(game);
  return { columns: columns.map((c) => `${c.label}: ${c.armies.map((a) => a.name).join(', ')}`), rest: rest.map(String) };
};

test('Zero Hour\'s armies are in USA, China and GLA, each with its generals', () => {
  const { columns, rest } = armySides(null);
  assert.deepEqual(columns.map((c) => c.label), ['USA', 'China', 'GLA']);
  assert.deepEqual(columns[0].armies.map((a) => a.army), [Army.Usa, Army.UsaSuperweapon, Army.UsaLaser, Army.UsaAirForce]);
  assert.deepEqual(columns[0].armies.map((a) => a.name), ['USA', 'Superweapon', 'Laser', 'Air Force']);
  assert.deepEqual(rest, []);
});

test('a mod\'s sides are the first words of its names, Russia too, and USA, China and GLA come first', () => {
  const game = mod('Russia Commander In Chief', 'USA Commander In Chief', 'China Tank General', 'Russia Rocket General', 'GLA Toxin General',
    'USA Laser General', 'China Nuke General', 'GLA Stealth General');
  assert.deepEqual(shape(game).columns, ['USA: Commander In Chief, Laser General', 'China: Tank General, Nuke General',
    'GLA: Toxin General, Stealth General', 'Russia: Commander In Chief, Rocket General']);
  assert.deepEqual(shape(game).rest, []);
});

test('a word of one army is no side, but USA, China and GLA are once there is a side; a colon is no part of a side', () => {
  const game = mod('America: Alliance', 'America: USA', 'EU: Germany', 'EU: France', 'Eastern Alliance Ukraine', 'China Rogue General');
  assert.deepEqual(shape(game).columns, ['China: Rogue General', 'America: Alliance, USA', 'EU: Germany, France']);
  assert.deepEqual(shape(game).rest, ['6']);
});

test('armies of no side at all are a list, as the game lists them', () => {
  assert.deepEqual(shape(mod('USA', 'China', 'GLA', 'Russia')), { columns: [], rest: ['2', '3', '4', '5'] });
  assert.deepEqual(shape(mod('GDI', 'Task Force Talon', 'Nod', 'Black Hand')), { columns: [], rest: ['2', '3', '4', '5'] });
  // A side's own army, the side alone, is in its column by its name.
  assert.deepEqual(shape(mod('USA', 'USA Laser General', 'China')).columns, ['USA: USA, Laser General', 'China: China']);
});
