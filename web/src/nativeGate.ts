// What the start screen of the native client says (GameGate.tsx, NativeGate): one line and a bar while the shell gets the
// game, else why it stopped and the way on. From the shell's events through engine.ts: loadprogress, crashed and the
// rejected call (nativeError), the view's folderError. No browser here, for node --test (tests/native-gate.test.ts).
import { megabytes, type LoadProgress } from './download';
import { f, t } from './text';

export interface NativeGateInput {
  /** Why the shell has no folder of Zero Hour: the way on is to choose one. */
  folderError: string;
  /** Why the game could not start, in the shell's words. */
  error: string;
  progress: LoadProgress | null;
  /** Since when this start runs, and now, on the page's clock (ms). */
  started: number;
  now: number;
  /** The name of a mod that the shell downloads, for "Downloading <name>: …". */
  modName?: string;
}

/** progress: the line and its bar (percent null while the total is not known); folder: CHOOSE THE FOLDER; error: RETRY too. */
export type NativeGateView =
  | { kind: 'progress'; line: string; percent: number | null }
  | { kind: 'folder'; message: string }
  | { kind: 'error'; message: string };

/** No event of the shell this long while it checks or downloads, and the start has stopped. */
export const STALL_MS = 20000;
/** While the engine boots no event comes until it is up. */
export const STARTING_STALL_MS = 90000;

/** What a start whose events stopped says (the tests compare with it); the view takes the text anew each time. */
export const STALLED = t('Gate.Stalled');

/** The keys of the names of the parts that the shell downloads. */
const PARTS = { patch: 'Gate.PartPatch', mod: 'Gate.PartMod', engine: 'Gate.PartEngine' } as const;

export function nativeGateView(input: NativeGateInput): NativeGateView {
  if (input.folderError)
    return { kind: 'folder', message: input.folderError };
  if (input.error)
    return { kind: 'error', message: input.error };
  const p = input.progress;
  const quiet = input.now - Math.max(p?.at ?? 0, input.started);
  if (quiet > (p?.stage === 'starting' ? STARTING_STALL_MS : STALL_MS))
    return { kind: 'error', message: t('Gate.Stalled') };
  if (p?.stage === 'starting')
    return { kind: 'progress', line: t('Gate.EngineStarting'), percent: null };
  // A download says what of it comes; one that says nothing yet is still the check before it.
  if (!p || p.stage === 'checking' || (p.bytes === 0 && p.totalBytes === 0 && !p.file))
    return { kind: 'progress', line: input.modName ? f('Gate.CheckingMod', input.modName) : t('Gate.CheckingGame'),
      percent: p && p.totalBytes > 0 ? Math.min(100, (100 * p.bytes) / p.totalBytes) : null };
  // A shell before the parts (bridge 2) names the patch or the engine in file, and a mod's archive by its own name: the
  // download of a mod's card is that mod's.
  const part = p.part ?? (input.modName ? 'mod' : /engine/i.test(p.file) ? 'engine' : 'patch');
  const count = p.fileIndex && p.files ? f('Gate.FileCount', p.fileIndex, p.files) + ' · ' : '';
  const size = p.totalBytes > 0 ? f('Common.MegabytesOf', megabytes(p.bytes), megabytes(p.totalBytes)) : p.bytes > 0 ? f('Common.Megabytes', megabytes(p.bytes)) : '';
  const what = count + size;
  const name = part === 'mod' && input.modName ? input.modName : t(PARTS[part]);
  return {
    kind: 'progress',
    line: what ? f('Gate.DownloadingPart', name, what) : f('Gate.DownloadingPartNoSize', name),
    percent: p.totalBytes > 0 ? Math.min(100, (100 * p.bytes) / p.totalBytes) : null,
  };
}
