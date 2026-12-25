// The mods for the engine, downloaded once and kept in the player's Zero Hour folder, under
// CommandersOnlineData/Mods/<id>/<version>/ as the native client keeps them, through File System Access: Chrome, Edge,
// Opera, and Brave with its flag. Browsers without it (Firefox, Safari) play no mods; the Community Patch and 1.04 play
// everywhere. The archives come from the index of the mod
// (site/mods/<id>/index.json, tools/mods/make-mod-index.py): each is checked by its size and hash, the SHA-256 of the
// SHA-256 of each 16 MiB as gameCheck.ts hashes the game, and only what is missing or changed is downloaded. A hash once
// found is kept for the same file, size and date, so that a later visit reads nothing but the list of the folder.
import type { GameInfo } from './contracts';
import { modSupportOf, type ModSupport } from './clientRule';
import { nativeShell, shellGames } from './engine';
import { fileToWrite, hideArchives, keepFiles, keptName, type FolderLike, type ModFile } from './modFiles';
import { f, t } from './text';

export interface ModArchive { name: string; url: string; size: number; hash: string }
/** files: ours that go with the archives (mod.ini), which the engine reads from the mod's folder. */
export interface ModIndex { id: string; version: string; size: number; archives: ModArchive[]; files?: ModFile[] }

/** Where a mod is kept: the player's game folder, the only place. */
/** folder: the player's game folder, written by this browser; native: where the shell of the native client keeps them. */
export type ModPlace = 'folder' | 'native';

export interface ModState {
  /**
   * unknown: not looked at yet; missing: not kept; old: an earlier version is kept; ready: this version, every archive
   * checked; permission: kept in the game folder, which the browser asks again to let the site use; checking: hashing
   * archives it found; downloading: getting them; error: why the last download did not end.
   */
  status: 'unknown' | 'missing' | 'old' | 'ready' | 'permission' | 'checking' | 'downloading' | 'error';
  place: ModPlace | null;
  /** The version kept, empty for none. */
  version: string;
  /** The bytes kept of it. */
  keptBytes: number;
  /** While it downloads: bytes so far of all, the start on performance.now(). */
  done: number;
  total: number;
  since: number;
  error: string;
}

/** Whether the folder may be written, that a click of the player answers. */
export type Preparation =
  | { ok: true; place: ModPlace }
  /** Brave without File System Access, which one setting turns on (ModGet.tsx tells how). */
  | { ok: false; reason: 'brave' }
  /** A browser without File System Access: no mods here. */
  | { ok: false; reason: 'unsupported' }
  | { ok: false; reason: 'error'; message: string };

const MODS = 'CommandersOnlineData';
const PIECE = 16 * 1024 * 1024;

interface PermissionHandle { queryPermission?(options: { mode: string }): Promise<string>; requestPermission?(options: { mode: string }): Promise<string> }
type Directory = FileSystemDirectoryHandle & PermissionHandle & { entries?(): AsyncIterable<[string, FileSystemHandle]> };
type Picker = (options: { id?: string; mode?: string; startIn?: string }) => Promise<Directory>;

/** Whether this browser can write into the player's game folder. */
export const canUseFolder = () => typeof (window as unknown as { showDirectoryPicker?: Picker }).showDirectoryPicker === 'function';
/** A browser of iOS or iPadOS, which says it is a Mac with a touch screen there: WebKit underneath, whatever its name. */
const appleTouch = () => /iPad|iPhone|iPod/.test(navigator.userAgent) || (/Macintosh/.test(navigator.userAgent) && navigator.maxTouchPoints > 1);
/**
 * Brave, which leaves File System Access off until its flag is on. Not Brave of iOS and iPadOS: WebKit has no File System
 * Access and Brave there no flags, and the lobby sent an iPad to brave://flags; it is a browser without it.
 */
export const isBrave = () => !!(navigator as unknown as { brave?: unknown }).brave && !appleTouch();

/** Where mods can be had: from the shell of the native client; here; in Brave once its setting is on; or not in this browser. */
export const modSupport = (): ModSupport => modSupportOf({ native: !!nativeShell, picker: canUseFolder(), brave: isBrave() });

