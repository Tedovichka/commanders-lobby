import { useState, useSyncExternalStore } from 'react';
import type { GameInfo } from '../contracts';
import { modNoteOf } from '../clientRule';
import { engine, nativeShell } from '../engine';
import { nativeGateView } from '../nativeGate';
import { gameOf, gameSync, runsHere, sizeText } from '../games';
import { useEngine, useWatch } from '../hooks';
import { lobby } from '../lobby';
import { modStore, modSupport, type ModState } from '../modStore';
import { f, locale, t } from '../text';

// Getting a mod, from whichever click wants it: DOWNLOAD AND PLAY on its card, DOWNLOAD … AND JOIN on a room, CREATE of a
// new room of it, DOWNLOAD in a room whose mod this browser lacks. The game folder is asked for within the click; then the
// room is joined or made, and the download goes on while the room holds the seat. Brave gets the steps of its one setting
// instead; a browser without File System Access gets no mods at all (the buttons are off, ModUnavailable says why).

export const useMods = () => useSyncExternalStore(modStore.subscribe, modStore.get);

/** The address of the setting of Brave, which a page cannot open: the player copies it. */
export const BRAVE_FLAG = 'brave://flags/#file-system-access-api';

/** The pop-up of Brave's setting: open, or closed. What the click wanted goes on once the setting is on. */
let braveHelp: { game: GameInfo; then?: () => Promise<unknown> } | null = null;
const helpListeners = new Set<() => void>();
const setBraveHelp = (next: typeof braveHelp) => {
  braveHelp = next;
  for (const listener of helpListeners)
    listener();
};
const useBraveHelp = () => useSyncExternalStore((l) => { helpListeners.add(l); return () => helpListeners.delete(l); }, () => braveHelp);

/** Opens the steps of Brave's setting, as from the MODS card. */
export const showBraveHelp = (game: GameInfo) => setBraveHelp({ game });

/**
 * Gets the mod, then does what the click was for (join, create). Must be called within the click. In the native client
 * the shell gets it (engine.useGame, with its progress), never this browser's download or a folder picker.
 */
export async function getMod(game: GameInfo, then?: () => Promise<unknown>): Promise<boolean> {
  if (nativeShell) {
    if (then && (await lobby.run(then)) === undefined)
      return false;
    if (then)
      return true;   // A room's game comes through the room (games.ts): the shell downloads it there.
    modStore.nativeDownloading(game.id);
    try {
      await engine.useGame(game);
    } catch (error) {
      const message = error instanceof Error ? error.message : String(error);
      modStore.nativeDownloading(game.id, message);
      lobby.showNotice(f('Mods.GetFailed', game.name, message));
      await modStore.nativeDownloaded(game);
      return false;
    }
    await modStore.nativeDownloaded(game);
    return true;
  }
  const prepared = await modStore.prepare();
  if (!prepared.ok) {
    if (prepared.reason === 'brave')
      setBraveHelp({ game, then });
    else if (prepared.reason === 'unsupported')
      lobby.showNotice(t('Mods.Unsupported'));
    else if (prepared.message)
      lobby.showNotice(prepared.message);
    return false;
  }
  if (then && (await lobby.run(then)) === undefined)
    return false;
  void modStore.download(game, prepared.place).then((done) => {
    const state = modStore.state(game.id);
    if (!done && state.error)
      lobby.showNotice(f('Mods.GetFailed', game.name, state.error));
  });
  return true;
}

