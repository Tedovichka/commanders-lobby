// The download of the game before it starts, as the gate shows it (GameGate), from the loadprogress events of the
// engine page (engine.ts). No imports but the texts (text.ts, which touches no browser as it loads): the tests run it as
// it is.
import { decimal, f } from './text';

/**
 * The download of a launch of the engine, from its event loadprogress: bytes of totalBytes (0 when not known), the file now,
 * and since when on this page's clock; starting once all of it is in and the engine boots. The shell of the native client
 * also checks what it has (checking), and says which part it gets (part) and its archive fileIndex of files; at is when
 * the last event came.
 */
export interface LoadProgress {
  stage: 'checking' | 'download' | 'starting';
  bytes: number;
  totalBytes: number;
  file: string;
  since: number;
  part?: 'patch' | 'mod' | 'engine';
  fileIndex?: number;
  files?: number;
  at?: number;
}

/** The download after an event loadprogress (detail) at now: a launch that starts again downloads from its start, and its time with it. */
export function nextDownload(last: LoadProgress | null, detail: Partial<LoadProgress> | undefined, now: number): LoadProgress {
  const fresh = !last || last.stage === 'starting' || (detail?.bytes ?? 0) < last.bytes;
  return { stage: detail?.stage === 'starting' ? 'starting' : detail?.stage === 'checking' ? 'checking' : 'download', bytes: detail?.bytes ?? 0,
    totalBytes: detail?.totalBytes ?? 0, file: detail?.file ?? '', since: fresh || !last ? now : last.since,
    ...(detail?.part ? { part: detail.part } : {}), ...(detail?.fileIndex ? { fileIndex: detail.fileIndex } : {}),
    ...(detail?.files ? { files: detail.files } : {}), at: now };
}

export const megabytes = (bytes: number) => decimal(bytes / 1048576);

/** About how long, in words: "about 40 s", "about 2 min 10 s". */
export function duration(seconds: number) {
  const s = Math.max(1, Math.round(seconds));
  if (s < 60)
    return f('Gate.AboutSeconds', s);
  return s % 60 ? f('Gate.AboutMinutesSeconds', Math.floor(s / 60), s % 60) : f('Gate.AboutMinutes', Math.floor(s / 60));
}

/**
 * What the gate says of a download at now: the megabytes of all of it, the part done, and the time left at the speed so
 * far once it has run 2 s; percent for the bar, null while the total is not known.
 */
export function downloadLine(progress: LoadProgress, now: number): { text: string; percent: number | null } {
  const { bytes, totalBytes, since } = progress;
  if (totalBytes <= 0)
    return { text: f('Common.Megabytes', megabytes(bytes)), percent: null };
  const seconds = (now - since) / 1000;
  const rate = seconds > 0 ? bytes / seconds : 0;
  const percent = Math.min(100, (bytes / totalBytes) * 100);
  const done = megabytes(bytes);
  const all = megabytes(totalBytes);
  const text = seconds >= 2 && rate > 0 ? f('Gate.DownloadProgressLeft', done, all, Math.floor(percent), duration((totalBytes - bytes) / rate))
    : f('Gate.DownloadProgress', done, all, Math.floor(percent));
  return { text, percent };
}