// The handle of the player's game folder, kept in IndexedDB for the next visits: the one the game was picked with
// (rememberGameFolder), or the one of a first download without it. A mod goes into it once the browser lets the site
// write it: one request, not a picker. The record is the engine page's own (commanders.gameFolder of its main.js):
// database commanders-page, store handles, key gameFolder.
function database(): Promise<IDBDatabase> {
  return new Promise((resolve, reject) => {
    const request = indexedDB.open('commanders-page', 1);
    request.onupgradeneeded = () => request.result.createObjectStore('handles');
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(request.error);
  });
}

async function keptFolder(): Promise<Directory | null> {
  try {
    const db = await database();
    const kept = await new Promise<Directory | null>((resolve) => {
      const request = db.transaction('handles').objectStore('handles').get('gameFolder');
      request.onsuccess = () => resolve((request.result as Directory | undefined) ?? null);
      request.onerror = () => resolve(null);
    });
    return kept ?? (await formerFolder());
  } catch {
    return null;
  }
}

/**
 * The game folder that a page of before kept in a database of its own (commanders-mods, the first builds of the mods):
 * moved into the record of the engine page once, so that its player is not asked for the folder again.
 */
async function formerFolder(): Promise<Directory | null> {
  const names = await indexedDB.databases?.().catch(() => []) ?? [];
  if (!names.some((d) => d.name === 'commanders-mods'))
    return null;
  const folder = await new Promise<Directory | null>((resolve) => {
    const open = indexedDB.open('commanders-mods', 1);
    open.onupgradeneeded = () => open.result.createObjectStore('handles');
    open.onerror = () => resolve(null);
    open.onsuccess = () => {
      const request = open.result.transaction('handles').objectStore('handles').get('gameFolder');
      request.onsuccess = () => resolve((request.result as Directory | undefined) ?? null);
      request.onerror = () => resolve(null);
      request.transaction!.oncomplete = () => open.result.close();
    };
  });
  if (folder)
    await keepFolder(folder);
  indexedDB.deleteDatabase('commanders-mods');
  return folder;
}

/** The game folder the player picked for the game: the mods go into it, with the right to write asked when they download. */
export async function rememberGameFolder(folder: FileSystemDirectoryHandle) {
  await keepFolder(folder as Directory).catch(() => {});
}

async function keepFolder(folder: Directory | null) {
  const db = await database();
  await new Promise<void>((resolve, reject) => {
    const transaction = db.transaction('handles', 'readwrite');
    if (folder)
      transaction.objectStore('handles').put(folder, 'gameFolder');
    else
      transaction.objectStore('handles').delete('gameFolder');
    transaction.oncomplete = () => resolve();
    transaction.onerror = () => reject(transaction.error);
  });
}

const hex = (bytes: ArrayBuffer) => Array.from(new Uint8Array(bytes), (b) => b.toString(16).padStart(2, '0')).join('');

async function pieceHash(file: File): Promise<string> {
  const digests = new Uint8Array(Math.max(1, Math.ceil(file.size / PIECE)) * 32);
  let count = 0;
  for (let at = 0; at < file.size; at += PIECE) {
    digests.set(new Uint8Array(await crypto.subtle.digest('SHA-256', await file.slice(at, Math.min(file.size, at + PIECE)).arrayBuffer())), count * 32);
    count += 1;
  }
  return hex(await crypto.subtle.digest('SHA-256', digests.subarray(0, count * 32)));
}

/** The hash of bytes in memory, as pieceHash hashes a file: the files of an index (mod.ini) are hashed so too. */
const bytesHash = (data: Uint8Array) => pieceHash(new File([new Uint8Array(data)], 'file'));

const hashKey = (place: ModPlace, path: string, file: File) => `commanders.modHash:${place}:${path}|${file.size}|${file.lastModified}`;

function cachedHash(key: string): string | null {
  try {
    return window.localStorage.getItem(key);
  } catch {
    return null;
  }
}

