// The gate while the game downloads (src/download.ts), from the loadprogress events of the engine page: what was the
// lobby's half of the suite's case download-gate. A line of 2 MB/s delivers the 60 MB of the patch and the engine in
// events of a quarter second; the gate says the megabytes, the percent, then the time left, never going back, and the
// start once all is in. From the cache the engine page says it starts at once, and the gate goes to the start.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { downloadLine, duration, nextDownload, type LoadProgress } from '../src/download.ts';

const MB = 1048576;

/** The events of a download of total bytes at rate bytes a second, every quarter second, then the start. */
function slowLine(total: number, rate: number) {
  const events: { at: number; detail: Partial<LoadProgress> }[] = [];
  for (let at = 250; at * rate / 1000 < total; at += 250)
    events.push({ at, detail: { stage: 'download', bytes: Math.floor(at * rate / 1000), totalBytes: total, file: at < 10000 ? 'patch.big' : 'commanders.wasm' } });
  events.push({ at: Math.ceil(total / rate * 1000), detail: { stage: 'starting', bytes: total, totalBytes: total, file: '' } });
  return events;
}

test('a slow line: the megabytes of all of it, the percent never going back, the time left after 2 s, then the start', () => {
  const start = 1000;
  let download: LoadProgress | null = null;
  const lines: string[] = [];
  const percents: number[] = [];
  for (const { at, detail } of slowLine(60 * MB, 2 * MB)) {
    download = nextDownload(download, detail, start + at);
    if (download.stage === 'starting')
      break;
    const line = downloadLine(download, start + at);
    lines.push(line.text);
    percents.push(line.percent ?? -1);
  }
  assert.equal(download?.stage, 'starting');
  assert.ok(lines.length >= 10, `${lines.length} steps`);
  assert.match(lines[0], /^0\.5 of 60\.0 MB · 0%$/);
  assert.ok(percents.every((p, i) => i === 0 || p >= percents[i - 1]), percents.join(', '));
  assert.ok(!/ left$/.test(lines[6]), 'no time left before 2 s');
  assert.match(lines[8], / · about 2\d s left$/);
  assert.match(lines[lines.length - 1], /^59\.\d of 60\.0 MB · 9\d% · about 1 s left$/);
});

test('the time of the download counts from its first event, not from each', () => {
  let download = nextDownload(null, { stage: 'download', bytes: 1 * MB, totalBytes: 10 * MB }, 1000);
  download = nextDownload(download, { stage: 'download', bytes: 3 * MB, totalBytes: 10 * MB }, 3000);
  assert.equal(download.since, 1000);
  assert.equal(downloadLine(download, 3000).text, '3.0 of 10.0 MB · 30% · about 5 s left');
});

test('a launch that starts again (fewer bytes, or after a start) downloads from its start, and its time with it', () => {
  let download = nextDownload(null, { stage: 'download', bytes: 5 * MB, totalBytes: 10 * MB }, 1000);
  download = nextDownload(download, { stage: 'download', bytes: 1 * MB, totalBytes: 10 * MB }, 9000);
  assert.equal(download.since, 9000);
  download = nextDownload(download, { stage: 'starting', bytes: 10 * MB, totalBytes: 10 * MB }, 9500);
  download = nextDownload(download, { stage: 'download', bytes: 2 * MB, totalBytes: 10 * MB }, 20000);
  assert.equal(download.since, 20000);
});

test('from the cache the engine page starts at once: the gate goes to the start without a download', () => {
  const download = nextDownload(null, { stage: 'starting', bytes: 0, totalBytes: 0, file: '' }, 500);
  assert.equal(download.stage, 'starting');
});

test('a download whose total is not known says the megabytes only, with no bar of its part', () => {
  assert.deepEqual(downloadLine(nextDownload(null, { bytes: 3 * MB }, 0), 5000), { text: '3.0 MB', percent: null });
});

test('the time left in words', () => {
  assert.equal(duration(0.2), 'about 1 s');
  assert.equal(duration(42), 'about 42 s');
  assert.equal(duration(130), 'about 2 min 10 s');
  assert.equal(duration(180), 'about 3 min');
});
