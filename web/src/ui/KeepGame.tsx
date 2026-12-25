import { useState } from 'react';
import { engine, nativeShell } from '../engine';
import { sizeText } from '../games';
import { useEngine, useLobby } from '../hooks';
import { decimal, f, t } from '../text';
import { placeText, removeMod, useMods } from './ModGet';

// The copy of the game in this browser: the engine page keeps the files of the folder in the private file
// system of the site, and the next visit starts from them without a folder. Offered once the game runs from
// a folder, and in the settings, where it can also be removed.

const DISMISSED_KEY = 'commanders.keepGame.dismissed';

const gigabytes = (bytes: number) => f('Keep.Gigabytes', decimal(bytes / 1073741824));

function dismissed(): boolean {
  try {
    return window.localStorage.getItem(DISMISSED_KEY) === '1';
  } catch {
    return false;
  }
}

/** The bar of keeping the game, while the engine page copies it. */
function StoreBar() {
  const game = useEngine();
  const storing = game.storing!;
  const percent = storing.totalBytes > 0 ? (100 * storing.bytes) / storing.totalBytes : 0;
  return (
    <div className="stack grow" style={{ gap: 6 }}>
      <span>{storing.totalBytes > 0 ? f('Keep.KeepingProgress', gigabytes(storing.bytes), gigabytes(storing.totalBytes)) : t('Keep.Keeping')}</span>
      <div className="progress"><div style={{ width: `${percent}%` }} /></div>
    </div>
  );
}

/** Offers to keep the game in this browser, once it runs from a folder of this visit; not in a room, whose page needs its height. */
export function KeepGameBanner({ inRoom }: { inRoom: boolean }) {
  const game = useEngine();
  const [hidden, setHidden] = useState(dismissed);
  // KEEP IT was pressed in this visit: what came of it shows until OK.
  const [tried, setTried] = useState(false);
  if (game.storing)
    return <div className="banner-note row" style={{ gap: 16 }}><StoreBar /></div>;
  if (tried && game.stored)
    return (
      <div className="banner-note row" style={{ gap: 16 }}>
        <span className="grow">
          {t('Keep.Kept')}
          {!game.stored.persisted && t('Keep.MayRemove')}
        </span>
        <button className="btn secondary" style={{ height: 40 }} onClick={() => setTried(false)}>{t('Common.Ok')}</button>
      </div>
    );
  // A copy that failed says why, instead of offering the same again.
  if (tried && game.storeError)
    return (
      <div className="banner-note row" style={{ gap: 16 }}>
        <span className="grow">{game.storeError}</span>
        <button className="btn secondary" style={{ height: 40 }} onClick={() => { setTried(false); setHidden(true); }}>{t('Common.Ok')}</button>
      </div>
    );
  if (hidden || game.state !== 'ready' || game.fromStore || game.stored || !engine.canStore)
    return game.storeError && !hidden ? <div className="banner-note">{game.storeError}</div> : null;
  if (inRoom)
    return null;
  const later = () => {
    try {
      window.localStorage.setItem(DISMISSED_KEY, '1');
    } catch {
      // Asked again next visit.
    }
    setHidden(true);
  };
  return (
    <div className="banner-note row" style={{ gap: 16 }}>
      <span className="grow">{t('Keep.Offer')}</span>
      <button className="btn primary" style={{ height: 40 }} onClick={() => { setTried(true); void engine.keepInBrowser(); }}>{t('Keep.KeepIt')}</button>
      <button className="btn secondary" style={{ height: 40 }} onClick={later}>{t('Keep.NotNow')}</button>
    </div>
  );
}

/**
 * The game files in the settings: what this browser keeps, to keep it or to remove it. A game that runs from the copy
 * reads its files from there: removing them loads the page again, which then asks for the folder; not during a match.
 */