function keepHash(key: string, hash: string) {
  try {
    window.localStorage.setItem(key, hash);
  } catch {
    // Hashed again next time.
  }
}

async function child(folder: FileSystemDirectoryHandle, name: string, create = false): Promise<FileSystemDirectoryHandle | null> {
  try {
    return await folder.getDirectoryHandle(name, { create });
  } catch {
    return null;
  }
}

async function fileIn(folder: FileSystemDirectoryHandle | null, name: string): Promise<File | null> {
  if (!folder)
    return null;
  try {
    return await (await folder.getFileHandle(name)).getFile();
  } catch {
    return null;
  }
}

async function names(folder: FileSystemDirectoryHandle): Promise<string[]> {
  const list: string[] = [];
  for await (const [name] of (folder as Directory).entries!())
    list.push(name);
  return list;
}

const EMPTY: ModState = { status: 'unknown', place: null, version: '', keptBytes: 0, done: 0, total: 0, since: 0, error: '' };

export class ModStore {
  private states = new Map<string, ModState>();
  private indexes = new Map<string, ModIndex>();
  private readonly listeners = new Set<() => void>();
  private aborts = new Map<string, AbortController>();
  private snapshot: Record<string, ModState> = {};

  get = () => this.snapshot;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  state(id: string): ModState {
    return this.states.get(id) ?? EMPTY;
  }

  private set(id: string, change: Partial<ModState>) {
    this.states.set(id, { ...this.state(id), ...change });
    this.snapshot = Object.fromEntries(this.states);
    for (const listener of this.listeners)
      listener();
  }

  /** The index of a mod, asked once a visit. */
  async index(game: GameInfo): Promise<ModIndex> {
    const kept = this.indexes.get(game.id);
    if (kept)
      return kept;
    const response = await fetch(game.index, { cache: 'no-cache' });
    if (!response.ok)
      throw new Error(f('Error.ModIndex', game.name, response.status));
    const index = (await response.json()) as ModIndex;
    this.indexes.set(game.id, index);
    return index;
  }

  /** A file of the index (mod.ini), whole, from beside the index. */
  private async fetchFile(game: GameInfo, file: ModFile, signal?: AbortSignal): Promise<Uint8Array> {
    const response = await fetch(new URL(file.url, new URL(game.index, location.href)).href, { signal, cache: 'no-store' });
    if (!response.ok)
      throw new Error(`${file.name}: ${response.status}`);
    return new Uint8Array(await response.arrayBuffer());
  }

  /** The folder of the mods in the game folder; with create, made if missing. Null without it, or without the right to use it. */
  private async root(_place: ModPlace, create: boolean): Promise<FileSystemDirectoryHandle | null> {
    if (!canUseFolder())
      return null;
    const folder = await keptFolder();
    if (!folder || (await folder.queryPermission?.({ mode: 'readwrite' })) !== 'granted')
      return null;
    const data = await child(folder, MODS, create);
    return data && child(data, 'Mods', create);
  }

  private hidden = false;

  /**
   * The archives kept as *.big before (v135), which any Zero Hour started on the game folder would load: renamed to
   * *.big.mod, of every mod and version, once a visit where the browser lets the site write the folder.
   */
  private async hideLoadable() {
    if (this.hidden)
      return;
    const root = await this.root('folder', false);
    if (!root)
      return;
    await hideArchives(root as unknown as FolderLike);
    this.hidden = true;
  }

  /** The folder of a version of a mod in a place. */
  private async versionFolder(place: ModPlace, id: string, version: string, create = false) {
    const root = await this.root(place, create);
    const mod = root && (await child(root, id, create));
    return mod && child(mod, version, create);
  }

  /** Whether every archive of the index is in the folder, of its size and hash; the hashes of new files are made once. */
  private async complete(place: ModPlace, folder: FileSystemDirectoryHandle | null, index: ModIndex, hashing: () => void): Promise<boolean> {
    if (!folder)
      return false;
    for (const archive of index.archives) {
      const file = await fileIn(folder, keptName(archive.name));
      if (!file || file.size !== archive.size)
        return false;
      const key = hashKey(place, `${index.id}/${index.version}/${archive.name}`, file);
      let hash = cachedHash(key);
      if (!hash) {
        hashing();
        hash = await pieceHash(file);
        keepHash(key, hash);
      }
      if (hash !== archive.hash)
        return false;
    }
    return true;
  }

