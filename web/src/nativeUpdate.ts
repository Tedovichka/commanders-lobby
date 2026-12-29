// What the native app says of its own version (the shell's SelfUpdate.cpp): an update that waits for the next start of the
// app, or one that failed. An app of before 9 Nov 2026 (bridge 1 and 2) has no update of its own at all: it keeps its old
// shell forever while the site moves on, and only the new version from the site replaces it (old apps
// do not update themselves). The lobby says so (UpdateBanner.tsx), with the file for its system.
import { appEntry, appHref, type AppSystem } from './apps';

/** The bridge of the shell that updates itself at its start (shell SelfUpdate.cpp, BRIDGE_VERSION 3). */
export const SELF_UPDATE_BRIDGE = 3;

export interface ShellUpdate {
  /** later: a new version is in place at the next start; failed: the update did not take; old: the app cannot update. */
  status: 'later' | 'failed' | 'old';
  /** The site's version, when the shell named it. */
  version?: string;
  /** Where the new version is: the file of the site for this system. */
  url?: string;
}

/** What the shell told of an update (its update event, or commandersNative.update at the start). */
export interface ShellUpdateEvent { status?: string; version?: string; current?: string; url?: string; message?: string }

/** An app of /download/index.json: its file under /download/, its size and sha256; the Mac app also the macOS it needs at
 *  least ("26.0") and its processor ("arm64"). */
export interface DownloadEntry {
  file?: string;
  size?: number;
  sha256?: string;
  minimumMacOS?: string;
  arch?: string;
}

/** /download/index.json of the site: its version and the app of each system. The bundle for Linux is under linux-app since
 *  13 Nov 2026, which the apps of before do not read (their download of it hung at 32 MiB), and under linux before. */
export interface DownloadIndex {
  version?: string;
  windows?: DownloadEntry;
  mac?: DownloadEntry;
  'linux-app'?: DownloadEntry;
  linux?: DownloadEntry;
  android?: DownloadEntry;
}

/**
 * The address of the app for Android on the site, with its version once the index names it. The APK keeps its name from
 * one version to the next, and Cloudflare tells the browsers to keep a download 4 hours (Browser Cache TTL), so a browser
 * that had downloaded the APK of before gave it again. The start of its sha256 makes each version an
 * address of its own.
 */
export function androidAppPath(index?: DownloadIndex | null): string {
  const path = `/download/${index?.android?.file || 'android/CommandersOnline.apk'}`;
  const sha = index?.android?.sha256;
  return sha ? `${path}?v=${sha.slice(0, 8)}` : path;
}

/**
 * The file of the site for the app of a system, as its shell names it (windows, macos, linux, android): the one that
 * /download/index.json names, with the start of its sha256 as the apps of the gates have it (apps.ts). The Mac app's shell
 * says macos, and the index names its file under mac; it got the Windows exe before.
 */
export function downloadUrl(platform: string, origin: string, index?: DownloadIndex | null): string {
  // The app for Android is replaced by its new version through the system's installer, from the site's file.
  if (platform === 'android')
    return `${origin}${androidAppPath(index)}`;
  const system: AppSystem = platform === 'macos' || platform === 'mac' ? 'mac' : platform === 'linux' ? 'linux' : 'windows';
  const entry = appEntry(index, system);
  if (entry?.file)
    return `${origin}${appHref({ ...entry, file: entry.file })}`;
  // Without the index: the exe of Windows by its name, else the folder of the downloads.
  return system === 'windows' ? `${origin}/download/CommandersOnline.exe` : `${origin}/download/`;
}

/** The same commit: the shorter is the start of the other (the index has 8 digits), as the shell compares them. */
export function sameCommit(a: string, b: string): boolean {
  const n = Math.min(a.length, b.length);
  return n >= 7 && a.slice(0, n).toLowerCase() === b.slice(0, n).toLowerCase();
}

/**
 * What the lobby shows of the app's version: nothing while it is the site's. An update that waits or failed is the
 * shell's word; an app of another version than the site's with no word of an update did not update itself at its start
 * (the bundle for Linux of an app of before is under a key it does not read): it is old. So is the app for Android that names
 * no version: it names one since 28 December 2026, and the apps of before played an engine of their own without a word of it.
 */
export function shellUpdateOf(bridgeVersion: number, event: ShellUpdateEvent | null | undefined, url: string,
  shellVersion?: string, siteVersion?: string, platform?: string): ShellUpdate | null {
  if (bridgeVersion < SELF_UPDATE_BRIDGE)
    return { status: 'old', url };
  if (event?.status === 'later' || event?.status === 'failed')
    return { status: event.status, version: event.version, url: event.url || url };
  if (siteVersion && (shellVersion ? !sameCommit(shellVersion, siteVersion) : platform === 'android'))
    return { status: 'old', version: siteVersion, url };
  return null;
}
