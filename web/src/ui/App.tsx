import { useCallback, useEffect, useRef, useSyncExternalStore } from 'react';
import { clientSettings } from '../clientSettings';
import { controlBarChoice } from '../controlBar';
import { engine, engineControlBar, engineRenderer, nativeShell, onOwnEngine } from '../engine';
import { frontend } from '../frontend';
import { gameSync } from '../games';
import { lobbyBack, usePadNavigation } from '../gamepad';
import { lobby } from '../lobby';
import { useEngine, useLobby, useSiteUpdated } from '../hooks';
import { languageStore, t } from '../text';
import { Starting } from './Starting';
import { Elsewhere } from './Elsewhere';
import { EngineLayer } from './EngineLayer';
import { ExitButton } from './Exit';
import { GameGate, gameUsable } from './GameGate';
import { Login } from './Login';
import { ScreenOverMatch } from './ScreenOverMatch';
import { Shell } from './Shell';
import { UpdateBanner } from './UpdateBanner';

let started = false;

// A lobby of this machine (localhost) with ?nogame shows its pages without the folder of the game, to look at them while
// they are made; such a page cannot play. A lobby on any other host never does.
const LOOK_ONLY = ['localhost', '127.0.0.1'].includes(window.location.hostname) && new URLSearchParams(window.location.search).has('nogame');

export function App() {
  const view = useLobby();
  const game = useEngine();
  // Another language: every page draws again in it, and the frame of the engine stays.
  useSyncExternalStore(languageStore.subscribe, languageStore.get);
  useEffect(() => {
    if (started)
      return;
    started = true;
    gameSync.start();
    void lobby.start();
  }, []);

  // The pad steps over the pages of the lobby, and LB and RB over its tabs, whenever no match has it: in a match the
  // engine plays it, and the pages over the match have their own steps (MatchOverlay.tsx).
  const padRoot = useRef<HTMLElement | null>(null);
  useEffect(() => {
    padRoot.current = document.getElementById('root');
  }, []);
  const padBack = useCallback(() => lobbyBack(padRoot.current), []);
  usePadNavigation(game.state !== 'match', padRoot, padBack, { tabs: true });

  // The problem reports that the engine page sends by itself carry the player who signed in.
  useEffect(() => engine.setReportAuth(lobby.session), [view.me?.id]);

  // The engine of the native client draws the chat line and the strips over its match in the sizes of this page: it hears
  // the page's pixel ratio once it is up and at each match, as the window may have gone to another screen.
  useEffect(() => {
    if (nativeShell && (game.state === 'ready' || game.state === 'match'))
      frontend.sendPixelRatio();
  }, [game.state]);

  // A page of before an update of the site loads again: the game servers may not take its engine. A match that
  // runs plays to its end, and a copy of the game being kept in this browser finishes first. A page whose lobby is in
  // another window or app stays as it is: loaded again, it would open as the newest one and take the lobby back.
  // A match that starts on this page's own engine page (onOwnEngine) is played too, from its ticket through the
  // engine's start (FrontendView.launching), as one that runs: its game server ends a match that nobody joins.
  const siteUpdated = useSiteUpdated();
  const launching = useSyncExternalStore(frontend.subscribe, () => frontend.get().launching);
  const matchStarts = onOwnEngine(view.starting) || (launching && game.state === 'ready');
  useEffect(() => {
    if (siteUpdated && view.phase !== 'elsewhere' && game.state !== 'match' && !matchStarts && !game.storing && !game.benchmark?.running)
      window.location.reload();
  }, [siteUpdated, view.phase, game.state, matchStarts, game.storing, game.benchmark?.running]);

  // The account's lobby went to another window or app, or its match plays there: the engine of this page leaves its
  // match without a word to the game server, which keeps the player's place for the one that has the lobby now (the
  // engine page loads again in the browser; the native app starts its engine again, which quits the match as a closed
  // game does). A benchmark stops.
  useEffect(() => {
    if (view.phase !== 'elsewhere')
      return;
    if (game.benchmark?.running) {
      engine.stopBenchmark();
    } else if (game.state === 'match' && !game.restarting) {
      frontend.matchGone();
      void engine.restart();
    }
  }, [view.phase, game.state, game.restarting, game.benchmark?.running]);

  // Another renderer in the settings: the engine page loads again with it, on the folder it has, and the page of the
  // lobby stays. In a match the player goes back into it once the engine is up, as after the page loaded again.
  const renderer = useSyncExternalStore(clientSettings.subscribe, () => clientSettings.get().renderer);
  useEffect(() => {
    if (nativeShell || engineRenderer() === engine.renderer || game.restarting || game.benchmark?.running)
      return;
    if (game.state === 'ready') {
      void engine.restart();
    } else if (game.state === 'match' && !frontend.get().ticket?.spectator) {
      lobby.showNotice(t('Notice.RendererRestart'));
      frontend.rejoinAfterRestart();
      void engine.restart();
    }
  }, [renderer, game.state, game.restarting, game.benchmark?.running]);

  // Another control bar in the settings: the engine starts again with the patch and the bar's archives, as for another
  // renderer, once it is up in the lobby; a match keeps the bar it started with to its end. A site without the bar's
  // index goes back to the game's own bar.
  const controlBar = useSyncExternalStore(clientSettings.subscribe, () => controlBarChoice(clientSettings.get()));
  useEffect(() => {
    if (engineControlBar() === engine.controlBar || game.state !== 'ready' || game.restarting || game.benchmark?.running)
      return;
    void engine.useControlBar().then((done) => {
      if (!done)
        lobby.showNotice(t('Notice.ControlBarMissing'));
    });
  }, [controlBar, game.state, game.restarting, game.benchmark?.running]);

  // The lobby in another window or app comes before anything else of the page, the gate of the game folder included.
  // Nothing of the lobby before the game is up from a checked folder. The engine that starts again for the benchmark
  // and after it is no folder gone: the settings stay, to show the result.
  const page = view.elsewhere ? <Elsewhere />
    : !gameUsable(game.state, game.dataChecksum) && !game.benchmark?.running && !game.restarting && !LOOK_ONLY ? <GameGate />
    : view.phase === 'starting' || (view.phase === 'reconnecting' && !view.me)
    ? <Starting text={view.phase === 'reconnecting' ? t('Shell.Reconnecting') : t('Starting.Connecting')} />
    : view.phase === 'signedOut' || !view.me ? <Login /> : <Shell />;
  // The frame of the engine stays for the whole visit: the game folder is given once, whoever signs in.
  return (
    <>
      {page}
      <UpdateBanner />
      {page.type !== Shell && <ExitButton corner />}
      <EngineLayer />
      {!nativeShell && <ScreenOverMatch />}
    </>
  );
}