  /** Looks for the mod in the game folder, if the site may still use it; nothing is asked. In the native client, among the shell's. */
  async look(game: GameInfo): Promise<ModState> {
    if (game.status !== 'download' || !game.index)
      return this.state(game.id);
    if (nativeShell)
      return this.lookNative(game);
    const current = this.state(game.id).status;
    if (current === 'downloading' || current === 'checking')
      return this.state(game.id);
    try {
      await this.hideLoadable();
      const index = await this.index(game);
      const hashing = () => this.set(game.id, { status: 'checking' });
      for (const place of ['folder'] as ModPlace[]) {
        const folder = await this.versionFolder(place, game.id, index.version);
        // The files of ours beside the archives (mod.ini), which a copy kept before they were downloaded lacks: fetched
        // now, a few bytes, without asking.
        if (folder && await this.complete(place, folder, index, hashing)
          && await keepFiles(folder as unknown as FolderLike, index.files ?? [], (f) => this.fetchFile(game, f), bytesHash).then(() => true, () => false)) {
          this.set(game.id, { status: 'ready', place, version: index.version, keptBytes: index.size, error: '' });
          return this.state(game.id);
        }
      }
      // Another version kept, of which the archives that did not change need no download.
      for (const place of ['folder'] as ModPlace[]) {
        const root = await this.root(place, false);
        const mod = root && (await child(root, game.id));
        // The folder of this version that a download left unfinished is no other version.
        const versions = mod ? (await names(mod)).filter((v) => v !== index.version) : [];
        if (versions.length > 0) {
          this.set(game.id, { status: 'old', place, version: versions[0], keptBytes: 0, error: '' });
          return this.state(game.id);
        }
      }
      // Kept in the game folder, whose right the browser asks for again: a click of the player gives it.
      const folder = canUseFolder() ? await keptFolder() : null;
      if (folder && (await folder.queryPermission?.({ mode: 'readwrite' })) === 'prompt') {
        this.set(game.id, { status: 'permission', place: 'folder', error: '' });
        return this.state(game.id);
      }
      this.set(game.id, { status: 'missing', place: null, version: '', keptBytes: 0 });
    } catch (error) {
      this.set(game.id, { status: 'error', error: error instanceof Error ? error.message : String(error) });
    }
    return this.state(game.id);
  }

  /** The mod among those that the shell of the native client keeps: of this version, of another, or none. */
  private async lookNative(game: GameInfo): Promise<ModState> {
    if (!shellGames || typeof nativeShell?.keptGames !== 'function' || this.state(game.id).status === 'downloading')
      return this.state(game.id);
    try {
      const index = await this.index(game);
      const kept = (await nativeShell.keptGames()).find((k) => k.id === game.id);
      this.set(game.id, { status: !kept ? 'missing' : kept.version === index.version ? 'ready' : 'old', place: kept ? 'native' : null,
        version: kept?.version ?? '', keptBytes: kept?.bytes ?? 0, error: '' });
    } catch (error) {
      this.set(game.id, { status: 'error', error: error instanceof Error ? error.message : String(error) });
    }
    return this.state(game.id);
  }

  /** The shell of the native client downloads the mod (engine.useGame): the card shows its progress meanwhile. */
  nativeDownloading(id: string, error = '') {
    this.set(id, error ? { status: 'error', error } : { status: 'downloading', place: 'native', error: '' });
  }

  /** The shell's download is over: the mod as the shell keeps it now. */
  async nativeDownloaded(game: GameInfo) {
    this.set(game.id, { status: 'unknown' });
    return this.lookNative(game);
  }

