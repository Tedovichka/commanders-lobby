// How the files of a mod lie in the player's game folder: <ZH>/CommandersOnlineData/Mods/<id>/<version>/<name>.mod.
// Zero Hour loads every *.big under its folder, in its subfolders too (BIGFileSystem::loadArchiveFilesFromDirectory), Steam's
// exe as ours: an archive kept there as .big would load over the plain game. The suffix after .big keeps *.big from
// matching it, the long name and the Windows 8.3 one (*.MOD) alike; the engine gets each archive under its own name. The
// shell of the native client keeps the archives the same way. The files beside them (mod.ini) take the suffix too: Chromium
// lets no site write a .ini into a folder of Windows (writableName). No import here but the texts (text.ts, which touches no
// browser as it loads), for node --test (tests/mod-files.test.ts).
import { f } from './text';

/** The name a file of a mod is kept under: contra-00.big as contra-00.big.mod, mod.ini as mod.ini.mod. */
export const keptName = (name: string) => name + '.mod';

// The extensions Chromium's File System Access refuses in a folder of the system, "Name is not allowed"
// (FileSystemAccessManagerImpl::IsSafePathComponent): .lnk, .scf and .url, and those its download policy
// (download_file_types.asciipb, Nov 2026) rates DANGEROUS on Windows: cfg, dll, ini, manifest, scf (.local it allows).
const REFUSED_EXTENSIONS = new Set(['lnk', 'scf', 'url', 'cfg', 'dll', 'ini', 'manifest']);
const RESERVED_NAMES = /^(con|prn|aux|nul|com[1-9]|lpt[1-9]|clock\$)(\..*)?$|^(desktop\.ini|thumbs\.db)$/i;

/**
 * Whether Chromium lets a site make a file of this name in a folder of the system, on Windows too: not empty, not . or ..,
 * no separator, no character Windows refuses, no dot or space at its end, not a reserved name of Windows, and not of an
 * extension above or a {CLSID} one.
 */
export function writableName(name: string): boolean {
  if (!name || name === '.' || name === '..' || /[\x00-\x1f\x7f"*/:<>?\\|]/.test(name) || /[. ]$/.test(name))
    return false;
  const dot = name.lastIndexOf('.');
  const extension = dot > 0 ? name.slice(dot + 1).toLowerCase() : '';
  return !REFUSED_EXTENSIONS.has(extension) && !/^\{.*\}$/.test(extension) && !RESERVED_NAMES.test(name);
}

/** The handle of a file to write, made when missing; a refusal names the file, which the browser's own message does not. */
export async function fileToWrite(folder: FolderLike, name: string): Promise<FileLike> {
  if (!writableName(name))
    throw new Error(f('Error.ModFileName', name));
  try {
    return await folder.getFileHandle(name, { create: true });
  } catch (error) {
    throw new Error(`${name}: ${error instanceof Error ? error.message : String(error)}`);
  }
}

/** An archive as Zero Hour's search of its folder would load it. */
const loadable = (name: string) => /\.big$/i.test(name);

/** What of a folder handle (File System Access) the renaming needs; tests give one of their own. */
export interface FolderLike {
  entries(): AsyncIterable<[string, EntryLike]>;
  getFileHandle(name: string, options?: { create?: boolean }): Promise<FileLike>;
  removeEntry(name: string): Promise<void>;
}
export interface EntryLike { kind: string }
export interface FileLike extends EntryLike {
  getFile(): Promise<Blob>;
  createWritable(): Promise<WritableStream<Uint8Array>>;
  /** Chromium's rename in place, where it has it: the file keeps its time, and so the hash cache its entry. */
  move?(name: string): Promise<void>;
}

/**
 * Renames every *.big in the folder and the folders under it to *.big.mod, as kept before the suffix: of any mod, any
 * version. An archive whose .big.mod is there already takes its place, as the one the old layout completed. Comes back
 * with how many it renamed.
 */
export async function hideArchives(folder: FolderLike): Promise<number> {
  let renamed = 0;
  const entries: [string, EntryLike][] = [];
  for await (const entry of folder.entries())
    entries.push(entry);
  for (const [name, entry] of entries) {
    if (entry.kind === 'directory') {
      renamed += await hideArchives(entry as unknown as FolderLike);
      continue;
    }
    if (entry.kind !== 'file' || !loadable(name))
      continue;
    const target = keptName(name);
    if (entries.some(([other]) => other === target))
      await folder.removeEntry(target);
    const file = entry as FileLike;
    if (typeof file.move === 'function') {
      try {
        await file.move(target);
        renamed++;
        continue;
      } catch {
        // A browser whose move does not reach the folders of the system copies.
      }
    }
    const writable = await (await fileToWrite(folder, target)).createWritable();
    await (await file.getFile()).stream().pipeTo(writable);
    await folder.removeEntry(name);
    renamed++;
  }
  return renamed;
}

/**
 * A file of ours that goes with the archives of a mod (the "files" of its index, make-mod-index.py): mod.ini, what the
 * engine started on the mod's folder hides, as Data/Scripts, or the archives of the game it replaces (C&C World War II).
 * Its hash is that of the archives: the SHA-256 of the SHA-256 of each 16 MiB (modStore's pieceHash).
 */
export interface ModFile { name: string; url: string; size: number; hash: string }

/**
 * Makes the files of a mod's index be in its version folder, each under its kept name (mod.ini.mod): each that is
 * missing, of another size or of other bytes is fetched (fetchFile), checked by its size and hash (hashOf, the archives'
 * hash), and written. Small files, read whole. Comes back with how many it wrote; throws when a fetched one is not what
 * the index says.
 */
export async function keepFiles(folder: FolderLike, files: ModFile[], fetchFile: (file: ModFile) => Promise<Uint8Array>,
  hashOf: (data: Uint8Array) => Promise<string>): Promise<number> {
  let written = 0;
  for (const file of files) {
    if (!/^[^/\\]+$/.test(file.name) || file.name === '.' || file.name === '..' || loadable(file.name))
      throw new Error(f('Error.ModNotModFile', file.name));
    const name = keptName(file.name);
    const kept = await folder.getFileHandle(name).then((h) => h.getFile(), () => null);
    if (kept && kept.size === file.size && (await hashOf(new Uint8Array(await kept.arrayBuffer()))) === file.hash)
      continue;
    const data = await fetchFile(file);
    if (data.byteLength !== file.size || (await hashOf(data)) !== file.hash)
      throw new Error(f('Error.ModDamaged', file.name));
    const writable = await (await fileToWrite(folder, name)).createWritable();
    const writer = writable.getWriter();
    await writer.write(data);
    await writer.close();
    written++;
  }
  return written;
}
