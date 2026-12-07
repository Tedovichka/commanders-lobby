// The graph of the game server's frames a second on the players page over the game (src/serverGraph.ts).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import type { MatchServerSample, MatchServerStatus } from '../src/contracts.ts';
import { SERVER_GRAPH_SECONDS, serverClass, serverGraphArea, serverGraphPath, serverTarget, serverTargetY } from '../src/serverGraph.ts';

const sample = (framesPerSecond: number, paused = false): MatchServerSample => ({ framesPerSecond, workMs: 20, worstMs: 40, paused });
const status = (samples: MatchServerSample[], target = 30): MatchServerStatus => ({ targetFramesPerSecond: target, samples });

test('the full speed is the server\'s, 30 before it tells', () => {
  assert.equal(serverTarget(status([], 120)), 120);
  assert.equal(serverTarget(status([], 0)), 30);
  assert.equal(serverTarget(null), 30);
});

test('the frames a second show good at the full speed, warn a little below, bad below that', () => {
  assert.equal(serverClass(30, 30), 'good');
  assert.equal(serverClass(29.2, 30), 'good');
  assert.equal(serverClass(27, 30), 'warn');
  assert.equal(serverClass(24, 30), 'bad');
  assert.equal(serverClass(117, 120), 'good');
  assert.equal(serverClass(116, 120), 'warn');
});

test('the newest second is at the right, a step a second, the full speed at a fifth of the height', () => {
  assert.equal(serverTargetY(100), 20);
  const path = serverGraphPath(status([sample(30), sample(15)]), 179, 100, SERVER_GRAPH_SECONDS);
  // 30 frames a second is the line of the full speed; 15 half way to the bottom of 37.5.
  assert.equal(path, 'M178.0,20.0L179.0,60.0');
});

test('a pause of the game breaks the line, and the frames stay within the graph', () => {
  const path = serverGraphPath(status([sample(30), sample(0, true), sample(60), sample(-1)]), 179, 100, SERVER_GRAPH_SECONDS);
  assert.equal(path, 'M176.0,20.0M178.0,0.0L179.0,100.0');
  assert.equal(serverGraphPath(status([]), 179, 100), '');
});

test('the area under the line closes to the bottom for each run of the line', () => {
  const area = serverGraphArea(status([sample(30), sample(0, true), sample(60), sample(30)]), 179, 100, SERVER_GRAPH_SECONDS);
  assert.equal(area, 'M176.0,100.0L176.0,20.0L176.0,100.0ZM178.0,100.0L178.0,0.0L179.0,20.0L179.0,100.0Z');
  assert.equal(serverGraphArea(status([]), 179, 100), '');
});