/** How to turn on File System Access in Brave, step by step, in the words of its own page of flags. */
export function BraveHelpDialog() {
  const help = useBraveHelp();
  const [copied, setCopied] = useState(false);
  const [stillOff, setStillOff] = useState(false);
  if (!help)
    return null;
  const close = () => {
    setBraveHelp(null);
    setCopied(false);
    setStillOff(false);
  };
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(BRAVE_FLAG);
      setCopied(true);
    } catch {
      // The address is selectable on the pop-up itself.
    }
  };
  // After the relaunch Brave has the folder picker; the check is a click, which the picker needs.
  const check = () => {
    if (modSupport() !== 'yes') {
      setStillOff(true);
      return;
    }
    const { game, then } = help;
    close();
    void getMod(game, then);
  };
  return (
    <div className="overlay">
      <div className="card stack" style={{ width: 660, maxWidth: '100%', padding: 32, gap: 16, borderColor: 'var(--accent)' }} role="dialog" aria-label={t('Mods.BraveTitle')}>
        <span className="label" style={{ fontSize: 16 }}>{help.game.name.toUpperCase()} · {sizeText(help.game.size)}</span>
        <span className="h3" style={{ fontSize: 22 }}>{t('Mods.BraveTitle')}</span>
        <span className="muted">{t('Mods.BraveWhy')}</span>
        <ol className="steps">
          <li>
            {t('Mods.BraveStep1')}
            <div className="row" style={{ gap: 10, marginTop: 8, flexWrap: 'wrap' }}>
              <code className="mod-code grow">{BRAVE_FLAG}</code>
              <button className="btn secondary small" onClick={() => void copy()}>{copied ? t('Mods.Copied') : t('Mods.CopyAddress')}</button>
            </div>
          </li>
          <li>{t('Mods.BraveStep2')}</li>
          <li>{t('Mods.BraveStep3')}</li>
          <li>{t('Mods.BraveStep4')}</li>
        </ol>
        {stillOff && <span className="settings-note" style={{ color: 'var(--bad)', fontSize: 14 }}>{t('Mods.BraveStillOff')}</span>}
        <div className="row" style={{ gap: 12, flexWrap: 'wrap' }}>
          <button className="btn primary" style={{ height: 50 }} onClick={check}>{t('Mods.CheckAgain')}</button>
          <button className="btn secondary" style={{ height: 50 }} data-pad-back onClick={close}>{t('Common.Close')}</button>
        </div>
      </div>
    </div>
  );
}

/**
 * Why a game cannot be had here, on the card of a mod, in a room of one and in NEW LOBBY: the native client runs the
 * Community Patch alone with an older shell; a browser without File System Access gets no mods; with Brave, the way to its setting.
 */
export function ModUnavailable({ game }: { game: GameInfo }) {
  const note = modNoteOf(modSupport(), runsHere(game), !!game.enginePath);
  if (!note)
    return null;
  const text = note === 'old-shell' ? f('Games.NativePatchOnly', game.name) : note === 'browser-only' ? f('Mods.BrowserOnlyGame', game.name)
    : note === 'brave' ? t('Mods.BraveNote') : t('Mods.Unsupported');
  return (
    <div className="note-box">
      <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true" style={{ flex: 'none', marginTop: 1 }}>
        <circle cx="10" cy="10" r="7.5" fill="none" stroke="var(--accent)" strokeWidth="1.6" /><path d="M10 6 V11 M10 13.5 V14" stroke="var(--accent)" strokeWidth="1.8" />
      </svg>
      <div className="stack" style={{ gap: 8, minWidth: 0 }}>
        <span>{text}</span>
        {note === 'brave' && (
          <button className="btn link" style={{ alignSelf: 'flex-start', fontSize: 14 }} onClick={() => showBraveHelp(game)}>{t('Mods.BraveHow')}</button>
        )}
      </div>
    </div>
  );
}

const megabytes = (bytes: number) => Math.round(bytes / 1e6).toLocaleString(locale());

/** "742 of 1,730 MB · 43% · about 1 min 40 s left" */
export function progressText(state: ModState): string {
  const percent = Math.floor((100 * state.done) / Math.max(1, state.total));
  const seconds = (performance.now() - state.since) / 1000;
  const rate = seconds > 2 ? state.done / seconds : 0;
  const left = rate > 0 ? Math.round((state.total - state.done) / rate) : -1;
  const eta = left < 0 ? '' : left >= 60 ? f('Mods.DownloadLeftMinutes', Math.floor(left / 60), left % 60) : f('Mods.DownloadLeftSeconds', left);
  return f('Mods.DownloadProgress', megabytes(state.done), megabytes(state.total), percent) + eta;
}

/** Where a kept mod is, in words. */
export function placeText(state: ModState): string {
  return state.place === 'native' ? t('Mods.OnComputer') : t('Mods.InFolder');
}

