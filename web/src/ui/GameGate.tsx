import { Fragment, useEffect, useState, type ReactNode } from 'react';
import { loadDownloadIndex } from '../apps';
import { downloadLine } from '../download';
import { engine, keptGameHint, nativeShell, type LoadProgress } from '../engine';
import { useEngine, useSecondTick } from '../hooks';
import { nativeGateView } from '../nativeGate';
import { androidAppPath, type DownloadIndex } from '../nativeUpdate';
import { RELEASE_NAME } from '../release';
import { f, t } from '../text';
import { AppDownloads } from './AppDownloads';
import { androidBrowser, FolderButton, picksZip } from './GameFolder';
import { Mark } from './Logo';
import { Starting } from './Starting';

/** What the start loads: the game, and the archives of its patch or mod where it has some (none for Zero Hour 1.04). */
function loadingText() {
  const { index, name } = engine.game;
  return index || engine.game.mod
    ? (name === 'Community Patch' || !name ? t('Gate.LoadingGameAndPatch') : f('Gate.LoadingGameAnd', name))
    : t('Gate.LoadingGame');
}

/** A text of the table whose {0}, {1}… are elements of the page: the words come from the table, the elements stay as they are. */
function withParts(key: string, ...parts: ReactNode[]): ReactNode[] {
  return t(key).split(/\{(\d+)\}/).map((piece, i) => (i % 2 === 1 ? <Fragment key={i}>{parts[Number(piece)]}</Fragment> : piece));
}

/** The game is up, of the data of the servers: the lobby opens only then. */
export function gameUsable(state: string, dataChecksum: string) {
  const expected = engine.expectedChecksum;
  return (state === 'ready' || state === 'match') && (dataChecksum === '' || expected === '' || dataChecksum === expected);
}

/**
 * The first screen, before anything of the lobby: the folder of the game, its archives checked, and the
 * game loaded from it with the Community Patch. It stays until all of that went right, and says what
 * is wrong with each archive when something did not.
 */
/** The copy of the game in this browser is tried once a visit, before the folder is asked for. */
let storeTried = false;

