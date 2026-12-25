import { KeepGameBanner } from './KeepGame';
import { useEffect, useRef, useState } from 'react';
import type { GameTicket } from '../contracts';
import { gameOf } from '../games';
import { lobby } from '../lobby';
import { engine, engineHotkeyScheme, onOwnEngine } from '../engine';
import { customMaps, mapArt } from '../maps';
import { useEngine, useLobby, useSecondTick, useSiteUpdated } from '../hooks';
import { RELEASE_NAME } from '../release';
import { siteVersion } from '../siteVersion';
import { f, t } from '../text';
import { Games, type PlayIntent } from './Games';
import { Home } from './Home';
import { Loading, ticketPlayers } from './Loading';
import { MatchOverlay, useFrontend } from './MatchOverlay';
import { frontend } from '../frontend';
import { clientSettings, CUSTOM_HOTKEYS } from '../clientSettings';
import { customHotkeys } from '../customHotkeys';
import { BenchmarkStrip, Settings, syncAccountSettings } from './Settings';
import { ExitButton } from './Exit';
import { Mark } from './Logo';
import { Mods } from './Mods';
import { BraveHelpDialog, WatchCard } from './ModGet';
import { Replays } from './Replays';
import { Results, ResultsWait } from './Results';
import { Room } from './Room';
import { Saves } from './Saves';

type Page = 'games' | 'saves' | 'mods' | 'replays' | 'home' | 'settings';

/** The size of the window in pixels of the screen, in even numbers, at least 800x600 and at most 8192 on a side. */
function windowResolution(ratio: number) {
  const width = window.innerWidth * ratio;
  const height = window.innerHeight * ratio;
  const scale = Math.min(Math.max(1, 800 / width, 600 / height), 8192 / width, 8192 / height);
  return { width: Math.round((width * scale) / 2) * 2, height: Math.round((height * scale) / 2) * 2 };
}

