// How the archives of a mod lie in the game folder (src/modFiles.ts): kept as <name>.big.mod, which Zero Hour's search of
// its folder for *.big does not load, and the archives kept as .big before renamed so. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { hideArchives, keptName, writableName, type FolderLike } from '../src/modFiles.ts';

// A folder of File System Access in memory: files with their bytes and time, and folders.
class MemoryFile {
  kind = 'file';
  name: string;
  data: Uint8Array;
  time: number;
  folder: MemoryFolder;
  constructor(folder: MemoryFolder, name: string, data: Uint8Array, time: number) {
    this.folder = folder;
    this.name = name;
    this.data = data;
    this.time = time;
  }
  async getFile() {
    return new Blob([this.data]);
  }
  async createWritable() {
    const chunks: Uint8Array[] = [];
    return new WritableStream<Uint8Array>({
      write: (chunk) => {
        chunks.push(chunk);
      },
      close: () => {
        this.data = new Uint8Array(Buffer.concat(chunks));
        this.time = Date.now();
      },
    });
  }
}

/** Chromium's rename in place: the file keeps its bytes and its time. */
class MovableFile extends MemoryFile {
  async move(name: string) {
    this.folder.items.delete(this.name);
    this.name = name;
    this.folder.items.set(name, this);
  }
}

class MemoryFolder {
  kind = 'directory';
  items = new Map<string, MemoryFile | MemoryFolder>();
  movable: boolean;
  constructor(movable: boolean) {
    this.movable = movable;
  }
  async *entries(): AsyncIterable<[string, MemoryFile | MemoryFolder]> {
    for (const entry of [...this.items])
      yield entry;
  }
  /** Names refused as Chromium refuses them in a folder of Windows; none by default. */
  refuses: (name: string) => boolean = () => false;
  async getFileHandle(name: string, options?: { create?: boolean }) {
    if (this.refuses(name))
      throw new TypeError("Failed to execute 'getFileHandle' on 'FileSystemDirectoryHandle': Name is not allowed.");
    let file = this.items.get(name);
    if (!file) {
      if (!options?.create)
        throw new Error('NotFoundError: ' + name);
      file = this.add(name, '');
    }
    return file as MemoryFile;
  }
  async removeEntry(name: string) {
    if (!this.items.delete(name))
      throw new Error('NotFoundError: ' + name);
  }
  add(name: string, text: string, time = 1000): MemoryFile {
    const file = new (this.movable ? MovableFile : MemoryFile)(this, name, new TextEncoder().encode(text), time);
    this.items.set(name, file);
    return file;
  }
  folder(name: string): MemoryFolder {
    const folder = new MemoryFolder(this.movable);
    this.items.set(name, folder);
    return folder;
  }
}

const text = (file: MemoryFile | MemoryFolder | undefined) => new TextDecoder().decode((file as MemoryFile).data);

/** The mods folder of a player of v135: Contra's archives as .big, and its mod.ini. */
function oldMods(movable: boolean) {
  const mods = new MemoryFolder(movable);
  const contra = mods.folder('contra');
  const version = contra.folder('009-final-p3hf4-20261103r3');
  version.add('contra-00.big', 'zero');
  version.add('contra-01.BIG', 'one');
  version.add('mod.ini', 'Hide = Data/Scripts');
  const other = mods.folder('other').folder('v1');
  other.add('other.big', 'other');
  return { mods, version, other };
}

test('an archive is kept under a name that *.big matches neither in full nor as its 8.3 name', () => {
  assert.equal(keptName('contra-00.big'), 'contra-00.big.mod');
  // Zero Hour's search, *.big: on the long name, and on the 8.3 name, whose extension is that of the last dot.
  const kept = keptName('contra-00.big');
  assert.ok(!/\.big$/i.test(kept));
  assert.equal(kept.slice(kept.lastIndexOf('.') + 1).slice(0, 3).toUpperCase(), 'MOD');
});

test('the archives kept as .big, of every mod and version, are renamed in place, their bytes and time kept', async () => {
  const { mods, version, other } = oldMods(true);
  assert.equal(await hideArchives(mods as unknown as FolderLike), 3);
  assert.deepEqual([...version.items.keys()].sort(), ['contra-00.big.mod', 'contra-01.BIG.mod', 'mod.ini']);
  assert.deepEqual([...other.items.keys()], ['other.big.mod']);
  assert.equal(text(version.items.get('contra-00.big.mod')), 'zero');
  assert.equal((version.items.get('contra-00.big.mod') as MemoryFile).time, 1000, 'its time stays, and with it the hash cache');
  assert.equal(text(version.items.get('mod.ini')), 'Hide = Data/Scripts');
  // Nothing left to rename.
  assert.equal(await hideArchives(mods as unknown as FolderLike), 0);
});

test('without a rename in place the archives are copied under the new name, and the .big goes', async () => {
  const { mods, version } = oldMods(false);
  assert.equal(await hideArchives(mods as unknown as FolderLike), 3);
  assert.deepEqual([...version.items.keys()].sort(), ['contra-00.big.mod', 'contra-01.BIG.mod', 'mod.ini']);
  assert.equal(text(version.items.get('contra-01.BIG.mod')), 'one');
});

test('a .big beside its .big.mod takes the place of the .big.mod', async () => {
  const mods = new MemoryFolder(true);
  const version = mods.folder('contra').folder('v1');
  version.add('contra-00.big', 'whole');
  version.add('contra-00.big.mod', 'cut');
  assert.equal(await hideArchives(mods as unknown as FolderLike), 1);
  assert.deepEqual([...version.items.keys()], ['contra-00.big.mod']);
  assert.equal(text(version.items.get('contra-00.big.mod')), 'whole');
});

