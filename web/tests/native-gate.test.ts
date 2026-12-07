// The start screen of the native client (src/nativeGate.ts): one line and a bar while the shell checks the game,
// downloads the Community Patch and the engine and starts it; the shell's own reason when it stops, with the way on;
// "The game could not start" when its events stop. Never a bare "0.0 MB" without a file, never a bar without end.
// node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { nextDownload, type LoadProgress } from '../src/download.ts';
import { nativeGateView, STALL_MS, STALLED, STARTING_STALL_MS } from '../src/nativeGate.ts';

const MB = 1048576;
const started = 1000;
const at = (detail: Partial<LoadProgress>, now: number, last: LoadProgress | null = null) => nextDownload(last, detail, now);
const view = (progress: LoadProgress | null, now: number, more: { folderError?: string; error?: string } = {}) =>
  nativeGateView({ folderError: more.folderError ?? '', error: more.error ?? '', progress, started, now });

test('before any event, and while it checks, the game is being checked', () => {
  assert.deepEqual(view(null, started + 500), { kind: 'progress', line: 'Checking the game…', percent: null });
  const checking = at({ stage: 'checking', bytes: 0, totalBytes: 0, file: '', part: 'patch' }, started + 800);
  assert.deepEqual(view(checking, started + 900), { kind: 'progress', line: 'Checking the game…', percent: null });
});

test('the Community Patch downloads with its archive of the count and its megabytes of the whole', () => {
  const p = at({ stage: 'download', part: 'patch', file: '600_900_SuperPatch_Core.big', fileIndex: 3, files: 8, bytes: 13 * MB, totalBytes: 46 * MB }, started + 4000);
  const v = view(p, started + 4100);
  assert.equal(v.kind, 'progress');
  assert.equal((v as { line: string }).line, 'Downloading the Community Patch: 3 of 8 · 13.0 of 46.0 MB');
  assert.ok(Math.abs((v as { percent: number }).percent - (100 * 13) / 46) < 0.01);
});

test('the engine downloads after it', () => {
  const p = at({ stage: 'download', part: 'engine', file: 'CommandersEngine.exe', bytes: 2 * MB, totalBytes: 9.5 * MB }, started + 9000);
  assert.equal((view(p, started + 9100) as { line: string }).line, 'Downloading the engine: 2.0 of 9.5 MB');
});

test('a shell before the parts: the part from its file, the megabytes so far, and never a bare 0.0 MB', () => {
  const patch = at({ stage: 'download', file: 'Community Patch', bytes: 12.4 * MB, totalBytes: 0 }, started + 2000);
  assert.deepEqual(view(patch, started + 2100), { kind: 'progress', line: 'Downloading the Community Patch: 12.4 MB', percent: null });
  const engine = at({ stage: 'download', file: 'engine', bytes: 0, totalBytes: 0 }, started + 3000);
  assert.deepEqual(view(engine, started + 3100), { kind: 'progress', line: 'Downloading the engine…', percent: null });
  const nothing = at({ stage: 'download', file: '', bytes: 0, totalBytes: 0 }, started + 3500);
  assert.equal((view(nothing, started + 3600) as { line: string }).line, 'Checking the game…');
  for (const p of [patch, engine, nothing])
    assert.ok(!/(^|\s)0\.0 MB/.test((view(p, started + 4000) as { line: string }).line));
});

test('then the engine starts, and a boot may be quiet longer than a download', () => {
  const p = at({ stage: 'starting', bytes: 0, totalBytes: 0, file: '' }, started + 20000);
  assert.deepEqual(view(p, started + 20500), { kind: 'progress', line: 'Starting…', percent: null });
  assert.equal(view(p, started + 20000 + STALL_MS + 1000).kind, 'progress');
  assert.deepEqual(view(p, started + 20000 + STARTING_STALL_MS + 1), { kind: 'error', message: STALLED });
});

test("the shell's reason of a stop shows as it is, with the way on", () => {
  const p = at({ stage: 'download', part: 'patch', file: 'a.big', bytes: 5 * MB, totalBytes: 46 * MB }, started + 3000);
  const reason = 'the archive 600_900_SuperPatch_Core.big did not come: HTTP 503';
  assert.deepEqual(view(p, started + 3100, { error: reason }), { kind: 'error', message: reason });
  assert.deepEqual(view(null, started + 100, { folderError: 'Command & Conquer Generals Zero Hour was not found. Choose its folder.' }),
    { kind: 'folder', message: 'Command & Conquer Generals Zero Hour was not found. Choose its folder.' });
});

test('events that stop for 20 s while it checks or downloads: the game could not start', () => {
  const p = at({ stage: 'download', part: 'patch', file: 'a.big', fileIndex: 1, files: 8, bytes: 1 * MB, totalBytes: 46 * MB }, started + 5000);
  assert.equal(view(p, started + 5000 + STALL_MS - 1).kind, 'progress');
  assert.deepEqual(view(p, started + 5000 + STALL_MS + 1), { kind: 'error', message: STALLED });
  // No event at all since the start.
  assert.deepEqual(view(null, started + STALL_MS + 1), { kind: 'error', message: STALLED });
});

test('a mod\'s download in the shell of bridge 2, which names no part: the mod\'s, by its name, on its card', () => {
  const checking = at({ stage: 'checking', bytes: 400 * MB, totalBytes: 1345 * MB, file: 'contra-00.big.mod' }, started + 1000);
  assert.equal((nativeGateView({ folderError: '', error: '', progress: checking, started, now: started + 1100, modName: 'Contra 009 Final' }) as { line: string }).line,
    'Checking Contra 009 Final…');
  const download = at({ stage: 'download', bytes: 600 * MB, totalBytes: 1345 * MB, file: 'contra-01.big.mod' }, started + 2000);
  assert.deepEqual(nativeGateView({ folderError: '', error: '', progress: download, started, now: started + 2100, modName: 'Contra 009 Final' }),
    { kind: 'progress', line: 'Downloading Contra 009 Final: 600.0 of 1345.0 MB', percent: (100 * 600) / 1345 });
});

