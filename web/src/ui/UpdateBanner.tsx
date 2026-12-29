import { useEffect, useState } from 'react';
import { nativeShell } from '../engine';
import { useEngine } from '../hooks';
import { downloadUrl, shellUpdateOf, type DownloadIndex, type ShellUpdate, type ShellUpdateEvent } from '../nativeUpdate';
import { t } from '../text';

// The version of the native app (nativeUpdate.ts): an app too old to update itself, an update that waits for the next
// start, or one that failed. Out of a match, at the bottom of the lobby, until the app is up to date. The app for Android
// downloads nothing itself: its link opens a new window, which its shell gives to the system's browser.

/** What the shell tells of its update now, and at each event of it. */
function useShellUpdate(): ShellUpdate | null {
  const [update, setUpdate] = useState<ShellUpdate | null>(null);
  useEffect(() => {
    const shell = nativeShell;
    if (!shell)
      return;
    let index: DownloadIndex | null = null;
    let event = (shell as unknown as { update?: ShellUpdateEvent }).update ?? null;
    const shellVersion = (shell as unknown as { shellVersion?: string }).shellVersion;
    const show = () => setUpdate(shellUpdateOf(shell.bridgeVersion, event, downloadUrl(shell.platform, location.origin, index), shellVersion,
      index?.version, shell.platform));
    show();
    // The site's version, and the bundle for Linux, whose name has the version: the site's index names them.
    void fetch('/download/index.json', { cache: 'no-store' }).then((response) => response.ok ? response.json() : null).then((value) => {
      index = value;
      show();
    }).catch(() => undefined);
    const onUpdate = (e: Event) => {
      event = (e as CustomEvent).detail as ShellUpdateEvent;
      show();
    };
    shell.addEventListener('update', onUpdate);
    return () => shell.removeEventListener('update', onUpdate);
  }, []);
  return update;
}

export function UpdateBanner() {
  const update = useShellUpdate();
  const game = useEngine();
  if (!update || game.state === 'match')
    return null;
  const text = update.status === 'old' ? t('Update.Old') : update.status === 'later' ? t('Update.Later') : t('Update.Failed');
  return (
    <div className="update-banner" role="status">
      <span>{text}</span>
      {update.status === 'later' && nativeShell?.quit
        ? <button className="btn primary" onClick={() => void nativeShell?.quit?.()}>{t('Update.Close')}</button>
        : update.url && <a className="btn primary" href={update.url} download
          target={nativeShell?.platform === 'android' ? '_blank' : undefined} rel="noreferrer">{t('Update.Download')}</a>}
    </div>
  );
}
