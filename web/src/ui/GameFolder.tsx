import { useEffect, useRef } from 'react';
import { engine, nativeShell } from '../engine';
import { inputEntries, type FolderEntry } from '../gameCheck';
import { canUseFolder, rememberGameFolder } from '../modStore';

// The folders that the engine page leaves out of a picked folder (SKIPPED_FOLDERS of its main.js), and the mods that
// the page keeps in the game folder: none of them is the game, and listing them would only take time.
const SKIPPED = /^(movies|mss|manuals|redistinstallers|_commonredist|steamapps|support|__installer|commandersonlinedata)$/i;

/** The files of a folder that File System Access gave, with their paths in it, four levels deep as the engine page lists them. */
async function listFolder(folder: FileSystemDirectoryHandle, prefix = '', depth = 0, out: FolderEntry[] = []): Promise<FolderEntry[]> {
  for await (const [name, entry] of (folder as FileSystemDirectoryHandle & { entries(): AsyncIterable<[string, FileSystemHandle]> }).entries()) {
    if (entry.kind === 'directory') {
      if (depth < 4 && !SKIPPED.test(name))
        await listFolder(entry as FileSystemDirectoryHandle, prefix + name + '/', depth + 1, out);
    } else {
      out.push({ path: prefix + name, file: await (entry as FileSystemFileHandle).getFile() });
    }
  }
  return out;
}

// Phones and tablets take the game as a zip archive of its folder, made without compression: iPhone and iPad pick no
// folders, and on Android a folder came to a start that never ended, so the gate asks for the archive
// there as well. iPadOS tells the page it is a Mac, but one with a touch screen. Chrome on an Android tablet shows the
// desktop site by default (and on a phone when asked), and its user agent then says Linux: a browser of Linux (not
// ChromeOS) whose main pointer is a touch screen is such a one. Chrome 145 on Android has File System Access as the
// desktop's has, so that tells nothing. The gate asked a tablet for a folder, whose start never ended.
const userAgent = navigator.userAgent;
const uaPlatform = (navigator as Navigator & { userAgentData?: { platform?: string } }).userAgentData?.platform ?? '';
const touchFirst = navigator.maxTouchPoints > 1 && typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches;
const androidAsDesktop = /Linux/.test(userAgent) && !/CrOS/.test(userAgent) && touchFirst;
export const picksZip = /iPad|iPhone|iPod|Android/.test(userAgent) || uaPlatform === 'Android'
  || (/Macintosh/.test(userAgent) && navigator.maxTouchPoints > 1) || androidAsDesktop;
/**
 * Android in a browser: the game runs in the app for Android there, not in a tab, and the gate
 * offers the app instead of the zip (GameGate.tsx). The app's own WebView has the native shell (engine.ts nativeShell).
 */
export const androidBrowser = /Android/.test(userAgent) || uaPlatform === 'Android' || androidAsDesktop;
/**
 * Chrome and Edge on Windows refuse File System Access to Program Files and everything in it, where Steam and the EA app
 * install the game, and tell the page only that the picker closed. The file input of a folder takes it from there.
 */
const folderRefused = /Windows/.test(userAgent) || uaPlatform === 'Windows';

/** The one zip archive among the files of a picked folder that is not the game's (no INIZH.big), as Downloads of a phone, or null. */
function onlyZip(entries: FolderEntry[]): File | null {
  if (entries.some((e) => /(^|\/)inizh\.big$/i.test(e.path)))
    return null;
  const zips = entries.filter((e) => /\.zip$/i.test(e.path));
  return zips.length === 1 ? zips[0].file : null;
}

/**
 * The button that picks the folder of the game, as Folder… of the desktop client, and gives it to the engine. Where the
 * browser has File System Access it picks the folder with it and keeps its handle: mods go into that folder later with one
 * request to write it, and no second picker. Elsewhere, on Windows, and after a picker that gave no folder, which may have
 * refused it (~/Library of macOS), a file input of a folder.
 */
export function FolderButton({ className, label, disabled = false }: { className: string; label: string; disabled?: boolean }) {
  const input = useRef<HTMLInputElement>(null);
  const closed = useRef(false);
  useEffect(() => {
    if (!picksZip)
      input.current?.setAttribute('webkitdirectory', '');
  }, []);
  async function pick() {
    if (picksZip || folderRefused || closed.current || !canUseFolder()) {
      input.current?.click();
      return;
    }
    let folder: FileSystemDirectoryHandle;
    try {
      folder = await (window as unknown as { showDirectoryPicker(options: { id: string; mode: string }): Promise<FileSystemDirectoryHandle> })
        .showDirectoryPicker({ id: 'game', mode: 'read' });
    } catch {
      closed.current = true;   // The player closed the picker, or the browser refused the folder: the page cannot tell.
      return;
    }
    const entries = await listFolder(folder);
    // A folder with the archive of the game in it and not the game: the archive.
    const zip = onlyZip(entries);
    if (zip) {
      await engine.useZip(zip);
      return;
    }
    // Kept only for a folder of the game: the mods go next to its INIZH.big.
    if (entries.some((e) => e.path.toLowerCase() === 'inizh.big'))
      await rememberGameFolder(folder);
    await engine.useFolder(entries);
  }
  // The native client asks the system's folder dialog of the shell.
  if (nativeShell)
    return <button type="button" className={className} disabled={disabled} onClick={() => void engine.chooseNativeFolder()}>{label}</button>;
  return (
    <>
      <button type="button" className={className} disabled={disabled} onClick={() => void pick()}>{label}</button>
      <input ref={input} type="file" multiple={!picksZip} accept={picksZip ? '.zip,application/zip' : undefined} hidden onChange={(e) => {
        const files = Array.from(e.target.files ?? []);
        e.target.value = '';
        // On a phone the one file picked is the archive, or useZip says that it is none. A folder with the archive of
        // the game in it and not the game gives the archive.
        const entries = inputEntries(files);
        const zip = files.length === 1 && (picksZip || /\.zip$/i.test(files[0].name)) ? files[0] : onlyZip(entries);
        if (zip)
          void engine.useZip(zip);
        else if (files.length > 0)
          void engine.useFolder(entries);
      }} />
    </>
  );
}