export function GameFilesSetting() {
  const game = useEngine();
  const [confirming, setConfirming] = useState(false);
  if (game.storing)
    return <StoreBar />;
  const inMatch = game.state === 'match' || !!game.benchmark?.running;
  const remove = async () => {
    const runsFromCopy = game.fromStore;
    setConfirming(false);
    await engine.forgetStored();
    if (runsFromCopy)
      window.location.reload();
  };
  return (
    <div className="stack" style={{ gap: 8, maxWidth: 640 }}>
      <span>{t('Keep.GameInBrowser')}</span>
      {game.stored ? (
        <>
          <span className="muted">
            {game.fromStore ? f('Keep.KeptSizeRunning', gigabytes(game.stored.bytes)) : f('Keep.KeptSize', gigabytes(game.stored.bytes))}
            {!game.stored.persisted && t('Keep.MayRemove')}
          </span>
          {confirming ? (
            <div className="row" style={{ gap: 12, flexWrap: 'wrap' }}>
              <span className="settings-note" style={{ flexBasis: '100%' }}>
                {game.fromStore ? t('Keep.RemoveReloads') : t('Keep.RemoveNextVisit')}
              </span>
              <button className="btn primary" style={{ height: 40 }} onClick={() => void remove()}>{t('Keep.RemoveIt')}</button>
              <button className="btn secondary" style={{ height: 40 }} onClick={() => setConfirming(false)}>{t('Common.Cancel')}</button>
            </div>
          ) : (
            <button className="btn secondary" style={{ height: 40, alignSelf: 'flex-start' }} disabled={inMatch} onClick={() => setConfirming(true)}>
              {t('Keep.RemoveGame')}
            </button>
          )}
          {inMatch && <span className="settings-note">{t('Keep.AfterMatch')}</span>}
        </>
      ) : engine.canStore && !game.fromStore && game.state === 'ready' ? (
        <>
          <span className="muted">{t('Keep.KeepNote')}</span>
          <button className="btn secondary" style={{ height: 40, alignSelf: 'flex-start' }} onClick={() => void engine.keepInBrowser()}>
            {t('Keep.KeepGame')}
          </button>
        </>
      ) : (
        <span className="muted">{t('Keep.FromFolder')}</span>
      )}
      {game.storeError && <span className="settings-note">{game.storeError}</span>}
      <ModFiles />
    </div>
  );
}

/**
 * The mods kept in the game folder, each with its version and size and REMOVE, which asks first; not the one of the room
 * or the match of the player.
 */
function ModFiles() {
  const view = useLobby();
  const mods = useMods();
  const game = useEngine();
  const [confirming, setConfirming] = useState<string | null>(null);
  const kept = view.games.filter((g) => g.status === 'download' && (mods[g.id]?.keptBytes ?? 0) > 0);
  if (kept.length === 0)
    return null;
  return (
    <div className="stack" style={{ gap: 12, marginTop: 22 }}>
      <span>{nativeShell ? t('Mods.KeptOnComputer') : t('Mods.KeptInFolder')}</span>
      {kept.map((mod) => {
        const state = mods[mod.id];
        const busy = engine.game.id === mod.id && (!!view.myRoom || game.state === 'match');
        return (
          <div key={mod.id} className="stack" style={{ gap: 8 }}>
            <div className="row" style={{ gap: 12, flexWrap: 'wrap' }}>
              <span className="semibold ellipsis" style={{ maxWidth: 260 }}>{mod.name}</span>
              <span className="muted">{state.place === 'native' ? `${state.version} · ${sizeText(state.keptBytes)}`
                : f('Mods.KeptFolderLine', state.version, placeText(state), mod.id, sizeText(state.keptBytes))}</span>
            </div>
            {confirming === mod.id ? (
              <div className="row" style={{ gap: 12, flexWrap: 'wrap' }}>
                <span className="settings-note" style={{ flexBasis: '100%' }}>{f('Mods.RemoveFolderNote', mod.name)}</span>
                <button className="btn primary" style={{ height: 40 }} onClick={() => { setConfirming(null); void removeMod(mod); }}>{t('Mods.RemoveIt')}</button>
                <button className="btn secondary" style={{ height: 40 }} onClick={() => setConfirming(null)}>{t('Common.Cancel')}</button>
              </div>
            ) : (
              <button className="btn secondary" style={{ height: 40, alignSelf: 'flex-start' }} disabled={busy} onClick={() => setConfirming(mod.id)}>
                {f('Mods.RemoveTagFromFolder', mod.tag.toUpperCase())}
              </button>
            )}
            {busy && <span className="settings-note">{t('Mods.AfterRoom')}</span>}
          </div>
        );
      })}
    </div>
  );
}
