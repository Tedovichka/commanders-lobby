import { frontend } from '../frontend';
import { useLobby } from '../hooks';
import { lobby } from '../lobby';
import { siteVersion } from '../siteVersion';
import { t } from '../text';
import { Mark } from './Logo';

/**
 * The account's lobby is in another window or app (SignedInElsewhere), or its match plays there (PlayingElsewhere): one
 * button takes it here, and back into the match if one plays. The page connects no more until then.
 */
export function Elsewhere() {
  const view = useLobby();
  const match = view.elsewhere === 'match';
  // While the page connects to take the lobby over.
  const busy = view.phase !== 'elsewhere';

  function take() {
    // A site updated meanwhile: the page loads again first, and opens as the newest window.
    if (siteVersion.isUpdated()) {
      window.location.reload();
      return;
    }
    frontend.rejoinAfterTakeover();
    void lobby.takeOver();
  }

  return (
    <div className="login">
      <div className="column">
        <div className="brand">
          <Mark size={52} />
          <span className="label" style={{ fontSize: 28, fontWeight: 700, textTransform: 'none' }}>{t('Common.ProjectName')}</span>
        </div>
        <div className="card">
          <h1 className="h2" style={{ fontSize: 30, margin: 0 }}>{match ? t('Elsewhere.Match') : t('Elsewhere.Lobby')}</h1>
          {view.notice && <p className="bad">{view.notice}</p>}
          <button className="btn primary" disabled={busy} style={{ width: '100%' }} onClick={take} autoFocus>
            {match ? t('Elsewhere.ContinueHere') : t('Elsewhere.UseHere')}
          </button>
        </div>
      </div>
    </div>
  );
}
