import { useCallback, useEffect, useRef, useState, useSyncExternalStore, type KeyboardEvent as ReactKeyboardEvent, type ReactNode } from 'react';
import { Army, MatchPlayerState, type MatchConnection, type MatchPlayerStatus, type MatchServerStatus } from '../contracts';
import { engine } from '../engine';
import { frontend, isPaused, type MatchChatLine, type WaitingPlayer } from '../frontend';
import { usePadNavigation } from '../gamepad';
import { gameOf } from '../games';
import { lobby } from '../lobby';
import { useLobby } from '../hooks';
import { SERVER_GRAPH_SECONDS, serverClass, serverGraphArea, serverGraphPath, serverTarget, serverTargetY } from '../serverGraph';
import { armyName, botName, colorOf, f, t } from '../text';
import { GameTag } from './GameTag';

export const useFrontend = () => useSyncExternalStore(frontend.subscribe, frontend.get);

const clock = (seconds: number) => `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;

/** The pages of the lobby over the match, as the desktop client draws them into the game window. */
export function MatchOverlay({ mapName, game, settings }: { mapName: string; game?: string; settings: ReactNode }) {
  const view = useFrontend();
  const box = useRef<HTMLDivElement>(null);

  // The lobby takes the keys while it is over the match: Esc goes back, as on the desktop.
  useEffect(() => {
    if (!view.page)
      return;
    box.current?.focus();
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape') {
        event.preventDefault();
        frontend.escape();
      }
    };
    window.addEventListener('keydown', onKey);
    return () => window.removeEventListener('keydown', onKey);
  }, [view.page]);

  // The pad steps over its buttons, and B or Menu goes back as Esc (gamepad.ts).
  const back = useCallback(() => frontend.escape(), []);
  usePadNavigation(!!view.page, box, back);

  // Over the running match the lobby shows only what floats on the game: a pause or a save and exit that someone asked for,
  // the chat line.
  if (!view.page)
    return <><PauseRequest floating /><SaveExitRequest floating /></>;
  if (view.page === 'chat' && view.chatOverGame)
    return <><PauseRequest floating /><SaveExitRequest floating /><ChatOverGame /></>;
  return (
    <div className="match-overlay" ref={box} tabIndex={-1}>
      {view.page === 'menu' && <MatchMenu mapName={mapName} game={game} />}
      {view.page === 'chat' && <MatchChatPage />}
      {view.page === 'players' && <MatchPlayers mapName={mapName} game={game} />}
      {view.page === 'waiting' && <MatchWaiting />}
      {view.page === 'settings' && settings}
    </div>
  );
}

/** The question before the match is given up, of MatchMenuView and MatchWaitingView. */
function ConfirmLeave({ spectator, onCancel }: { spectator: boolean; onCancel: () => void }) {
  const leave = spectator ? t('MatchMenu.StopWatching') : t('MatchMenu.Surrender');
  return (
    <div className="card stack confirm-leave" style={{ padding: 32, gap: 24, maxWidth: 620 }}>
      <span style={{ fontSize: 22, fontWeight: 600 }}>{spectator ? t('MatchMenu.ConfirmStopWatching') : t('MatchMenu.ConfirmSurrender')}</span>
      <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 14 }}>
        <button className="btn danger" style={{ height: 56 }} onClick={() => frontend.surrender()}>{leave}</button>
        <button className="btn secondary" style={{ height: 56 }} onClick={onCancel}>{t('Common.Cancel')}</button>
      </div>
    </div>
  );
}

/** The question before the native client closes during a match, which goes on without the player. */
function ConfirmExit({ onCancel }: { onCancel: () => void }) {
  return (
    <div className="card stack confirm-leave" style={{ padding: 32, gap: 24, maxWidth: 620 }}>
      <span style={{ fontSize: 22, fontWeight: 600 }}>{t('MatchMenu.ConfirmExit')}</span>
      <div style={{ display: 'grid', gridTemplateColumns: '1fr 1fr', gap: 14 }}>
        <button className="btn danger" style={{ height: 56 }} onClick={() => engine.quit()}>{t('MatchMenu.Exit')}</button>
        <button className="btn secondary" style={{ height: 56 }} onClick={onCancel}>{t('Common.Cancel')}</button>
      </div>
    </div>
  );
}

/** A pause that a player asked for and that the others have yet to agree to: on top of the menu, or floating over the
 *  game without taking its mouse or keys, so that nobody has to open the menu to see it. */
function PauseRequest({ floating = false }: { floating?: boolean }) {
  const view = useFrontend();
  const request = isPaused(view.waiting) ? null : view.waiting?.request ?? null;
  if (!request)
    return null;
  const canAgree = !view.ticket?.spectator && !request.mine;
  return (
    <div className={'pause-strip' + (floating ? ' over-game' : '')}>
      <span>{request.mine ? f('MatchMenu.PauseAsked', request.votes, request.needed, request.secondsLeft) : f('MatchMenu.PauseAsks', request.name, request.votes, request.needed, request.secondsLeft)}</span>
      {canAgree && <button className="btn secondary" style={{ width: 180, height: 44 }} onClick={() => { frontend.vote('pause'); frontend.close(); engine.focus(); }}>{t('MatchMenu.Agree')}</button>}
    </div>
  );
}

/** A save and exit that a player asked for: every player who plays agrees here, or nothing ends. As PauseRequest. */
function SaveExitRequest({ floating = false }: { floating?: boolean }) {
  const view = useFrontend();
  const request = view.waiting?.saveExit ?? null;
  if (!request)
    return null;
  const canAgree = !view.ticket?.spectator && !request.mine;
  return (
    <div className={'pause-strip' + (floating ? ' over-game' : '')}>
      <span>{request.mine ? f('MatchMenu.SaveExitAsked', request.votes, request.needed, request.secondsLeft)
        : f('MatchMenu.SaveExitAsks', request.name, request.votes, request.needed, request.secondsLeft)}</span>
      {canAgree && <button className="btn secondary" style={{ width: 180, height: 44 }} onClick={() => { frontend.vote('saveExit'); frontend.close(); engine.focus(); }}>{t('MatchMenu.Agree')}</button>}
    </div>
  );
}

/** TheSuperHackers @feature tedovichka 21/12/2026 Asks the game server for a save: the button says when the lobby has the save
 *  (MatchInfo.lastSaveFrame), and asks again after a while. */
function SaveButton() {
  const view = useFrontend();
  const lobbyView = useLobby();
  const matchId = view.ticket?.matchId?.toLowerCase();
  const frame = lobbyView.matches.find((m) => m.id.toLowerCase() === matchId)?.lastSaveFrame ?? 0;
  // The frame of the newest save when the player asked, null while nothing was asked.
  const [askedAt, setAskedAt] = useState<number | null>(null);
  const saved = askedAt !== null && frame !== askedAt;
  useEffect(() => {
    if (askedAt === null)
      return;
    const timer = window.setTimeout(() => setAskedAt(null), saved ? 4000 : 15000);
    return () => window.clearTimeout(timer);
  }, [askedAt, saved]);
  return (
    <button className="btn secondary" style={{ height: 54 }} disabled={askedAt !== null}
      onClick={() => { setAskedAt(frame); frontend.vote('save'); }}>
      {saved ? t('MatchMenu.Saved') : askedAt !== null ? t('MatchMenu.Saving') : t('MatchMenu.SaveGame')}
    </button>
  );
}

function MatchMenu({ mapName, game }: { mapName: string; game?: string }) {
  const view = useFrontend();
  const [confirming, setConfirming] = useState(false);
  const [exiting, setExiting] = useState(false);
  const spectator = !!view.ticket?.spectator;
  // The pause of a minute: asked for here, agreed to in the strip on top, which also floats over the running match.
  const request = isPaused(view.waiting) ? null : view.waiting?.request ?? null;
  const showPause = !spectator && request === null && !view.waiting?.paused;
  // Save and exit: asked for here, agreed to in its strip on top.
  const showSaveExit = !spectator && !view.waiting?.saveExit;
  return (
    <div className="overlay-page">
      <PauseRequest />
      <SaveExitRequest />
      <div className="overlay-grid with-chat">
        <div className="stack" style={{ gap: 6 }}>
          <span className="label" style={{ fontSize: 16 }}>{t('MatchMenu.Title')}</span>
          <span className="h1 ellipsis" style={{ fontSize: 56 }}>{mapName}</span>
          <GameTag game={game} style={{ alignSelf: 'flex-start' }} />
        </div>
        <div className="overlay-main">
          {confirming ? <ConfirmLeave spectator={spectator} onCancel={() => setConfirming(false)} />
            : exiting ? <ConfirmExit onCancel={() => setExiting(false)} /> : (
            <div className="stack" style={{ gap: 14, width: 460 }}>
              <button className="btn primary" style={{ height: 60 }} onClick={() => frontend.close()}>{t('MatchMenu.Continue')}</button>
              <button className="btn secondary" style={{ height: 54 }} onClick={() => frontend.showPage(1)}>{t('Nav.Settings')}</button>
              <button className="btn secondary" style={{ height: 54 }} onClick={() => frontend.showPage(2)}>{t('Col.Players')}</button>
              {showPause && <button className="btn secondary" style={{ height: 54 }} onClick={() => { frontend.vote('pause'); frontend.close(); }}>{t('MatchMenu.RequestPause')}</button>}
              {!spectator && <SaveButton />}
              {showSaveExit && <button className="btn secondary" style={{ height: 54 }} onClick={() => { frontend.vote('saveExit'); frontend.close(); }}>{t('MatchMenu.SaveAndExit')}</button>}
              <button className="btn danger" style={{ height: 54, marginTop: 22 }} onClick={() => setConfirming(true)}>{spectator ? t('MatchMenu.StopWatching') : t('MatchMenu.Surrender')}</button>
              {engine.canQuit && <button className="btn secondary" style={{ height: 54 }} onClick={() => setExiting(true)}>{t('MatchMenu.Exit')}</button>}
              <span className="faint key-hint" style={{ marginTop: 8 }}>{t('Hint.EscReturn')}</span>
            </div>
          )}
        </div>
        <MatchChatPanel />
      </div>
    </div>
  );
}

function ChatLines({ lines, size }: { lines: MatchChatLine[]; size: number }) {
  const list = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (list.current)
      list.current.scrollTop = list.current.scrollHeight;
  }, [lines.length]);
  return (
    <div className="grow scroll" ref={list}>
      {lines.length === 0 && <span className="faint">{t('MatchChat.Empty')}</span>}
      {lines.map((line, i) => (
        <div key={i} style={{ fontSize: size, margin: '3px 0', overflowWrap: 'anywhere' }}>
          <span className="faint" style={{ fontSize: size }}>{line.audience === 'allies' ? t('MatchChat.ToAllies') : line.audience === 'spectators' ? t('MatchChat.ToSpectators') : ''}</span>
          <span className="semibold" style={{ color: line.color }}>{line.from}</span>: {line.text}
        </div>
      ))}
    </div>
  );
}

/** The field of the chat of the match, with Everyone or Allies; Enter sends, and the chat page closes after. */
function ChatInput({ backToGame }: { backToGame: boolean }) {
  const view = useFrontend();
  const [text, setText] = useState('');
  const spectator = !!view.ticket?.spectator;
  const audience = spectator ? t('MatchChat.Spectators') : view.toAllies ? t('MatchChat.Allies') : t('MatchChat.Everyone');
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => input.current?.focus(), []);
  async function send() {
    setText('');
    await frontend.sendLine(text, backToGame);
  }
  return (
    <>
      {!spectator && (
        <div className="row" style={{ gap: 8 }}>
          <button className={'btn pill' + (!view.toAllies ? ' on' : '')} style={{ height: 44, padding: '0 16px', fontSize: 14 }} onClick={() => frontend.setToAllies(false)}>{t('MatchChat.Everyone')}</button>
          <button className={'btn pill' + (view.toAllies ? ' on' : '')} style={{ height: 44, padding: '0 16px', fontSize: 14 }} onClick={() => frontend.setToAllies(true)}>{t('MatchChat.Allies')}</button>
        </div>
      )}
      <input ref={input} className="input grow" value={text} maxLength={300} placeholder={f('MatchChat.Placeholder', audience)}
        onChange={(e) => setText(e.target.value)} onKeyDown={(e) => { if (e.key === 'Enter') { e.preventDefault(); void send(); } }} />
    </>
  );
}

/** MatchChatPanel: the chat beside a page over the match, which stays. */
function MatchChatPanel() {
  const view = useFrontend();
  return (
    <div className="card stack overlay-chat" style={{ padding: '16px 20px', gap: 12 }}>
      <span className="label">{t('MatchChat.Title')}</span>
      <ChatLines lines={view.lines} size={16} />
      <div className="stack" style={{ gap: 12 }}><ChatInput backToGame={false} /></div>
    </div>
  );
}

/**
 * The chat line of the original over the running match: Enter sends and goes back to the game, Esc goes back,
 * Tab writes to everyone or to the allies. The game goes on under it, and shows the lines as they come.
 */
function ChatOverGame() {
  const view = useFrontend();
  const [text, setText] = useState('');
  const spectator = !!view.ticket?.spectator;
  const audience = spectator ? t('MatchChat.Spectators') : view.toAllies ? t('MatchChat.Allies') : t('MatchChat.Everyone');
  const input = useRef<HTMLInputElement>(null);
  useEffect(() => input.current?.focus(), []);
  async function send() {
    await frontend.sendLine(text, true);
  }
  function onKey(event: ReactKeyboardEvent) {
    if (event.key === 'Enter') {
      event.preventDefault();
      void send();
    } else if (event.key === 'Tab' && !spectator) {
      event.preventDefault();
      frontend.setToAllies(!view.toAllies);
    }
  }
  return (
    <div className="chat-over-game">
      <span className={'chat-to' + (view.toAllies && !spectator ? ' allies' : '')}>{audience}:</span>
      <input ref={input} value={text} maxLength={300} onChange={(e) => setText(e.target.value)} onKeyDown={onKey}
        // A click into the game leaves the line, as Esc does.
        onBlur={() => frontend.close()} />
    </div>
  );
}

/** MatchChatView: the chat on Enter, back to the game once a line is sent. */
function MatchChatPage() {
  const view = useFrontend();
  return (
    <div className="overlay-page chat-page" style={{ padding: '56px 96px', display: 'grid', gridTemplateRows: 'auto minmax(0,1fr) auto auto', gap: 20 }}>
      <span className="label" style={{ fontSize: 16 }}>{t('MatchChat.Title')}</span>
      <div className="card stack" style={{ padding: '18px 24px', minHeight: 0 }}><ChatLines lines={view.lines} size={17} /></div>
      <div className="row" style={{ gap: 14 }}><ChatInput backToGame /></div>
      <div className="row" style={{ justifyContent: 'space-between' }}>
        <span className="faint key-hint">{t('MatchChat.Hint')}</span>
        <button className="btn secondary" style={{ width: 320, height: 54 }} onClick={() => frontend.close()}>{t('Common.BackToGame')}</button>
      </div>
    </div>
  );
}

/** A player silent this long shows how long: the clients send every frame, and the status comes once a second. */
const SILENT_SHOWN_MS = 2000;

/**
 * The bars of a connection, 1 to 4, from its loss and jitter of the last seconds; 0 while silent or unmeasured.
 * A steady link still shows a jitter of 10-15 ms: the server reads its socket once a frame, and the client
 * acknowledges with its next frame.
 */
function connectionBars(connection: MatchConnection): number {
  if (connection.silentMs >= SILENT_SHOWN_MS || connection.pingMs === null)
    return 0;
  const jitter = connection.jitterMs ?? 0;
  const loss = connection.lossPercent;
  if (loss < 1 && jitter < 30)
    return 4;
  if (loss < 3 && jitter < 60)
    return 3;
  if (loss < 8 && jitter < 120)
    return 2;
  return 1;
}

/** sinceMs: since the list came, which the silence of a person still silent has grown by. */
function ConnectionCell({ connection, sinceMs }: { connection: MatchConnection; sinceMs: number }) {
  if (connection.silentMs >= SILENT_SHOWN_MS)
    return <span className="bad connection">{f('MatchPlayers.NoAnswer', Math.floor((connection.silentMs + sinceMs) / 1000))}</span>;
  if (connection.pingMs === null)
    return <span />;
  const bars = connectionBars(connection);
  const tip = f('MatchPlayers.ConnectionTip', connection.pingMs, connection.jitterMs ?? 0, connection.lossPercent);
  return (
    <span className="connection" title={tip}>
      <span className={'bars q' + bars} aria-label={tip}>
        {[1, 2, 3, 4].map((n) => <span key={n} className={n <= bars ? 'on' : ''} />)}
      </span>
      <span className="muted">{f('MatchPlayers.Ping', connection.pingMs)}</span>
    </span>
  );
}

const SERVER_GRAPH_WIDTH = 440;
const SERVER_GRAPH_HEIGHT = 64;

/**
 * The game server's logic frames a second over the last minutes, a dashed line at the full speed, and above the graph
 * the last second with the work of its frames. Below the full speed every player's game runs slower. The line and the
 * area under it take the color of the last second: the shape is the history, the color how it is now.
 */
function ServerPerf({ status }: { status: MatchServerStatus | null }) {
  const target = serverTarget(status);
  const samples = status?.samples ?? [];
  const last = samples.length > 0 ? samples[samples.length - 1] : null;
  const width = SERVER_GRAPH_WIDTH;
  const height = SERVER_GRAPH_HEIGHT;
  const targetY = serverTargetY(height);
  const now = last !== null && !last.paused ? serverClass(last.framesPerSecond, target) : 'good';
  const tip = f('MatchPlayers.ServerTip', Math.round(SERVER_GRAPH_SECONDS / 60), Math.round(target));
  return (
    <div className="card server-perf" title={tip}>
      <div className="row" style={{ justifyContent: 'space-between', alignItems: 'baseline', gap: 12 }}>
        <span className="label">{t('MatchPlayers.Server')}</span>
        {last === null ? <span className="faint">{t('MatchPlayers.ServerMeasuring')}</span>
          : last.paused ? <span className="muted">{t('MatchPlayers.ServerPaused')}</span>
          : (
            <span className="server-now">
              <span className={'server-fps ' + now}>{f('MatchPlayers.ServerFps', last.framesPerSecond.toFixed(1))}</span>
              <span className="faint">{f('MatchPlayers.ServerOf', Math.round(target))}</span>
            </span>
          )}
      </div>
      <svg className={'server-graph ' + now} viewBox={`0 0 ${width} ${height}`} preserveAspectRatio="none" role="img" aria-label={tip}>
        {status && samples.length > 0 && <path className="area" d={serverGraphArea(status, width, height)} />}
        <line className="target" x1={0} x2={width} y1={targetY} y2={targetY} />
        {status && samples.length > 0 && <path className="fps" d={serverGraphPath(status, width, height)} />}
      </svg>
      <span className="faint server-work">{last !== null && !last.paused ? f('MatchPlayers.ServerWork', last.workMs.toFixed(1), last.worstMs.toFixed(0)) : ' '}</span>
    </div>
  );
}

function MatchPlayers({ mapName, game }: { mapName: string; game?: string }) {
  const view = useFrontend();
  const [players, setPlayers] = useState<MatchPlayerStatus[]>([]);
  const [server, setServer] = useState<MatchServerStatus | null>(null);
  const [summary, setSummary] = useState('');
  // The silence counts on between the polls, every second.
  const [fetchedAt, setFetchedAt] = useState(0);
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(Date.now()), 1000);
    return () => window.clearInterval(timer);
  }, []);
  const matchId = view.ticket?.matchId;
  useEffect(() => {
    if (!matchId)
      return;
    let live = true;
    const refresh = async () => {
      try {
        const list = await lobby.matchPlayers(matchId);
        if (!live)
          return;
        setPlayers(list);
        setFetchedAt(Date.now());
        const playing = list.filter((p) => p.state === MatchPlayerState.Playing || p.state === MatchPlayerState.Lost).length;
        setSummary(f('MatchPlayers.Summary', playing, list.length));
      } catch (error) {
        if (live)
          setSummary(error instanceof Error ? error.message : String(error));
      }
      try {
        const status = await lobby.matchServer(matchId);
        if (live)
          setServer(status);
      } catch {
        // A lobby before the graph of the server: the page goes without it.
      }
    };
    void refresh();
    const timer = window.setInterval(refresh, 2000);
    return () => {
      live = false;
      window.clearInterval(timer);
    };
  }, [matchId]);
  const out = (p: MatchPlayerStatus) => p.state === MatchPlayerState.Defeated || p.state === MatchPlayerState.Left;
  const rows = [...players].sort((a, b) => (a.team < 0 ? 1e9 : a.team) - (b.team < 0 ? 1e9 : b.team) || Number(out(a)) - Number(out(b)));
  return (
    <div className="overlay-page players-page" style={{ padding: '56px 96px', display: 'grid', gridTemplateRows: 'auto minmax(0,1fr) auto', gap: 32 }}>
      <div className="row" style={{ justifyContent: 'space-between', alignItems: 'flex-start', gap: 32, flexWrap: 'wrap' }}>
        <div className="stack" style={{ gap: 6, minWidth: 0, flex: '1 1 360px' }}>
          <span className="label" style={{ fontSize: 16 }}>{t('MatchPlayers.Title')}</span>
          <span className="h1 ellipsis" style={{ fontSize: 56 }}>{mapName}</span>
          <div className="row" style={{ gap: 12, minWidth: 0 }}>
            <GameTag game={game} style={{ flex: 'none' }} />
            <span className="muted ellipsis">{summary}</span>
          </div>
        </div>
        <ServerPerf status={server} />
      </div>
      <div className="card scroll" style={{ padding: 0, alignSelf: 'start', maxHeight: '100%' }}>
        {rows.map((p, i) => (
          <div key={i} className="player-row">
            <span style={{ background: colorOf(p.color, gameOf(game)), alignSelf: 'stretch' }} />
            <span className={'semibold' + (out(p) ? ' muted' : '')} style={{ fontSize: 18, marginInlineStart: 10 }}>{p.bot !== null ? botName(p.bot) : p.name}</span>
            <span className="muted ellipsis">{p.army === Army.Random ? t('Common.Random') : armyName(p.army, gameOf(game))}</span>
            <span className="muted">{p.team < 0 ? t('MatchPlayers.NoTeam') : f('MatchPlayers.Team', p.team + 1)}</span>
            {p.connection && !out(p) ? <ConnectionCell connection={p.connection} sinceMs={Math.max(0, now - fetchedAt)} /> : <span />}
            <span className={out(p) ? 'faint' : p.state === MatchPlayerState.Lost ? 'bad' : ''} style={{ textAlign: 'end', fontSize: 16 }}>
              {p.state === MatchPlayerState.Defeated ? t('MatchPlayers.Defeated') : p.state === MatchPlayerState.Lost ? t('MatchPlayers.Lost')
                : p.state === MatchPlayerState.Left ? t('MatchPlayers.Left') : t('MatchPlayers.Playing')}
            </span>
          </div>
        ))}
      </div>
      <div className="row" style={{ justifyContent: 'space-between' }}>
        <span className="faint key-hint">{t('Hint.EscBackToGame')}</span>
        <button className="btn primary" style={{ width: 320, height: 60 }} onClick={() => frontend.close()}>{t('Common.BackToGame')}</button>
      </div>
    </div>
  );
}

/** voteWaitSeconds: what a vote to wait adds, as the lobby set the game server; a minute from lobbies before it said. */
function WaitingRow({ player, canVote, voteWaitSeconds }: { player: WaitingPlayer; canVote: boolean; voteWaitSeconds: number }) {
  const canKick = canVote && !player.myKick && player.votesNeeded > 0;
  // A vote to wait adds its time at any time while the game waits (servers up to 96a39577 took it only in the last minute).
  const waitOffered = canVote;
  const canWait = waitOffered && !player.myWait && player.waitNeeded > 0;
  return (
    <div className="waiting-row">
      <span style={{ background: player.color, alignSelf: 'stretch' }} />
      <div className="stack" style={{ gap: 2, marginInlineStart: 10, minWidth: 0 }}>
        <span className="semibold ellipsis" style={{ fontSize: 20 }}>{player.name}</span>
        <span className="bad" style={{ fontSize: 14 }}>{t('Waiting.Lost')}</span>
        <span className="faint" style={{ fontSize: 13 }}>{f('Waiting.Waited', clock(player.waited))}</span>
      </div>
      <span className="semibold" style={{ fontSize: 22, textAlign: 'end' }}>{f('Waiting.Left', clock(player.secondsLeft))}</span>
      {canVote ? (
        <div className="row" style={{ gap: 12, justifyContent: 'flex-end' }}>
          {waitOffered && <button className="btn secondary" style={{ width: 210 }} disabled={!canWait} onClick={() => frontend.vote('wait', player.index)}>{f('Waiting.Wait', player.waitVotes, player.waitNeeded, voteWaitSeconds)}</button>}
          <button className="btn secondary" style={{ width: 190 }} disabled={!canKick} onClick={() => frontend.vote('kick', player.index)}>{f('Waiting.Kick', player.kickVotes, player.votesNeeded)}</button>
        </div>
      ) : <span />}
    </div>
  );
}

/** MatchWaitingView: the match stands still for players who lost the connection, or for a pause. */
function MatchWaiting() {
  const view = useFrontend();
  const [confirming, setConfirming] = useState(false);
  const state = view.waiting;
  if (!state)
    return null;
  const paused = state.paused;
  // The pause of a solo match lasts until its player goes on: the server keeps it a day at most, no countdown.
  const note = paused ? (state.solo ? f('Waiting.PausedSolo', paused.name) : f('Waiting.Paused', paused.name, clock(paused.secondsLeft)))
    : state.canVote ? t('Waiting.Text') : t('Waiting.Spectator');
  const showResume = !!paused && state.canVote;
  // While the game waits, the players may also save and exit: asked for and agreed to as in the menu.
  const showSaveExit = state.canVote && !state.saveExit;
  return (
    <div className="overlay-page">
      <SaveExitRequest />
      <div className="overlay-grid with-chat" style={{ gridTemplateRows: 'auto minmax(0,1fr) auto', columnGap: 40 }}>
        <div className="stack" style={{ gap: 6 }}>
          <span className="label" style={{ fontSize: 16 }}>{state.players.length === 0 && paused ? t('Waiting.PauseTitle') : t('Waiting.Title')}</span>
          <span className="h1" style={{ fontSize: 56 }}>{t('Waiting.Headline')}</span>
          <span className="muted" style={{ fontSize: 17 }}>{note}</span>
        </div>
        <div style={{ minHeight: 0 }}>
          {state.players.length > 0 && (
            <div className="card scroll" style={{ padding: 0, maxHeight: '100%' }}>
              {state.players.map((p) => <WaitingRow key={p.index} player={p} canVote={state.canVote} voteWaitSeconds={view.ticket?.voteWaitSeconds || 60} />)}
            </div>
          )}
        </div>
        {confirming ? <ConfirmLeave spectator={!state.canVote} onCancel={() => setConfirming(false)} /> : (
          <div className="row" style={{ gap: 14 }}>
            <button className="btn danger" style={{ width: 240, height: 60 }} onClick={() => setConfirming(true)}>{state.canVote ? t('MatchMenu.Surrender') : t('MatchMenu.StopWatching')}</button>
            <span className="grow" />
            {showResume && <button className="btn primary" style={{ width: 260, height: 60 }} disabled={paused?.mine} onClick={() => frontend.vote('resume')}>{f('Waiting.Resume', paused!.votes, paused!.needed)}</button>}
            {showSaveExit && <button className="btn secondary" style={{ width: 240, height: 60 }} onClick={() => frontend.vote('saveExit')}>{t('MatchMenu.SaveAndExit')}</button>}
            <button className="btn secondary" style={{ width: 240, height: 60 }} onClick={() => frontend.showPage(1)}>{t('Nav.Settings')}</button>
          </div>
        )}
        <MatchChatPanel />
      </div>
    </div>
  );
}