  /**
   * Within a click of the player: the game folder, asked for with the folder picker, or its right again for the folder
   * kept. Comes back with why not where the browser cannot write one: Brave without its flag, or no File System Access.
   */
  async prepare(): Promise<Preparation> {
    try {
      if (!canUseFolder())
        return { ok: false, reason: isBrave() ? 'brave' : 'unsupported' };
      // The game folder known already, as the one the game was picked with: the browser asks once to let the site write it.
      let folder = await keptFolder();
      if (folder && (await folder.queryPermission?.({ mode: 'readwrite' })) !== 'granted'
        && (await folder.requestPermission?.({ mode: 'readwrite' })) !== 'granted')
        return { ok: false, reason: 'error', message: t('Error.ModFolderDenied') };
      await this.hideLoadable();
      // None known, as when the game runs from its copy in this browser: picked once, and kept for the next downloads.
      if (!folder) {
        try {
          folder = await (window as unknown as { showDirectoryPicker: Picker }).showDirectoryPicker({ id: 'game', mode: 'readwrite' });
        } catch {
          // The player closed the picker, or the browser refused the folder: Chrome and Edge on Windows do so for all of
          // Program Files, and tell the page no more than that.
          return { ok: false, reason: 'error', message: /Windows/.test(navigator.userAgent) ? t('Error.ModProgramFiles') : '' };
        }
        if (!(await fileIn(folder, 'INIZH.big')))
          return { ok: false, reason: 'error', message: t('Error.ModNotGameFolder') };
        await keepFolder(folder);
      }
      return { ok: true, place: 'folder' };
    } catch (error) {
      return { ok: false, reason: 'error', message: error instanceof Error ? error.message : String(error) };
    }
  }

  /** Downloads what the place lacks of the mod: archives of another version kept there that did not change are copied. */
  async download(game: GameInfo, place: ModPlace): Promise<boolean> {
    if (this.state(game.id).status === 'downloading')
      return false;
    const abort = new AbortController();
    this.aborts.set(game.id, abort);
    try {
      const index = await this.index(game);
      const target = await this.versionFolder(place, game.id, index.version, true);
      if (!target)
        throw new Error(t('Error.ModFolderUnwritable'));
      const root = (await this.root(place, false))!;
      const modFolder = (await child(root, game.id))!;
      const others = (await names(modFolder)).filter((v) => v !== index.version);
      // What is there already, and what must come over the network.
      const missing: ModArchive[] = [];
      await this.hideLoadable();
      for (const archive of index.archives) {
        const file = await fileIn(target, keptName(archive.name));
        const key = (f: File) => hashKey(place, `${index.id}/${index.version}/${archive.name}`, f);
        if (file && file.size === archive.size && (cachedHash(key(file)) ?? (await pieceHash(file))) === archive.hash) {
          keepHash(key(file), archive.hash);
          continue;
        }
        missing.push(archive);
      }
      const total = missing.reduce((sum, a) => sum + a.size, 0);
      let done = 0;
      this.set(game.id, { status: 'downloading', place, done: 0, total, since: performance.now(), error: '' });
      for (const archive of missing) {
        const handle = (await fileToWrite(target as unknown as FolderLike, keptName(archive.name))) as unknown as FileSystemFileHandle;
        const writer = await handle.createWritable();
        try {
          const old = await this.unchanged(place, game.id, others, archive);
          if (old) {
            await writer.write(old);
            done += archive.size;
            this.set(game.id, { done });
          } else {
            const response = await fetch(new URL(archive.url, new URL(game.index, location.href)).href, { signal: abort.signal, cache: 'no-store' });
            if (!response.ok || !response.body)
              throw new Error(`${archive.name}: ${response.status}`);
            const reader = response.body.getReader();
            for (;;) {
              const { done: end, value } = await reader.read();
              if (end)
                break;
              await writer.write(value);
              done += value.byteLength;
              this.set(game.id, { done });
            }
          }
          await writer.close();
        } catch (error) {
          await writer.abort().catch(() => {});
          throw error;
        }
        const file = (await fileIn(target, keptName(archive.name)))!;
        const hash = await pieceHash(file);
        if (file.size !== archive.size || hash !== archive.hash)
          throw new Error(f('Error.ModDamaged', archive.name));
        keepHash(hashKey(place, `${index.id}/${index.version}/${archive.name}`, file), hash);
      }
      await keepFiles(target as unknown as FolderLike, index.files ?? [], (f) => this.fetchFile(game, f, abort.signal), bytesHash);
      // The versions before go, with the archives this one took from them.
      for (const version of others)
        await modFolder.removeEntry(version, { recursive: true }).catch(() => {});
      this.set(game.id, { status: 'ready', place, version: index.version, keptBytes: index.size, done: total, error: '' });
      return true;
    } catch (error) {
      const stopped = abort.signal.aborted;
      this.set(game.id, { status: stopped ? 'missing' : 'error', error: stopped ? '' : error instanceof Error ? error.message : String(error) });
      if (stopped)
        void this.look(game);
      return false;
    } finally {
      this.aborts.delete(game.id);
    }
  }

