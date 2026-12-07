// The game folder as a zip archive, for iPhone and iPad (src/zipEntries.ts): each stored entry a slice of the archive.
// node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { ZipError, zipEntries } from '../src/zipEntries.ts';
import { strings } from '../src/strings.ts';

interface Entry { name: string; data: Uint8Array; method?: number }

// A zip archive as zip -0 writes it: local headers with an extra field of their own, then the central directory.
function makeZip(entries: Entry[], localExtra = 4): File {
  const parts: Uint8Array[] = [];
  const central: Uint8Array[] = [];
  let at = 0;
  for (const entry of entries) {
    const name = new TextEncoder().encode(entry.name);
    const local = new DataView(new ArrayBuffer(30 + name.length + localExtra));
    local.setUint32(0, 0x04034b50, true);
    local.setUint16(8, entry.method ?? 0, true);
    local.setUint16(12, (2024 - 1980) << 9 | 5 << 5 | 17, true);
    local.setUint32(18, entry.data.length, true);
    local.setUint32(22, entry.data.length, true);
    local.setUint16(26, name.length, true);
    local.setUint16(28, localExtra, true);
    new Uint8Array(local.buffer).set(name, 30);
    const header = new DataView(new ArrayBuffer(46 + name.length));
    header.setUint32(0, 0x02014b50, true);
    header.setUint16(10, entry.method ?? 0, true);
    header.setUint16(14, (2024 - 1980) << 9 | 5 << 5 | 17, true);
    header.setUint32(20, entry.data.length, true);
    header.setUint32(24, entry.data.length, true);
    header.setUint16(28, name.length, true);
    header.setUint32(42, at, true);
    new Uint8Array(header.buffer).set(name, 46);
    parts.push(new Uint8Array(local.buffer), entry.data);
    central.push(new Uint8Array(header.buffer));
    at += local.byteLength + entry.data.length;
  }
  const dirSize = central.reduce((sum, c) => sum + c.length, 0);
  const end = new DataView(new ArrayBuffer(22));
  end.setUint32(0, 0x06054b50, true);
  end.setUint16(8, entries.length, true);
  end.setUint16(10, entries.length, true);
  end.setUint32(12, dirSize, true);
  end.setUint32(16, at, true);
  return new File([...parts, ...central, new Uint8Array(end.buffer)], 'game.zip');
}

const bytes = (text: string) => new TextEncoder().encode(text);

test('a stored archive gives each file at its path, with its bytes and time', async () => {
  const zip = makeZip([
    { name: 'Data/', data: new Uint8Array() },
    { name: 'INIZH.big', data: bytes('the archive of the expansion') },
    { name: 'ZH_Generals/INI.big', data: bytes('the base game') },
    { name: 'Data/Scripts/SkirmishScripts.scb', data: bytes('') },
  ]);
  const entries = await zipEntries(zip);
  assert.deepEqual(entries.map((e) => e.path), ['INIZH.big', 'ZH_Generals/INI.big', 'Data/Scripts/SkirmishScripts.scb']);
  assert.equal(await entries[0].file.text(), 'the archive of the expansion');
  assert.equal(await entries[1].file.text(), 'the base game');
  assert.equal(entries[1].file.name, 'INI.big');
  assert.equal(entries[2].file.size, 0);
  assert.equal(new Date(entries[0].file.lastModified).getFullYear(), 2024);
});

test('a compressed archive is refused with what to do', async () => {
  const zip = makeZip([{ name: 'INIZH.big', data: bytes('deflated'), method: 8 }]);
  await assert.rejects(zipEntries(zip), /without compression \(zip -0\)/);
});

test('a file that is no zip archive is refused', async () => {
  await assert.rejects(zipEntries(new File([bytes('not a zip at all, just text')], 'game.zip')), /is not a zip archive/);
});

test('a refusal names its reason and the archive, which the lobby says in the player\'s language', async () => {
  const compressed = makeZip([{ name: 'INIZH.big', data: bytes('deflated'), method: 8 }]);
  await assert.rejects(zipEntries(compressed), (error) => error instanceof ZipError && error.reason === 'Compressed' && error.file === compressed.name);
  await assert.rejects(zipEntries(new File([bytes('text')], 'game.zip')), (error) => error instanceof ZipError && error.reason === 'NotZip');
  for (const reason of ['NotZip', 'Damaged', 'Compressed'])
    assert.match(strings[`Error.Zip${reason}`], /\{0\}/, reason);
});