// The hash of make-mod-index.py, written apart here: the SHA-256 of the SHA-256 of each 16 MiB, for a file of less than one.
const pieceHashOf = async (data: Uint8Array) => {
  const { createHash } = await import('node:crypto');
  return createHash('sha256').update(createHash('sha256').update(data).digest()).digest('hex');
};

test('the files of a mod (mod.ini, kept as mod.ini.mod) are fetched once, checked by the hash of the index, and fetched again when changed', async () => {
  const { keepFiles } = await import('../src/modFiles.ts');
  const ini = new TextEncoder().encode('Hide = Data/Scripts\nHide = INIZH.big\n');
  const file = { name: 'mod.ini', url: 'v1/mod.ini', size: ini.byteLength, hash: await pieceHashOf(ini) };
  // Not the plain SHA-256 of its bytes: the index hashes it as an archive.
  const { createHash } = await import('node:crypto');
  assert.notEqual(file.hash, createHash('sha256').update(ini).digest('hex'));
  const version = new MemoryFolder(true);
  let fetched = 0;
  const fetchFile = async () => {
    fetched++;
    return ini;
  };
  assert.equal(await keepFiles(version as unknown as FolderLike, [file], fetchFile, pieceHashOf), 1);
  assert.deepEqual([...version.items.keys()], ['mod.ini.mod']);
  assert.equal(text(version.items.get('mod.ini.mod')), 'Hide = Data/Scripts\nHide = INIZH.big\n');
  // There and the same: nothing fetched.
  assert.equal(await keepFiles(version as unknown as FolderLike, [file], fetchFile, pieceHashOf), 0);
  assert.equal(fetched, 1);
  // Changed in the folder: fetched again.
  version.add('mod.ini.mod', 'Hide = Data/Scripts\n');
  assert.equal(await keepFiles(version as unknown as FolderLike, [file], fetchFile, pieceHashOf), 1);
  assert.equal(fetched, 2);
  assert.equal(text(version.items.get('mod.ini.mod')), 'Hide = Data/Scripts\nHide = INIZH.big\n');
});

test('the names the page writes into the game folder are ones Chromium lets a site write there on Windows', () => {
  // Chromium's File System Access refuses in a folder of the system the extensions its download policy rates DANGEROUS on
  // Windows (ini, cfg, dll, manifest), .lnk, .scf, .url, Windows' reserved names and a dot or space at the end: the live
  // error of 4 Nov, "getFileHandle ...: Name is not allowed.", was mod.ini.
  for (const name of ['mod.ini', 'server.cfg', 'x.dll', 'a.manifest', 'b.lnk', 'c.url', 'd.scf', 'con', 'NUL.txt', 'desktop.ini',
    'name.', 'name ', 'a:b', 'a/b', 'a\\b', '..', '', 'x.{20d04fe0-3aea-1069-a2d8-08002b30309d}'])
    assert.equal(writableName(name), false, name);
  for (const name of ['contra-00.big', 'contra-03.big', 'mod.ini', 'eod-02.big', 'cwc-01.big', '_469_CWC.big'])
    assert.equal(writableName(keptName(name)), true, keptName(name));
  assert.equal(writableName('.hashes.json'), true);
});

test('in a folder that refuses .ini as Chromium on Windows does, mod.ini is kept all the same, as mod.ini.mod', async () => {
  const { keepFiles } = await import('../src/modFiles.ts');
  const ini = new TextEncoder().encode('Hide = Data/Scripts\n');
  const file = { name: 'mod.ini', url: 'v1/mod.ini', size: ini.byteLength, hash: await pieceHashOf(ini) };
  const version = new MemoryFolder(true);
  version.refuses = (name) => /\.(ini|cfg|dll|manifest)$/i.test(name);
  assert.equal(await keepFiles(version as unknown as FolderLike, [file], async () => ini, pieceHashOf), 1);
  assert.deepEqual([...version.items.keys()], ['mod.ini.mod']);
});

test('a name the folder refuses fails with the name of the file', async () => {
  const { fileToWrite } = await import('../src/modFiles.ts');
  const folder = new MemoryFolder(true);
  folder.refuses = (name) => name === 'contra-00.big.mod';
  await assert.rejects(fileToWrite(folder as unknown as FolderLike, 'contra-00.big.mod'), /^Error: contra-00\.big\.mod: .*Name is not allowed/);
  await assert.rejects(fileToWrite(folder as unknown as FolderLike, 'mod.ini'), /^Error: mod\.ini: the browser lets no site write/);
});

test('a file of a mod that comes damaged is not kept, and no name outside the folder or of an archive is taken', async () => {
  const { keepFiles } = await import('../src/modFiles.ts');
  const ini = new TextEncoder().encode('Hide = Data/Scripts\n');
  const file = { name: 'mod.ini', url: 'v1/mod.ini', size: ini.byteLength, hash: await pieceHashOf(ini) };
  const version = new MemoryFolder(true);
  await assert.rejects(keepFiles(version as unknown as FolderLike, [file], async () => new TextEncoder().encode('Hide = Data/Script\n'), pieceHashOf), /came damaged/);
  assert.equal(version.items.has('mod.ini.mod'), false);
  for (const name of ['../mod.ini', 'a/b.ini', 'x.big', '..'])
    await assert.rejects(keepFiles(version as unknown as FolderLike, [{ ...file, name }], async () => ini, pieceHashOf), /not a file/);
});