export function GameGate() {
  const game = useEngine();
  const [lookingAtStore, setLookingAtStore] = useState(!storeTried);
  useEffect(() => {
    if (storeTried)
      return;
    storeTried = true;
    void engine.startFromStore().finally(() => setLookingAtStore(false));
  }, []);
  const checking = game.checking;
  const fromStore = lookingAtStore || game.startingFromStore || (game.fromStore && game.state === 'loading');
  const loading = game.state === 'loading' && !fromStore;
  const busy = !!checking || loading || fromStore;
  const expected = engine.expectedChecksum;
  const wrongData = game.state === 'ready' && game.dataChecksum !== '' && expected !== '' && game.dataChecksum !== expected;
  const problems = [
    ...game.problems,
    ...(game.folderError ? [game.folderError] : []),
    ...(game.storeError ? [game.storeError] : []),
    ...(game.state === 'crashed' ? [game.error
      ? f(picksZip ? 'Gate.GameStoppedZip' : 'Gate.GameStopped', game.error)
      : t(picksZip ? 'Gate.GameCrashedZip' : 'Gate.GameCrashed')] : []),
    ...(wrongData ? [f('Gate.WrongData', game.dataChecksum, expected)] : []),
  ];
  const percent = checking && checking.totalBytes > 0 ? (checking.bytes / checking.totalBytes) * 100 : 0;

  if (nativeShell)
    return <NativeGate problems={problems} />;
  if (androidBrowser)
    return <ApkGate />;

  // The game kept in this browser starts on the screen of the start, without the folder: the gate shows only if it fails.
  const startingKept = !game.storeError && game.state !== 'crashed'
    && ((lookingAtStore && keptGameHint()) || game.startingFromStore || (game.fromStore && game.state !== 'ready' && game.state !== 'match'));
  if (startingKept)
    return (
      <Starting text={t('Gate.StartingKept')}>
        {game.download?.stage === 'download' && <Download progress={game.download} />}
      </Starting>
    );

  return (
    <div className="login">
      <div className="column" style={{ width: 620 }}>
        <div className="brand">
          <Mark size={52} />
          <span className="label" style={{ fontSize: 28, fontWeight: 700 }}>{t('Common.ProjectName')}</span>
        </div>
        <div className="card">
          <h1 className="h2" style={{ fontSize: 34, margin: 0 }}>{t(picksZip ? 'Gate.ZipTitle' : 'Gate.FolderTitle')}</h1>
          <p className="muted" style={{ fontSize: 17 }}>{t(picksZip ? 'Gate.ZipText' : 'Gate.FolderText')}</p>

          {checking && (
            <div className="stack" style={{ gap: 8 }}>
              <span className="label">{t('Gate.CheckingFiles')}</span>
              <span>{checking.file ? f('Gate.CheckingFile', checking.file, checking.index, checking.count) : t('Gate.LookingThroughFolder')}</span>
              <div className="progress"><div style={{ width: `${percent}%` }} /></div>
            </div>
          )}
          {fromStore && (game.download?.stage === 'download' ? <Download progress={game.download} /> : (
            <div className="stack" style={{ gap: 8 }}>
              <span className="label">{t('Keep.GameInBrowser')}</span>
              <span>{lookingAtStore && !game.startingFromStore ? t('Gate.LookingKept') : t('Gate.StartingKept')}</span>
              <div className="progress unknown"><div /></div>
            </div>
          ))}
          {loading && (game.download?.stage === 'download' ? <Download progress={game.download} /> : (
            <div className="stack" style={{ gap: 8 }}>
              <span className="label">{t('Gate.StartingGame')}</span>
              {/* An engine page from before its progress says nothing of its download. */}
              <span>{game.download ? t('Loading.Launching') : loadingText()}</span>
              <div className="progress unknown"><div /></div>
            </div>
          ))}

          {problems.length > 0 && !busy && (
            <div className="stack" style={{ gap: 8, border: '1px solid var(--bad)', borderRadius: 4, padding: '14px 16px' }}>
              <span className="label" style={{ color: 'var(--bad)' }}>{t(picksZip ? 'Gate.ZipUnusable' : 'Gate.FolderUnusable')}</span>
              {problems.map((problem, i) => (
                <div key={i} className="row" style={{ gap: 10, alignItems: 'flex-start' }}>
                  <span className="dot" style={{ width: 8, height: 8, marginTop: 7, background: 'var(--bad)' }} />
                  <span>{problem}</span>
                </div>
              ))}
            </div>
          )}
          {game.unchecked.length > 0 && !busy && (
            <p className="faint">{f('Gate.Unchecked', game.unchecked.join(', '))}</p>
          )}

          <FolderButton className="btn primary" disabled={busy}
            label={t(picksZip ? (problems.length > 0 ? 'Gate.ChooseZipAgain' : 'Gate.ChooseZip') : (problems.length > 0 ? 'Gate.ChooseFolderAgain' : 'Gate.ChooseFolder'))} />
          {!busy && <AppDownloads />}
          {!busy && (picksZip ? <ZipHelp /> : <FolderHelp />)}
        </div>
      </div>
      <p className="faint footer">{f('Login.Version', RELEASE_NAME)}</p>
    </div>
  );
}

/**
 * The start of the native client: the folder of Zero Hour that the shell found, and one line with its bar while it checks
 * the game, downloads the Community Patch and the engine, and starts it (nativeGate.ts). A stop says why, in the shell's
 * words, with RETRY and another folder; a start whose events stop says so too, rather than a bar that never ends.
 */