/** ShellViewModel and MainWindow of the desktop client: the top bar, its banners, and the page. */
export function Shell() {
  const view = useLobby();
  const game = useEngine();
  const siteUpdated = useSiteUpdated();
  const [page, setPage] = useState<Page>('games');
  const [abandoning, setAbandoning] = useState(false);
  // The MODS page sends the player to the rooms of a game or to a new room of it; the PLAY page to the card of a game.
  const [intent, setIntent] = useState<PlayIntent | null>(null);
  const [modPicked, setModPicked] = useState<string | null>(null);
  // The match that the engine is starting, for the screen over it until it shows.
  const [launch, setLaunch] = useState<{ ticket: GameTicket; roomName: string | null } | null>(null);

  // A match starts: the engine takes its ticket once it is up, with the maps of the page.
  useEffect(() => {
    const ticket = view.starting;
    if (!ticket)
      return;
    // A page of before an update of the site has an engine that the game servers may not take: it would join a
    // match that never sees it. It loads again (App), and the player comes back to the match from the banner. A match
    // on this page's own engine page, as one that the lobby of this build began during a deploy, it plays (onOwnEngine):
    // loaded again now, the page would leave a match that starts, whose game server waits for nobody.
    if (siteUpdated && !onOwnEngine(ticket))
      return;
    // The engine changes to the game of the match first (games.ts), and takes the ticket once it is up with it: with the
    // engine page of the match's build too, when that is another than the page's (ticketPin).
    if ((ticket.game && ticket.game !== engine.game.id) || (ticket.enginePath && ticket.enginePath !== engine.enginePath) || game.restarting)
      return;
    // The match waits until the player gives the folder of the game.
    if (game.state !== 'ready') {
      if (game.state !== 'loading')
        lobby.showNotice(t('Shell.MatchWaitsForFolder'));
      return;
    }
    lobby.ticketTaken();
    frontend.matchStarting(ticket);
    setLaunch({ ticket, roomName: view.myRoom?.name ?? null });
    void lobby.run(async () => {
      try {
        await customMaps.giveEngine();
        await customMaps.makeSureEngineHas(ticket.mapId);
        // The resolution of the whole window, which the frame of the game takes in a match: hidden until then,
        // the frame itself is smaller.
        const ratio = window.devicePixelRatio || 1;
        await engine.startMatch(ticket, { ...clientSettings.matchOptions(), ...windowResolution(ratio) });
      } catch (error) {
        setLaunch(null);
        frontend.launchFailed();
        throw error;
      }
    });
  }, [view.starting, game.state, game.restarting, siteUpdated]);

  // A room is where a match is near: the page looks whether the site was updated since it was opened.
  useEffect(() => {
    if (view.myRoom)
      void siteVersion.check();
  }, [view.myRoom?.id]);

  // A room shows on the games page only: one made elsewhere (RESUME of the saves page) takes the player there.
  useEffect(() => {
    if (view.myRoom && page !== 'games')
      setPage('games');
  }, [view.myRoom?.id]);

  // The screen of the start goes once the match shows, or when it ends or fails before.
  const launchStarted = useRef(false);
  useEffect(() => {
    if (!launch) {
      launchStarted.current = false;
      return;
    }
    if (game.state === 'match')
      launchStarted.current = true;
    const ended = launchStarted.current && game.state !== 'match';
    // A match that ends before it ever showed did not reach its server, unless the lobby ended it meanwhile, as when a
    // player went back into a match whose server was gone: its result says what happened.
    const endedByLobby = lobby.get().result?.matchId === launch.ticket.matchId;
    if (ended && !game.shown && !game.error && !frontend.get().dataRejected && !endedByLobby)
      lobby.showNotice(t('Shell.MatchServerUnreachable'));
    if (game.shown || game.error || ended || (game.state !== 'match' && game.state !== 'ready'))
      setLaunch(null);
  }, [launch, game.shown, game.error, game.state]);

  // The chat of the match goes over the game too, its writers in the colors of their players.
  useEffect(() => lobby.onChat((message) => {
    const ticket = frontend.get().ticket;
    if (ticket)
      frontend.chat(message, (name) => ticketPlayers(ticket.gameOptions, gameOf(ticket.game)).find((p) => !p.bot && p.name === name)?.color ?? null);
  }), []);

  // The server refused the data of the game. The folder was checked against the data of the servers,
  // so the server is of another version than this page: the site has just been updated.
  const match = useFrontend();
  useEffect(() => {
    if (match.dataRejected) {
      const hex = (n: number) => (n >>> 0).toString(16).toUpperCase().padStart(8, '0');
      lobby.showNotice(f('Shell.DataRejected', hex(match.dataRejected[0]), hex(match.dataRejected[1])));
    }
  }, [match.dataRejected]);

  // The lobby has the ending of the match that the engine still plays: the engine leaves it at once, rather than wait
  // for a server that the lobby may have stopped already. Spectators, who see the game late, watch it to its end.
  useEffect(() => {
    const ticket = match.ticket;
    if (view.result && game.state === 'match' && ticket && !ticket.spectator && ticket.matchId === view.result.matchId)
      frontend.leaveMatch();
  }, [view.result, game.state, match.ticket]);

  // The engine page loaded again at the rate of the server's logic, or lost its connection: once it is up, back
  // into the match while the lobby still holds the player's place in it. A network that went away took the link of
  // the lobby too: the rejoin waits until the lobby is online again and has told whether the place is still held.
  const rejoining = useRef(false);
  useEffect(() => {
    if (!match.rejoinWhenReady || game.state !== 'ready' || view.phase !== 'online' || rejoining.current)
      return;
    if (!view.activeGame) {
      frontend.rejoined();
      return;
    }
    rejoining.current = true;
    void lobby.run(async () => { await lobby.rejoin(); return true; }).then((joined) => {
      rejoining.current = false;
      // A rejoin that the lost link of the lobby cut goes again once the lobby is online again.
      if (joined || lobby.get().phase === 'online')
        frontend.rejoined();
    });
  }, [match.rejoinWhenReady, game.state, view.phase, view.activeGame]);

  // The settings of the player's account, once his game is up and has said what it uses: each start of the engine takes them.
  const settingsSynced = useRef('');
  const [settingsRetry, setSettingsRetry] = useState(0);
  useEffect(() => {
    if (game.state !== 'ready') {
      settingsSynced.current = '';
      // An engine that starts again has its own settings until the account's reach it: compare with what it says, not with
      // what the engine before it said (a benchmark ran with the heavier settings of the folder, the QA notes of 3 Nov).
      if (game.state !== 'match')
        frontend.forgetGameSettings();
      return;
    }
    const login = view.me?.login ?? '';
    // The account is asked once the lobby is connected; a question that did not go is asked again.
    if (!login || view.phase !== 'online' || settingsSynced.current === login || Object.keys(match.settings).length === 0)
      return;
    settingsSynced.current = login;
    void syncAccountSettings(login, match.settings).then((done) => {
      if (!done && settingsSynced.current === login) {
        settingsSynced.current = '';
        window.setTimeout(() => setSettingsRetry((n) => n + 1), 3000);
      }
    }, () => {});
  }, [game.state, view.me?.login, view.phase, match.settings, settingsRetry]);

  // The hotkey scheme of the game the engine runs (engine.ts engineHotkeyScheme), whatever the account: a new engine has
  // the one it saved last, perhaps for another game (a mod runs with its own keys), and the sync above sends only what
  // differs from what the lobby keeps. An engine that does not know the setting says nothing of it.
  useEffect(() => {
    if (game.state !== 'ready' && game.state !== 'match')
      return;
    const wanted = engineHotkeyScheme(clientSettings.get().hotkeyScheme);
    // The player's own keys before the scheme that takes them, once to each engine (an engine before them ignores them).
    if (wanted === CUSTOM_HOTKEYS && hotkeysSent.current !== customHotkeys.text()) {
      hotkeysSent.current = customHotkeys.text();
      frontend.applyHotkeyCustom(hotkeysSent.current);
    }
    if (match.settings.HotkeyScheme !== undefined && match.settings.HotkeyScheme !== wanted)
      frontend.applySetting('HotkeyScheme', wanted);
  }, [game.state, match.settings]);

  // The player's own hotkeys: to the running engine as the player changes them, to the account, and from it once he
  // signs in (customHotkeys.ts).
  const hotkeysSent = useRef('');
  useEffect(() => {
    if (game.state !== 'ready' && game.state !== 'match')
      hotkeysSent.current = '';
  }, [game.state]);
  useEffect(() => {
    customHotkeys.deps = {
      saveToAccount: (text) => lobby.get().me ? lobby.saveHotkeys(text) : Promise.resolve(0),
      toEngine: (text) => {
        const state = engine.get().state;
        if ((state === 'ready' || state === 'match') && engineHotkeyScheme(clientSettings.get().hotkeyScheme) === CUSTOM_HOTKEYS) {
          hotkeysSent.current = text;
          frontend.applyHotkeyCustom(text);
        }
      },
    };
  }, []);
  const hotkeysOf = useRef('');
  useEffect(() => {
    const login = view.me?.login ?? '';
    if (!login || view.phase !== 'online' || hotkeysOf.current === login)
      return;
    hotkeysOf.current = login;
    lobby.getHotkeys().then((text) => customHotkeys.fromAccount(text ?? ''), () => { hotkeysOf.current = ''; });
  }, [view.me?.login, view.phase]);

  // The engine is up: the pictures of the maps of the game folder, and the custom maps of the page.
  useEffect(() => {
    if (game.state === 'ready') {
      mapArt.gameFolderChanged();
      void customMaps.giveEngine().catch(() => {});
    }
    if (game.state === 'none')
      customMaps.engineRestarted();
  }, [game.state, game.dataChecksum]);

  // Esc on the settings goes back to the games, as on the desktop, and so on the mods and the news, which is how B of the
  // pad goes back there (gamepad.ts); over a match the overlay has its own Esc. An Esc that a list or a window of the page
  // took for itself (the game of the benchmark) only closes that.
  useEffect(() => {
    if (page === 'games')
      return;
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !event.defaultPrevented && !frontend.get().page) {
        event.preventDefault();
        setPage('games');
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [page]);

  function go(next: Page) {
    // A room is left with its page, as in the desktop client: nobody sits in a room they do not see.
    if (next !== 'games' && view.myRoom)
      void lobby.run(lobby.leaveRoom);
    setPage(next);
  }

  const inRoom = !!view.myRoom && page === 'games';
  // The engine left the player's match and its ending is on its way: its results page, not the lobby, until it comes.
  const resultComing = !view.result && !!view.awaitingResult;
  const topBar = !view.result && !resultComing && !inRoom;
  return (
    <div className="shell">
      {topBar && <TopBar page={page} go={go} />}
      <Banners inRoom={inRoom} onAbandon={() => setAbandoning(true)} />
      <main className="page">
        {view.result ? <Results />
          : resultComing ? <ResultsWait awaited={view.awaitingResult!} />
          : inRoom ? <Room room={view.myRoom!} />
            : page === 'games' ? <Games intent={intent} onIntentTaken={() => setIntent(null)} onAbout={(game) => { setModPicked(game); go('mods'); }} />
              : page === 'saves' ? <Saves />
              : page === 'mods' ? <Mods picked={modPicked} onPlay={(game, create) => { setIntent({ game, create }); go('games'); }} />
              : page === 'replays' ? <Replays />
              : page === 'settings' ? <Settings settings={match.settings} onApply={(settings) => frontend.applySettings(settings)} onBack={() => go('games')} />
                : <Home />}
      </main>
      {launch && match.loadPercent < 101 && <Loading ticket={launch.ticket} roomName={launch.roomName} percent={match.loadPercent} />}
      {game.state === 'match' && !game.benchmark?.running && (
        <MatchOverlay mapName={lobby.findMap(match.ticket?.mapId ?? '')?.name ?? ''} game={match.ticket?.game}
          settings={<Settings settings={match.settings} onApply={(settings) => frontend.applySettings(settings)} onBack={() => frontend.close()} />} />
      )}
      <BenchmarkStrip />
      {view.notice && (
        <div className="notice" role="alert">
          <span>{view.notice}</span>
          <button className="btn link" onClick={lobby.clearNotice} aria-label={t('Shell.CloseNotice')}>✕</button>
        </div>
      )}
      {abandoning && <AbandonDialog onClose={() => setAbandoning(false)} />}
      <BraveHelpDialog />
      <WatchCard />
    </div>
  );
}

function TopBar({ page, go }: { page: Page; go: (page: Page) => void }) {
  const view = useLobby();
  const me = view.me!;
  return (
    <header className="topbar">
      <div className="brand">
        <Mark size={30} />
        <span className="label" style={{ fontSize: 18, textTransform: 'none' }}>{t('Common.ProjectName')}</span>
        <span className="faint release">{RELEASE_NAME}</span>
      </div>
      <nav data-pad-tabs>
        <button className={'btn nav' + (page === 'games' ? ' active' : '')} onClick={() => go('games')}>{t('Nav.Games')}</button>
        <button className={'btn nav' + (page === 'saves' ? ' active' : '')} onClick={() => go('saves')}>{t('Nav.Saves')}</button>
        <button className={'btn nav' + (page === 'mods' ? ' active' : '')} onClick={() => go('mods')}>{t('Nav.Mods')}</button>
        <button className={'btn nav' + (page === 'replays' ? ' active' : '')} onClick={() => go('replays')}>{t('Nav.Replays')}</button>
        <button className={'btn nav' + (page === 'home' ? ' active' : '')} onClick={() => go('home')}>{t('Nav.Home')}</button>
        <button className={'btn nav' + (page === 'settings' ? ' active' : '')} onClick={() => go('settings')}>{t('Nav.Settings')}</button>
      </nav>
      <div className="right">
        <div className="row" style={{ gap: 8 }}>
          <span className="dot" />
          <span className="muted" style={{ fontSize: 15 }}>{f('Shell.Online', view.online.length)}</span>
        </div>
        <div className="stack">
          <span className="semibold">{me.login}</span>
          <span className="faint" style={{ fontSize: 13 }}>{f('Shell.MeDetails', me.rating)}</span>
        </div>
        <button className="btn secondary small" onClick={() => void lobby.signOut()}>{t('Nav.Logout')}</button>
        <ExitButton />
      </div>
    </header>
  );
}

/** The time left to come back, as 2:05, or with hours as 23:59:05: the solo pause of a match of one player against bots
 *  keeps his match up to a day. */
function rejoinClock(seconds: number) {
  const ss = String(seconds % 60).padStart(2, '0');
  return seconds >= 3600 ? `${Math.floor(seconds / 3600)}:${String(Math.floor(seconds / 60) % 60).padStart(2, '0')}:${ss}` : `${Math.floor(seconds / 60)}:${ss}`;
}

function Banners({ inRoom, onAbandon }: { inRoom: boolean; onAbandon: () => void }) {
  const view = useLobby();
  const game = useEngine();
  useSecondTick();
  const left = Math.max(0, Math.round((view.rejoinUntil - Date.now()) / 1000));
  const rejoin = !!view.activeGame && game.state !== 'match' && !view.starting && !view.result && !view.awaitingResult;
  return (
    <>
      {rejoin && (
        <div className="banner-rejoin">
          <div className="grow stack" style={{ gap: 4 }}>
            <span className="h2" style={{ fontSize: 28 }}>{t('Home.InMatch')}</span>
            <span className="muted" style={{ fontSize: 17 }}>
              {view.rejoinUntil > 0 ? f('Shell.RejoinLeft', rejoinClock(left)) : t('Shell.RejoinRunning')}
            </span>
          </div>
          <button className="btn danger" style={{ width: 200 }} onClick={onAbandon}>{t('Shell.Abandon')}</button>
          <button className="btn primary" style={{ width: 380, fontSize: 22 }} onClick={() => void lobby.run(lobby.rejoin)}>{t('Common.BackToGame')}</button>
        </div>
      )}
      {view.phase === 'reconnecting' && <div className="banner-note">{t('Shell.Reconnecting')}</div>}
      <KeepGameBanner inRoom={inRoom} />
      {view.servers && view.servers.freeGames <= 0 && <div className="banner-note">{t('Shell.ServersFull')}</div>}
    </>
  );
}

function AbandonDialog({ onClose }: { onClose: () => void }) {
  return (
    <div className="overlay">
      <div className="card stack" style={{ width: 620, maxWidth: '100%', padding: 36, gap: 22, borderColor: 'var(--bad)' }}>
        <span className="h2">{t('Shell.AbandonTitle')}</span>
        <span className="muted" style={{ fontSize: 17 }}>{t('Shell.AbandonText')}</span>
        <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 14 }}>
          <button className="btn danger" style={{ height: 56 }} onClick={() => { onClose(); void lobby.run(lobby.abandonMatch); }}>{t('Shell.Abandon')}</button>
          <button className="btn secondary" style={{ height: 56 }} data-pad-back onClick={onClose}>{t('Common.Cancel')}</button>
        </div>
      </div>
    </div>
  );
}
