// The BENCHMARK of the settings (src/benchmark.ts): the recording of a game for the engine's protocol, played on this
// client with no game server; a game without a recording of its own has no benchmark. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { benchmarkAddress, benchmarkOf, benchmarkText, BENCHMARKS, stoppedByPlayer } from '../src/benchmark.ts';
import { GameIds } from '../src/contracts.ts';

test('the Community Patch has the melee of Destruction Station; 1.04 and a mod have no benchmark', () => {
  assert.deepEqual(benchmarkOf(GameIds.Default), { name: 'bench-gfx', map: 'Destruction Station' });
  assert.equal(benchmarkOf(GameIds.ZeroHour), null);
  assert.equal(benchmarkOf('contra'), null);
  // Only games of the table, not what every object has.
  assert.equal(benchmarkOf('constructor'), null);
  assert.deepEqual(Object.keys(BENCHMARKS), [GameIds.Default]);
});

test('the recording is the one of the engine\'s protocol, with the build of the page in its address', () => {
  assert.equal(benchmarkAddress(GameIds.Default, 17, 'Ab3x9'), '/benchmark/bench-gfx-p17-v2.bin?build=Ab3x9');
  assert.equal(benchmarkAddress(GameIds.Default, 18, ''), '/benchmark/bench-gfx-p18-v2.bin');
  assert.equal(benchmarkAddress(GameIds.Default, 17, 'a b'), '/benchmark/bench-gfx-p17-v2.bin?build=a%20b');
});

test('no address without a recording of the game or before the engine said its protocol', () => {
  assert.equal(benchmarkAddress('contra', 17, ''), null);
  assert.equal(benchmarkAddress(GameIds.ZeroHour, 17, ''), null);
  assert.equal(benchmarkAddress(GameIds.Default, undefined, ''), null);
  assert.equal(benchmarkAddress(GameIds.Default, 0, ''), null);
});

test('the text of a result names the game and the map, then the engine\'s own line', () => {
  const engine = 'bench-gfx-p17-v2: 41.2 fps, 1% low 30.1, 0.1% low 27.5; frame 24.3 ms (p99 33.0), CPU 18.4 ms';
  assert.equal(benchmarkText('Community Patch', 'Destruction Station', engine), `Community Patch, Destruction Station: ${engine}`);
});

test('a run that the player stopped, on the page or in the game of the native client, failed in nothing', () => {
  assert.equal(stoppedByPlayer('stopped'), true);
  assert.equal(stoppedByPlayer('stopped in the game before its end'), true);
  assert.equal(stoppedByPlayer('stopped with Esc before its end'), true);
  // The shell's words for an engine that went are failures.
  assert.equal(stoppedByPlayer('the engine was stopped'), false);
  assert.equal(stoppedByPlayer('the engine stopped, code 3'), false);
  assert.equal(stoppedByPlayer('stoppedness'), false);
});
