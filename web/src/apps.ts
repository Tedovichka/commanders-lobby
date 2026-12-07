// The apps of the site, which any device may download (every option is offered, so that even
// a PC can download the APK, and the game plays anywhere): the apps for Windows, macOS, Linux and Android, as
// /download/index.json of the kit names them, the app of the device first. iPhone, iPad and a computer without an app of
// its own play in the browser. Each address has the start of its file's sha256, so that no cache gives the file of
// before (androidAppPath of nativeUpdate.ts).
import type { DownloadEntry, DownloadIndex } from './nativeUpdate';

export type AppSystem = 'windows' | 'mac' | 'linux' | 'android';

/** The order of the apps after the device's own. */
export const APP_SYSTEMS: AppSystem[] = ['windows', 'mac', 'linux', 'android'];

/** The names of the systems, which no language translates. */
export const SYSTEM_NAMES: Record<AppSystem, string> = { windows: 'Windows', mac: 'macOS', linux: 'Linux', android: 'Android' };

export interface SiteApp {
  system: AppSystem;
  href: string;
  /** Bytes, 0 when the index does not say. */
  size: number;
  /** The macOS it needs at least, as "26.0" (the Mac app only). */
  minimumMacOS?: string;
}

/** The entry of a system in the index. The bundle for Linux is under linux-app since 13 Nov 2026, under linux in a kit of before. */
export function appEntry(index: DownloadIndex | null | undefined, system: AppSystem): DownloadEntry | undefined {
  if (!index)
    return undefined;
  return system === 'linux' ? index['linux-app'] ?? index.linux : index[system];
}

/** The address of a file of the index, with the start of its sha256 once the index has it. */
export function appHref(entry: DownloadEntry & { file: string }): string {
  const path = `/download/${entry.file.split('/').map(encodeURIComponent).join('/')}`;
  return entry.sha256 ? `${path}?v=${entry.sha256.slice(0, 8)}` : path;
}

/** The apps the site has, the device's own first, the others in the order of APP_SYSTEMS. */
export function siteApps(index: DownloadIndex | null | undefined, own?: AppSystem | 'ios' | null): SiteApp[] {
  const first = APP_SYSTEMS.find((system) => system === own);
  const systems = first ? [first, ...APP_SYSTEMS.filter((system) => system !== first)] : APP_SYSTEMS;
  return systems.flatMap((system) => {
    const entry = appEntry(index, system);
    if (!entry?.file)
      return [];
    const app: SiteApp = { system, href: appHref({ ...entry, file: entry.file }), size: entry.size ?? 0 };
    if (system === 'mac')
      app.minimumMacOS = entry.minimumMacOS ?? '26.0';
    return [app];
  });
}

/** "26.0" as macOS names it to its players: 26. */
export function macOSVersion(minimum: string | undefined): string {
  return (minimum ?? '26.0').replace(/\.0$/, '');
}

/**
 * The system of a device by what its browser says: the app it runs, 'ios' for an iPhone or an iPad (iPadOS says it is a
 * Mac with a touch screen), null for one without an app (ChromeOS). Chrome on an Android tablet shows the desktop site
 * and says Linux, with a touch screen as its main pointer (GameFolder.tsx).
 */
export function deviceSystem(userAgent: string, platform = '', touchPoints = 0, coarsePointer = false): AppSystem | 'ios' | null {
  if (/Android/.test(userAgent) || platform === 'Android')
    return 'android';
  if (/iPad|iPhone|iPod/.test(userAgent) || (/Macintosh/.test(userAgent) && touchPoints > 1))
    return 'ios';
  if (/CrOS/.test(userAgent) || platform === 'Chrome OS')
    return null;
  if (/Linux/.test(userAgent) && touchPoints > 1 && coarsePointer)
    return 'android';
  if (/Macintosh|Mac OS X/.test(userAgent) || platform === 'macOS')
    return 'mac';
  if (/Windows/.test(userAgent) || platform === 'Windows')
    return 'windows';
  if (/Linux|X11/.test(userAgent) || platform === 'Linux')
    return 'linux';
  return null;
}

/** The system of this device (deviceSystem), null outside a browser. */
export function thisDevice(): AppSystem | 'ios' | null {
  if (typeof navigator === 'undefined' || typeof window === 'undefined')
    return null;
  const platform = (navigator as Navigator & { userAgentData?: { platform?: string } }).userAgentData?.platform ?? '';
  const coarse = typeof window.matchMedia === 'function' && window.matchMedia('(pointer: coarse)').matches;
  return deviceSystem(navigator.userAgent, platform, navigator.maxTouchPoints ?? 0, coarse);
}

let index: Promise<DownloadIndex | null> | null = null;

/** /download/index.json of the site, asked for once a visit; null when there is none. */
export function loadDownloadIndex(): Promise<DownloadIndex | null> {
  index ??= fetch('/download/index.json', { cache: 'no-store' })
    .then((response) => (response.ok ? response.json() as Promise<DownloadIndex> : null))
    .catch(() => null);
  return index;
}
