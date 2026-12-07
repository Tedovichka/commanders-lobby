import { useEffect, useState, type FormEvent } from 'react';
import { lobby } from '../lobby';
import { useLobby } from '../hooks';
import { f, t } from '../text';
import { RELEASE_NAME } from '../release';
import { Mark } from './Logo';

/** LoginView: the mark and the name, the form under them in the middle, the version at the bottom. */
export function Login() {
  const view = useLobby();
  const [registering, setRegistering] = useState(false);
  const [login, setLogin] = useState('');
  const [password, setPassword] = useState('');
  const [repeat, setRepeat] = useState('');
  const [remember, setRemember] = useState(true);
  const [shown, setShown] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState('');
  const [online, setOnline] = useState<boolean | null>(null);

  useEffect(() => {
    let live = true;
    void lobby.isServerOnline().then((up) => live && setOnline(up));
    return () => {
      live = false;
    };
  }, []);

  useEffect(() => setError(view.notice), [view.notice]);

  async function submit(event: FormEvent) {
    event.preventDefault();
    if (registering && password !== repeat) {
      setError(t('Login.PasswordsDiffer'));
      return;
    }
    setBusy(true);
    setError('');
    try {
      if (registering)
        await lobby.register(login.trim(), password);
      else
        await lobby.signIn(login.trim(), password, remember);
    } catch (e) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setBusy(false);
    }
  }

  return (
    <div className="login">
      <div className="column">
        <div className="brand">
          <Mark size={52} />
          <span className="label" style={{ fontSize: 28, fontWeight: 700, textTransform: 'none' }}>{t('Common.ProjectName')}</span>
        </div>
        <form className="card" onSubmit={submit}>
          <h1 className="h2" style={{ fontSize: 34, margin: 0 }}>{registering ? t('Login.TitleRegister') : t('Login.TitleSignIn')}</h1>
          <div className="field">
            <span className="label">{t('Login.Login')}</span>
            <input className="input" value={login} onChange={(e) => setLogin(e.target.value)} placeholder={t('Login.LoginHint')}
              autoComplete="username" maxLength={16} required autoFocus />
          </div>
          <div className="field">
            <span className="label">{t('Login.Password')}</span>
            <input className="input" type={shown ? 'text' : 'password'} value={password} onChange={(e) => setPassword(e.target.value)}
              autoComplete={registering ? 'new-password' : 'current-password'} maxLength={128} required />
            {registering && (
              <input className="input" type={shown ? 'text' : 'password'} value={repeat} onChange={(e) => setRepeat(e.target.value)}
                placeholder={t('Login.PasswordRepeat')} autoComplete="new-password" maxLength={128} required />
            )}
            <div className="row" style={{ justifyContent: 'space-between' }}>
              <label className="check">
                <input type="checkbox" checked={remember} onChange={(e) => setRemember(e.target.checked)} />
                <span style={{ color: 'var(--text)' }}>{t('Login.Remember')}</span>
              </label>
              <button type="button" className={'btn pill' + (shown ? ' on' : '')} onClick={() => setShown(!shown)}>{t('Login.Show')}</button>
            </div>
          </div>
          {online === false && (
            <div className="row" style={{ gap: 10 }}>
              <span className="dot" style={{ width: 10, height: 10, background: 'var(--bad)' }} />
              <span>{t('Login.ServerOffline')}</span>
            </div>
          )}
          {error && <p className="bad">{error}</p>}
          <button className="btn primary" disabled={busy} style={{ width: '100%' }}>
            {registering ? t('Login.SubmitRegister') : t('Login.SubmitSignIn')}
          </button>
          <div className="row" style={{ gap: 6, justifyContent: 'center' }}>
            <span className="muted" style={{ fontSize: 15 }}>{registering ? t('Login.HaveAccount') : t('Login.NoAccount')}</span>
            <button type="button" className="btn link" onClick={() => { setRegistering(!registering); setError(''); }}>
              {registering ? t('Login.SignIn') : t('Login.CreateAccount')}
            </button>
          </div>
        </form>
      </div>
      <p className="faint footer">{f('Login.Version', RELEASE_NAME)}</p>
    </div>
  );
}