/** The shell of the native client downloading a mod, as it reports it (loadprogress through engine.ts). */
export function NativeModProgress({ game }: { game: GameInfo }) {
  const engineView = useEngine();
  const now = performance.now();
  const view = nativeGateView({ folderError: '', error: '', progress: engineView.download, started: now, now, modName: game.name });
  const line = view.kind === 'progress' ? view.line : '';
  const percent = view.kind === 'progress' ? view.percent : null;
  return (
    <div className="stack" style={{ gap: 10 }}>
      <span className="label ellipsis">{f('Mods.DownloadingTag', game.tag.toUpperCase())}</span>
      <span className="ellipsis" style={{ fontVariantNumeric: 'tabular-nums' }}>{line}</span>
      {percent !== null ? <div className="progress"><div style={{ width: `${percent}%` }} /></div> : <div className="progress unknown"><div /></div>}
    </div>
  );
}

/** The download of a mod as it goes: its bytes, its bar, CANCEL. */
export function ModProgress({ game, state, onCancel }: { game: GameInfo; state: ModState; onCancel?: () => void }) {
  const percent = (100 * state.done) / Math.max(1, state.total);
  return (
    <div className="stack" style={{ gap: 10 }}>
      <span className="label ellipsis">{f('Mods.DownloadingTag', game.tag.toUpperCase())}</span>
      <span className="ellipsis" style={{ fontVariantNumeric: 'tabular-nums' }}>{progressText(state)}</span>
      <div className="progress" role="progressbar" aria-valuenow={Math.floor(percent)} aria-valuemin={0} aria-valuemax={100}><div style={{ width: `${percent}%` }} /></div>
      <button className="btn secondary" style={{ width: '100%' }} onClick={() => { modStore.cancel(game.id); onCancel?.(); }}>{t('Common.Cancel').toLocaleUpperCase(locale())}</button>
    </div>
  );
}

/**
 * Removes a kept mod from the game folder, within the click of the player; the engine that runs it goes back to the
 * default game first. Comes back with whether it went; why not shows above the page.
 */
export async function removeMod(game: GameInfo): Promise<boolean> {
  if (engine.game.id === game.id) {
    const fallback = lobby.get().games.find((g) => g.isDefault);
    if (fallback)
      await engine.useGame(fallback).catch(() => {});
  }
  const why = await modStore.remove(game);
  if (why)
    lobby.showNotice(why);
  return !why;
}

/** Lets the site use the game folder again, where the browser asks for it on a new visit. */
export async function allowFolder(game: GameInfo) {
  const prepared = await modStore.prepare();
  if (!prepared.ok && prepared.reason === 'error' && prepared.message)
    lobby.showNotice(prepared.message);
  await modStore.look(game);
}

/**
 * A match chosen to WATCH while its game comes (games.ts, the watch of GameSync): the download of its mod, as for a room
 * of it, or the engine as it loads that game; CANCEL gives up. Over every page, until the engine runs the game.
 */
export function WatchCard() {
  const watch = useWatch();
  const engineView = useEngine();
  useMods();
  if (!watch)
    return null;
  const game = gameOf(watch.game);
  const mod = modStore.state(game.id);
  const loading = engineView.download && engineView.download.totalBytes > 0 ? (100 * engineView.download.bytes) / engineView.download.totalBytes : 0;
  return (
    <div className="overlay" style={{ background: 'transparent', pointerEvents: 'none' }}>
      <div className="card stack" style={{ width: 520, maxWidth: '100%', padding: '28px 32px', gap: 14, borderColor: 'var(--accent)', pointerEvents: 'auto' }}>
        <span className="label" style={{ fontSize: 16 }}>{t('Games.WatchGetting')}</span>
        <span className="h3 ellipsis" style={{ fontSize: 22 }}>{game.name}</span>
        {mod.status === 'downloading' && !nativeShell ? <ModProgress game={game} state={mod} onCancel={() => gameSync.cancelWatch()} /> : (
          <>
            <div className="progress"><div style={{ width: `${Math.max(3, loading)}%` }} /></div>
            <button className="btn secondary" style={{ width: '100%' }} onClick={() => gameSync.cancelWatch()}>{t('Common.Cancel').toLocaleUpperCase(locale())}</button>
          </>
        )}
      </div>
    </div>
  );
}