function NativeGate({ problems }: { problems: string[] }) {
  const game = useEngine();
  const [started, setStarted] = useState(() => performance.now());
  useSecondTick();
  const view = nativeGateView({ folderError: game.folderError, error: game.nativeError || problems[0] || '', progress: game.download,
    started, now: performance.now() });
  const retry = () => {
    setStarted(performance.now());
    void engine.restart();
  };
  const choose = () => setStarted(performance.now());
  // The app for Android takes the player's zip of the game, never a folder: the system's picker of folders fails for
  // players. The Mac app takes either, the folder or its zip made without compression, which it
  // reads in place, and says so.
  const zip = nativeShell?.platform === 'android';
  const mac = nativeShell?.platform === 'macos';
  return (
    <div className="login">
      <div className="column" style={{ width: 620 }}>
        <div className="brand">
          <Mark size={52} />
          <span className="label" style={{ fontSize: 28, fontWeight: 700 }}>{t('Common.ProjectName')}</span>
        </div>
        <div className="card">
          {game.nativeFolder && <p className="faint" style={{ margin: 0 }}>{withParts('Gate.NativeFolder', <code>{game.nativeFolder}</code>)}</p>}
          {view.kind === 'progress' ? (
            <div className="stack" style={{ gap: 8 }}>
              <span style={{ fontVariantNumeric: 'tabular-nums' }}>{view.line}</span>
              {view.percent !== null ? <div className="progress"><div style={{ width: `${view.percent}%` }} /></div> : <div className="progress unknown"><div /></div>}
            </div>
          ) : (
            <>
              <div className="row" style={{ gap: 10, alignItems: 'flex-start', border: '1px solid var(--bad)', borderRadius: 4, padding: '14px 16px' }}>
                <span className="dot" style={{ width: 8, height: 8, marginTop: 7, background: 'var(--bad)', flex: 'none' }} />
                <span>{view.message}</span>
              </div>
              <div className="row" style={{ gap: 12 }} onClickCapture={choose}>
                {view.kind === 'error' && <button type="button" className="btn primary" onClick={retry}>{t('Room.GameRetry')}</button>}
                <FolderButton className={view.kind === 'error' ? 'btn secondary' : 'btn primary'}
                  label={zip ? t('Gate.ChooseZip') : mac ? t('Gate.ChooseFolderOrZip') : game.nativeFolder ? t('Gate.ChooseAnotherFolder') : t('Gate.ChooseFolder')} />
              </div>
              {/* The app reads the zip in place, as an iPhone does: made without compression, as the phones' gate says. */}
              {(zip || mac) && view.kind === 'folder' && <ZipHelp mac={mac} />}
            </>
          )}
        </div>
      </div>
      <p className="faint footer">{f('Login.Version', RELEASE_NAME)}</p>
    </div>
  );
}

/**
 * What the game downloads from the site before it starts, the Community Patch and the code of the engine: the megabytes
 * of all of it, the part done, and the time left at the speed so far, once it has run long enough to say (download.ts).
 */
function Download({ progress }: { progress: LoadProgress }) {
  const { text, percent } = downloadLine(progress, performance.now());
  return (
    <div className="stack" style={{ gap: 8 }}>
      <span className="label">{t('Gate.DownloadingGame')}</span>
      <span style={{ fontVariantNumeric: 'tabular-nums' }}>{text}</span>
      {percent !== null ? <div className="progress"><div style={{ width: `${percent}%` }} /></div> : <div className="progress unknown"><div /></div>}
    </div>
  );
}

/** Which folder, where it usually is, what the browser asks, and where to get the game. */
/**
 * How a phone or a tablet gets the game: a zip archive of the Zero Hour folder, made on a computer without compression,
 * copied to the device and picked as it is. Players unpacked it and picked the folder, which Android's Chrome cannot
 * hand to the page as a game, so the gate explains how to play on phones step by step.
 */
/** The app for Android, which an Android browser downloads (androidBrowser): the site keeps it beside the desktop apps. */
export const ANDROID_APP_PATH = '/download/android/CommandersOnline.apk';

/**
 * The gate of an Android browser: no game in the tab, the app instead. The app runs the game natively, from the files of
 * Zero Hour that it copies once into its own storage, and hosts this lobby as the desktop apps do.
 */
function ApkGate() {
  // The APK's address with its version, once the site's index names it (androidAppPath).
  const [href, setHref] = useState(ANDROID_APP_PATH);
  useEffect(() => {
    let alive = true;
    void loadDownloadIndex().then((index: DownloadIndex | null) => { if (alive) setHref(androidAppPath(index)); });
    return () => { alive = false; };
  }, []);
  return (
    <div className="login">
      <div className="column" style={{ width: 620 }}>
        <div className="brand">
          <Mark size={52} />
          <span className="label" style={{ fontSize: 28, fontWeight: 700 }}>{t('Common.ProjectName')}</span>
        </div>
        <div className="card">
          <h1 className="h2" style={{ fontSize: 34, margin: 0 }}>{t('Gate.ApkTitle')}</h1>
          <p className="muted" style={{ fontSize: 17 }}>{t('Gate.ApkText')}</p>
          <a className="btn primary" href={href} download="CommandersOnline.apk">{t('Gate.ApkDownload')}</a>
          <AppDownloads except="android" />
          <div className="folder-help">
            <span className="label">{t('Gate.ApkHowTo')}</span>
            <ol>
              <li>{t('Gate.ApkStepInstall')}</li>
              <li>{withParts('Gate.ApkStepGame', <code>INIZH.big</code>)}</li>
              <li>{t('Gate.ApkStepPlay')}</li>
            </ol>
            <span className="label">{t('Gate.NoGame')}</span>
            <p>
              {withParts('Gate.Buy',
                <a href="https://store.steampowered.com/app/2732960/" target="_blank" rel="noreferrer">{t('Gate.BuySteam')}</a>,
                <a href="https://www.ea.com/games/command-and-conquer/command-and-conquer-the-ultimate-collection" target="_blank" rel="noreferrer">{t('Gate.BuyEa')}</a>)}
            </p>
            <p className="faint small">{t('Login.Disclaimer')}</p>
          </div>
        </div>
      </div>
      <p className="faint footer">{f('Login.Version', RELEASE_NAME)}</p>
    </div>
  );
}