  /** An archive of another version kept in the place that is the same as the new one, by name, size and hash. */
  private async unchanged(place: ModPlace, id: string, versions: string[], archive: ModArchive): Promise<File | null> {
    for (const version of versions) {
      const file = await fileIn(await this.versionFolder(place, id, version), keptName(archive.name));
      if (file && file.size === archive.size) {
        const key = hashKey(place, `${id}/${version}/${archive.name}`, file);
        const hash = cachedHash(key) ?? (await pieceHash(file));
        keepHash(key, hash);
        if (hash === archive.hash)
          return file;
      }
    }
    return null;
  }

  /** Stops a download: what came of its archive goes, the archives before stay. */
  cancel(id: string) {
    this.aborts.get(id)?.abort();
  }

  /** The archives of a mod that is ready and its files (mod.ini), for the engine, under their own names (.big): not read meanwhile. */
  async files(game: GameInfo): Promise<File[]> {
    const state = this.state(game.id);
    const index = await this.index(game);
    const folder = state.place && (await this.versionFolder(state.place, game.id, index.version));
    const files: File[] = [];
    for (const archive of index.archives) {
      const file = await fileIn(folder, keptName(archive.name));
      if (!file)
        throw new Error(f('Error.ModGone', archive.name, game.name));
      files.push(new File([file], archive.name, { lastModified: file.lastModified }));
    }
    for (const kept of index.files ?? []) {
      const file = await fileIn(folder, keptName(kept.name));
      if (!file)
        throw new Error(f('Error.ModGone', kept.name, game.name));
      files.push(new File([file], kept.name, { lastModified: file.lastModified }));
    }
    return files;
  }

  /**
   * Removes the mod from the game folder, within a click of the player: the browser may ask again to let the site write
   * the folder. Comes back with why it stays, or null once it is gone.
   */
  async remove(game: GameInfo): Promise<string | null> {
    // The shell of the native client removes its own; not the mod that its engine runs.
    if (nativeShell) {
      if (typeof nativeShell.removeGame !== 'function')
        return t('Error.ModRemoveNative');
      try {
        await nativeShell.removeGame(game.id);
      } catch (error) {
        return error instanceof Error ? error.message : String(error);
      }
      this.set(game.id, { status: 'missing', place: null, version: '', keptBytes: 0, error: '' });
      return null;
    }
    const folder = await keptFolder();
    if (folder) {
      if ((await folder.queryPermission?.({ mode: 'readwrite' })) !== 'granted'
        && (await folder.requestPermission?.({ mode: 'readwrite' })) !== 'granted')
        return t('Error.ModRemoveDenied');
      const mods = await this.root('folder', false);
      try {
        await mods?.removeEntry(game.id, { recursive: true });
      } catch (error) {
        // Gone already is gone.
        if (!(error instanceof DOMException && error.name === 'NotFoundError'))
          return f('Error.ModRemove', error instanceof Error ? error.message : String(error));
      }
    }
    this.set(game.id, { status: 'missing', place: null, version: '', keptBytes: 0, error: '' });
    return null;
  }
}

export const modStore = new ModStore();