/** How a phone, a tablet or the app of one gets the game as a zip; on the Mac app (mac), the folder copied as it is or its zip. */
function ZipHelp({ mac = false }: { mac?: boolean }) {
  const folder = 'Command & Conquer Generals - Zero Hour';
  return (
    <div className="folder-help">
      <span className="label">{t(mac ? 'Gate.MacHowTo' : 'Gate.ZipHowTo')}</span>
      <ol>
        <li>{withParts('Gate.ZipStepFolder', <b>Command &amp; Conquer Generals Zero Hour</b>, <code>INIZH.big</code>, <code>ZH_Generals</code>)}</li>
        <li>
          {t(mac ? 'Gate.MacStepCopy' : 'Gate.ZipStepPack')}
          <ul>
            <li>{withParts('Gate.ZipPackWindows', <b>Windows</b>, <a href="https://www.7-zip.org/" target="_blank" rel="noreferrer">7{'\u2011'}Zip</a>,
              <b>zip</b>, <b>{t('Gate.ZipStore')}</b>)}</li>
            <li>{withParts('Gate.ZipPackTerminal', <b>macOS, Linux</b>, <code>zip -0 -r ZeroHour.zip &quot;{folder}&quot;</code>)}</li>
          </ul>
        </li>
        {!mac && <li>{t('Gate.ZipStepCopy')}</li>}
        <li>{mac ? withParts('Gate.MacStepChoose', <b>{t('Gate.ChooseFolderOrZip')}</b>) : withParts('Gate.ZipStepChoose', <b>{t('Gate.ChooseZip')}</b>)}</li>
      </ol>
      <span className="label">{t('Gate.NoGame')}</span>
      <p>
        {withParts('Gate.Buy',
          <a href="https://store.steampowered.com/app/2732960/" target="_blank" rel="noreferrer">{t('Gate.BuySteam')}</a>,
          <a href="https://www.ea.com/games/command-and-conquer/command-and-conquer-the-ultimate-collection" target="_blank" rel="noreferrer">{t('Gate.BuyEa')}</a>)}
      </p>
      <p className="faint small">{t('Login.Disclaimer')}</p>
    </div>
  );
}

function FolderHelp() {
  return (
    <div className="folder-help">
      <span className="label">{t('Gate.WhichFolder')}</span>
      <p>
        {withParts('Gate.WhichFolderText', <b>Command &amp; Conquer Generals Zero Hour</b>, <code>INIZH.big</code>, <code>ZH_Generals</code>)}
      </p>
      <ul>
        <li>{withParts('Gate.SteamWindowsFolder', <b>{t('Gate.SteamWindows')}</b>,
          <code>C:\Program Files (x86)\Steam\steamapps\common\Command &amp; Conquer Generals - Zero Hour</code>)}</li>
        <li>{withParts('Gate.SteamLinuxFolder', <b>{t('Gate.SteamLinux')}</b>,
          <code>~/.local/share/Steam/steamapps/common/Command &amp; Conquer Generals - Zero Hour</code>, <code>steamapps/common</code>)}</li>
        <li>{withParts('Gate.EaAppFolder', <b>{t('Gate.EaApp')}</b>, <code>C:\Program Files\EA Games</code>)}</li>
        <li>{t('Gate.SteamBrowse')}</li>
      </ul>
      <p className="faint">{t('Gate.UploadNote')}</p>
      <span className="label">{t('Gate.NoGame')}</span>
      <p>
        {withParts('Gate.Buy',
          <a href="https://store.steampowered.com/app/2732960/" target="_blank" rel="noreferrer">{t('Gate.BuySteam')}</a>,
          <a href="https://www.ea.com/games/command-and-conquer/command-and-conquer-the-ultimate-collection" target="_blank" rel="noreferrer">{t('Gate.BuyEa')}</a>)}
      </p>
      <p className="faint small">{t('Login.Disclaimer')}</p>
    </div>
  );
}
