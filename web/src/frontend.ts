// The lobby over the running match, as GameFrontend of the desktop client: the game asks for the pages
// of the lobby (the menu on Esc, the chat on Enter, the players, the settings), tells the pauses and
// the players it waits for, how far the load is and its settings; the lobby answers with the overlay,
// the votes, the surrender, the chat lines to show and the settings. The messages and their bytes are
// those of LobbyFrontend.h of the game; in the browser they go through window.commanders of the engine
// page instead of a socket, and the lobby is HTML over the canvas instead of pictures streamed to it.
import { flushSync } from 'react-dom';
import { Channels, type ChatMessage, type GameTicket } from './contracts';
import { engine } from './engine';
import { lobby } from './lobby';
import { siteVersion } from './siteVersion';

const ToGameLeaveMatch = 4;
// 0 the match is in front; 1 a page covers it, which takes the mouse and the keys, and the game is
// silent; 2 the same, but the game stays audible, for the settings, so that the volumes can be heard.
const ToGameOverlay = 5;
const ToGameSettings = 6;
const ToGameSurrender = 7;
const ToGameChat = 8;
const ToGameVote = 9;
// The native client: the device pixels of a CSS pixel of this page (u16, hundredths), in which the game draws what the page
// floats over the canvas in the browser (the chat line, the strips of a pause and of the benchmark).
const ToGamePixelRatio = 13;

const ToLobbyMatchEnded = 7;
// The first byte of ToLobbyMatchEnded (MatchEnd of LobbyFrontend.cpp): 0 the match ended, 1 it could not start, 2 the data
// of the game, 3 the rate of the logic, 4 the protocol. After 0 the native shell's engine says how (MatchEndedHow).
const MatchEndNormal = 0;
const MatchEndedConnectionLost = 1;
const MatchEndedSurrendered = 3;
const ToLobbyShowPage = 9;
const ToLobbySettings = 10;
const ToLobbyLoading = 11;
const ToLobbyWaiting = 12;
// The native client: a line that the player wrote in the game's own chat line over the match (u8 flags: 1 the allies).
const ToLobbyChat = 13;

/** The pages of the lobby that the player opens from a running match, by their numbers in the protocol. */
export const GamePage = { Settings: 1, Players: 2, Menu: 3, ChatEveryone: 4, ChatAllies: 5 } as const;
export type GamePage = (typeof GamePage)[keyof typeof GamePage];

/** A player whom the paused match waits for, and the votes about him. */
export interface WaitingPlayer {
  index: number; secondsLeft: number; kickVotes: number; waitVotes: number; votesNeeded: number;
  myKick: boolean; myWait: boolean; waitNeeded: number; waited: number; color: string; name: string;
}

/** A pause that a player asked for, or the one the players agreed to. */
export interface PauseVote { by: number; name: string; secondsLeft: number; votes: number; needed: number; mine: boolean }

/** solo: the pause of a match of one human against bots, which lasts until he goes on; its secondsLeft are how long the
 *  server keeps the match at most (a day), no countdown to show. */
export interface WaitingState {
  canVote: boolean; players: WaitingPlayer[]; request: PauseVote | null; paused: PauseVote | null; solo: boolean;
  /** A save and exit that a player asks for: every player who plays must agree, then the match ends as saved. */
  saveExit: PauseVote | null;
}

export const isPaused = (state: WaitingState | null) => !!state && (state.players.length > 0 || state.paused !== null);

export type OverlayPage = 'menu' | 'settings' | 'players' | 'chat' | 'waiting';

export interface MatchChatLine { from: string; text: string; audience: 'everyone' | 'allies' | 'spectators'; color: string }

export interface FrontendView {
  /** The overlay of the lobby over the match, null while the match shows. */
  page: OverlayPage | null;
  /** The chat page writes to the allies. */
  toAllies: boolean;
  /** The chat is the line of the original over the running match, not a page that covers it. */
  chatOverGame: boolean;
  waiting: WaitingState | null;
  /** The settings of the game as it sent them. */
  settings: Record<string, number>;
  /** How far the load of the match is, 0 to 100, 101 once it shows; -1 before the game says. */
  loadPercent: number;
  lines: MatchChatLine[];
  /** The ticket of the match that the engine plays. */
  ticket: GameTicket | null;
  /** The engine is on the start of the ticket's match: from the ticket taken until the engine says the match started, ended
   *  or failed. A page of before an update of the site loads again only after it (App), as after a match that runs. */
  launching: boolean;
  /** The server refused the data of the game: the checksum of the server's data, then of this game's. */
  dataRejected: [number, number] | null;
  /** The player goes back into his match once the engine is up (Shell): the engine page loaded again at the rate
   *  of the server's logic, or lost the connection to the server, which had dropped it. */
  rejoinWhenReady: boolean;
}

const text = new TextDecoder();
const bytes = new TextEncoder();

function parsePause(line: string): PauseVote | null {
  const f = line.split('\t');
  if (f.length < 6 || f.slice(0, 5).some((v) => Number.isNaN(Number(v))))
    return null;
  return { by: Number(f[0]), secondsLeft: Number(f[1]), votes: Number(f[2]), needed: Number(f[3]), mine: Number(f[4]) !== 0, name: f.slice(5).join('\t') };
}

/** ParseWaiting of GameFrontend: "vote=1", then a line for each player, request=, saveexit= and paused=, solo=1 for a solo pause. */
function parseWaiting(payload: Uint8Array): WaitingState | null {
  const lines = text.decode(payload).split('\n').filter((l) => l.length > 0);
  if (lines.length < 2)
    return null;
  const players: WaitingPlayer[] = [];
  let request: PauseVote | null = null;
  let paused: PauseVote | null = null;
  let saveExit: PauseVote | null = null;
  let solo = false;
  for (const line of lines.slice(1)) {
    if (line === 'solo=1') {
      solo = true;
      continue;
    }
    if (line.startsWith('request=')) {
      request = parsePause(line.slice('request='.length));
      continue;
    }
    if (line.startsWith('paused=')) {
      paused = parsePause(line.slice('paused='.length));
      continue;
    }
    if (line.startsWith('saveexit=')) {
      saveExit = parsePause(line.slice('saveexit='.length));
      continue;
    }
    const f = line.split('\t');
    if (f.length < 10 || f.slice(0, 8).some((v) => Number.isNaN(Number(v))))
      continue;
    const mine = Number(f[5]);
    players.push({
      index: Number(f[0]), secondsLeft: Number(f[1]), kickVotes: Number(f[2]), waitVotes: Number(f[3]), votesNeeded: Number(f[4]),
      myKick: (mine & 1) !== 0, myWait: (mine & 2) !== 0, waitNeeded: Number(f[6]), waited: Number(f[7]), color: f[8], name: f.slice(9).join('\t'),
    });
  }
  return players.length === 0 && request === null && paused === null && saveExit === null ? null
    : { canVote: lines[0] === 'vote=1', players, request, paused, solo, saveExit };
}

function parseSettings(payload: Uint8Array): Record<string, number> {
  const settings: Record<string, number> = {};
  for (const line of text.decode(payload).split('\n')) {
    const equals = line.indexOf('=');
    const value = Number(line.slice(equals + 1));
    if (equals > 0 && Number.isInteger(value))
      settings[line.slice(0, equals)] = value;
  }
  return settings;
}

export class Frontend {
  private view: FrontendView = { page: null, toAllies: false, chatOverGame: false, waiting: null, settings: {}, loadPercent: -1, lines: [], ticket: null, launching: false, dataRejected: null, rejoinWhenReady: false };
  private readonly listeners = new Set<() => void>();
  /** Where the overlay goes back to when its page closes: a page over the waiting one returns to it. */
  private returnTo: OverlayPage | null = null;

  get = () => this.view;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  private set(change: Partial<FrontendView>) {
    this.view = { ...this.view, ...change };
    for (const listener of this.listeners)
      listener();
  }

  private send(kind: number, payload: Uint8Array = new Uint8Array(0)) {
    engine.frontendSend(kind, payload);
  }

  /** A match of the engine begins: its ticket, and a chat of its own. */
  matchStarting(ticket: GameTicket) {
    this.returnTo = null;
    this.leftOnPurpose = null;
    this.surrenderedMatch = null;
    this.set({ ticket, launching: true, page: null, waiting: null, loadPercent: -1, lines: [], dataRejected: null });
  }

  /** A message of the game to the lobby. */
  receive(kind: number, payload: Uint8Array) {
    switch (kind) {
      case ToLobbySettings:
        this.set({ settings: parseSettings(payload) });
        break;
      case ToLobbyShowPage:
        if (this.view.ticket && payload.length >= 1)
          this.showPage(payload[0] as GamePage);
        break;
      case ToLobbyWaiting:
        if (this.view.ticket)
          this.waitingChanged(parseWaiting(payload));
        break;
      case ToLobbyLoading:
        if (payload.length >= 1)
          this.set({ loadPercent: Math.min(payload[0], 101) });
        break;
      case ToLobbyChat: {
        const ticket = this.view.ticket;
        const message = text.decode(payload.subarray(1)).trim();
        if (ticket && payload.length >= 1 && message) {
          const allies = (payload[0] & 1) !== 0 && !ticket.spectator;
          void lobby.run(() => lobby.sendChat(allies ? Channels.team(ticket.matchId) : Channels.match(ticket.matchId), message));
        }
        break;
      }
      case ToLobbyMatchEnded: {
        // The end of the match the engine was in. One that comes once the lobby has begun the next match is of the match
        // before, and leaves the ticket of the new one: without it the menu (Esc) and the waiting panel of the new match
        // never showed (vs, finding N, a later match of the same tab).
        if (this.ofAnotherMatch(this.engineMatchId))
          break;
        const view = new DataView(payload.buffer, payload.byteOffset, payload.byteLength);
        const rejected: [number, number] | null = payload[0] === 2 && payload.length >= 9 ? [view.getUint32(1, true), view.getUint32(5, true)] : null;
        // The player's own match that ended (MATCH_END_NORMAL, and for the native shell not by a lost connection, after which
        // it joins again): its results page waits for the server's ending, which comes a second or a few later, rather
        // than the lobby showing until then (SURRENDER put the player in the lobby, the results after). A match
        // that could not start, or that the engine left for another rate or protocol, has no ending to wait for.
        const ticket = this.view.ticket;
        const how = payload[0] === MatchEndNormal && payload.length >= 2 ? payload[1] : -1;
        if (ticket && !ticket.spectator && payload[0] === MatchEndNormal && how !== MatchEndedConnectionLost)
          lobby.awaitResult(ticket, this.surrenderedMatch === ticket.matchId || how === MatchEndedSurrendered);
        this.returnTo = null;
        this.set({ page: null, waiting: null, loadPercent: -1, ticket: null, launching: false, dataRejected: rejected });
        break;
      }
    }
  }

  /** The page of the engine says that its match ended. A server that refused the data of the game is
   *  told here too: the engine stands still at once, before its own message of the end goes out. */
  matchEnded(detail: unknown) {
    const end = detail as { reason?: string; serverChecksum?: string; dataChecksum?: string; matchId?: string } | null;
    // The end of a match before the one the lobby has begun touches nothing of the new one: the page names the match.
    if (this.ofAnotherMatch(end?.matchId))
      return;
    // The start of the match is over, whichever way it ended.
    if (this.view.launching)
      this.set({ launching: false });
    // Another rate of the logic: the engine page loads again at the server's by itself, and the match goes on. A
    // connection that the server dropped: the match goes on with a new hello, as BACK TO GAME would give.
    // A link that the server closed after the player surrendered or left is the end of his match, not a loss: the match
    // is the ticket's, or the one whose results page waits, when the engine's own end of the match came first.
    const matchId = this.view.ticket?.matchId ?? lobby.get().awaitingResult?.ticket.matchId;
    const onPurpose = this.leftOnPurpose !== null && this.leftOnPurpose === matchId;
    if (end?.reason === 'frameRate' || (end?.reason === 'connectionLost' && !onPurpose)) {
      // The match goes on: no results page waits for an ending, the lobby offers the way back.
      lobby.cancelAwaitResult();
      this.returnTo = null;
      this.set({ page: null, waiting: null, loadPercent: -1, ticket: null, launching: false, rejoinWhenReady: true });
      return;
    }
    // Another protocol: the page is older than the servers, and loads again (App) once the site says it has a newer build.
    // A match of another build is joined with its own engine page (ticketPin), so a page as new as the site's would only load
    // the same engine again, and again: it does not.
    if (end?.reason === 'protocol') {
      lobby.cancelAwaitResult();
      void siteVersion.check();
      return;
    }
    // The end of the player's own match in the browser, whose engine page tells it only here (no ToLobbyMatchEnded
    // comes): its results page waits for the server's ending. The native shell's engine said it before, and the ticket
    // is gone by now. A lost link here is one after SURRENDER or a leave, the end of his match.
    const ticket = this.view.ticket;
    const ended = end?.reason === 'surrendered' || end?.reason === 'left' || end?.reason === 'normal' || end?.reason === 'connectionLost';
    if (ticket && !ticket.spectator && ended)
      lobby.awaitResult(ticket, end?.reason === 'surrendered' || this.surrenderedMatch === ticket.matchId);
    if (end?.reason !== 'rejected')
      return;
    const checksum = (hex?: string) => parseInt(hex ?? '0', 16) >>> 0;
    this.returnTo = null;
    this.set({ page: null, waiting: null, loadPercent: -1, ticket: null, launching: false, dataRejected: [checksum(end.serverChecksum), checksum(end.dataChecksum)] });
  }

  /** The match the engine started last, as its page said; null before any or with a page that does not say. */
  private engineMatchId: string | null = null;

  /** The engine started a match: the ends it tells from now on are of this one. */
  engineMatchStarted(detail: unknown) {
    const id = (detail as { matchId?: string } | null)?.matchId;
    this.engineMatchId = id ? id.toLowerCase() : null;
    if (this.view.launching)
      this.set({ launching: false });
  }

  /** The start of the ticket's match failed: the engine did not take it, or the start threw before (Shell). */
  launchFailed() {
    if (this.view.launching)
      this.set({ launching: false });
  }

  /** Whether an end of the engine's match (of matchId) is of another match than the ticket the lobby has now. */
  private ofAnotherMatch(matchId: string | null | undefined): boolean {
    const ticket = this.view.ticket?.matchId?.toLowerCase();
    return !!ticket && !!matchId && matchId.toLowerCase() !== ticket;
  }

  /**
   * The Chat key of the fingers over the running match: the line over the game, drawn at once and given the focus within
   * the touch, as a phone or a tablet shows the keyboard of its screen only for a focus that a touch makes (Enter through
   * the game would come a frame later). False over a page, where the key is not shown, and where the line is not drawn,
   * as in a benchmark: the key then goes to the game as Enter.
   */
  chatByTouch(): boolean {
    if (this.view.page !== null)
      return false;
    flushSync(() => this.showPage(GamePage.ChatEveryone));
    const line = document.querySelector<HTMLInputElement>('.chat-over-game input');
    if (!line) {
      this.set({ page: null, chatOverGame: false });
      return false;
    }
    line.focus();
    return true;
  }

  /** OnGamePageRequested: a page over the match, the game stops taking the mouse and the keys. */
  showPage(page: GamePage) {
    const overlay: OverlayPage = page === GamePage.Players ? 'players' : page === GamePage.Menu ? 'menu'
      : page === GamePage.ChatEveryone || page === GamePage.ChatAllies ? 'chat' : 'settings';
    if (this.returnTo === null)
      this.returnTo = this.view.page === 'waiting' ? 'waiting' : null;
    this.set({ toAllies: page === GamePage.ChatAllies && !this.view.ticket?.spectator });
    // Enter in the running match: a line to write over the game, as in the original, while the game goes on and
    // keeps the mouse; the keys go to the line. Over another page or the pause, the chat is a page as before.
    if (overlay === 'chat' && this.view.page === null) {
      this.set({ page: 'chat', chatOverGame: true });
      return;
    }
    this.set({ chatOverGame: false });
    this.cover(overlay);
  }

  /** A page over the match: the game silent under it, but under the settings, whose volumes are heard. */
  private cover(page: OverlayPage) {
    this.set({ page });
    this.send(ToGameOverlay, new Uint8Array([page === 'settings' ? 2 : 1]));
  }

  /** OnGameWaiting: the page of the pause covers the match while it stands still. */
  private waitingChanged(state: WaitingState | null) {
    this.set({ waiting: state });
    if (!isPaused(state)) {
      if (this.view.page === 'waiting')
        this.close();
      if (this.returnTo === 'waiting')
        this.returnTo = null;
      return;
    }
    if (this.view.page === null) {
      this.cover('waiting');
    } else if (this.view.page !== 'waiting') {
      this.returnTo = 'waiting';
    }
  }

  /** CloseOverlay: back to the match, or to the page of the pause while it lasts. */
  close() {
    if (this.view.page === null)
      return;
    if (isPaused(this.view.waiting) && this.view.page !== 'waiting') {
      this.returnTo = null;
      this.cover('waiting');
      return;
    }
    this.returnTo = null;
    this.set({ page: null, chatOverGame: false });
    this.send(ToGameOverlay, new Uint8Array([0]));
    engine.focus();
  }

  /** Esc in the lobby over the match: back, but not from the page of a frozen match. */
  escape() {
    if (this.view.page !== null && this.view.page !== 'waiting')
      this.close();
  }

  /** The player is back in his match, or it is over. */
  /** The engine loads again in a match, as for another renderer: once it is up, the player goes back into the match. */
  rejoinAfterRestart() {
    lobby.cancelAwaitResult();
    this.returnTo = null;
    this.set({ page: null, waiting: null, loadPercent: -1, ticket: null, launching: false, rejoinWhenReady: true });
  }

  rejoined() {
    this.set({ rejoinWhenReady: false });
  }

  /**
   * The account's lobby went to another window or app, which plays the match now (App): nothing of the match stays over
   * this page, and it does not go back into it by itself.
   */
  matchGone() {
    lobby.cancelAwaitResult();
    this.returnTo = null;
    this.set({ page: null, waiting: null, loadPercent: -1, ticket: null, launching: false, rejoinWhenReady: false });
  }

  /** USE HERE, CONTINUE HERE (Elsewhere): once this page has the lobby and its engine is up, back into the account's match, if one plays. */
  rejoinAfterTakeover() {
    this.set({ rejoinWhenReady: true });
  }

  /** The match that the player surrendered or left, or that the lobby ended: its lost link is no reason to go back. */
  private leftOnPurpose: string | null = null;
  /** The match that the player surrendered: its results page says DEFEAT while it waits for the ending. */
  private surrenderedMatch: string | null = null;

  surrender() {
    this.leftOnPurpose = this.view.ticket?.matchId ?? null;
    this.surrenderedMatch = this.leftOnPurpose;
    this.send(ToGameSurrender);
    this.close();
  }

  leaveMatch() {
    this.leftOnPurpose = this.view.ticket?.matchId ?? null;
    this.send(ToGameLeaveMatch);
  }

  /** The native client: the game draws its lines over the match in the sizes of this page (ToGamePixelRatio). */
  sendPixelRatio() {
    const ratio = Math.min(400, Math.max(50, Math.round((window.devicePixelRatio || 1) * 100)));
    this.send(ToGamePixelRatio, new Uint8Array([ratio & 0xff, ratio >> 8]));
  }

  /** A vote of the player to the game server (EngineVote of the engine); 'save' asks for a save of the game, 'saveExit' asks to
   *  save and end the match as saved, or agrees to it. */
  vote(kind: 'kick' | 'wait' | 'pause' | 'resume' | 'save' | 'saveExit', playerIndex = -1) {
    const code = kind === 'kick' ? 0 : kind === 'wait' ? 1 : kind === 'pause' ? 2 : kind === 'resume' ? 3 : kind === 'save' ? 4 : 5;
    this.send(ToGameVote, new Uint8Array([code, playerIndex & 0xff]));
  }

  /**
   * The engine starts again (another renderer, a benchmark, a page that loads it anew): what the engine before it said of its
   * settings is no longer what runs, and the settings of the account go to the new one once it has said its own.
   */
  forgetGameSettings() {
    if (Object.keys(this.view.settings).length > 0)
      this.set({ settings: {} });
  }

  applySettings(settings: Record<string, number>) {
    this.set({ settings: { ...settings } });
    this.send(ToGameSettings, bytes.encode(Object.entries(settings).map(([k, v]) => `${k}=${Math.round(v)}\n`).join('')));
  }

  /** The player's own hotkeys to the game (customHotkeys.ts): a text, which the game marks in its texts at once. */
  applyHotkeyCustom(text: string) {
    this.send(ToGameSettings, bytes.encode(`HotkeyCustom=${text}\n`));
  }

  /** One setting to the game, the others as the game has them: the hotkey scheme of the game the engine runs (Shell.tsx). */
  applySetting(key: string, value: number) {
    this.set({ settings: { ...this.view.settings, [key]: value } });
    this.send(ToGameSettings, bytes.encode(`${key}=${Math.round(value)}\n`));
  }

  setToAllies(toAllies: boolean) {
    this.set({ toAllies });
  }

  /**
   * A line the player wrote in the match: to the chat of the allies or of everyone (a spectator's to everyone, which
   * only spectators read). back: the line leaves the chat, which closes first, so that the game has the keys at once.
   * Nothing goes without a match or a line.
   */
  async sendLine(text: string, back: boolean) {
    const ticket = this.view.ticket;
    const message = text.trim();
    if (back)
      this.close();
    if (ticket && message)
      await lobby.run(() => lobby.sendChat(this.view.toAllies && !ticket.spectator ? Channels.team(ticket.matchId) : Channels.match(ticket.matchId), message));
  }

  /** A line of the chat of the match: kept for the pages, and shown in the game as on the desktop. */
  chat(message: ChatMessage, colorOf: (name: string) => string | null) {
    const ticket = this.view.ticket;
    if (!ticket)
      return;
    const everyone = message.channel === Channels.match(ticket.matchId);
    const team = message.channel === Channels.team(ticket.matchId);
    if (!everyone && !team)
      return;
    // Players never read spectators, so a writer who does not play is a spectator.
    const color = colorOf(message.from);
    const spectators = color === null;
    const line: MatchChatLine = { from: message.from, text: message.text, audience: spectators ? 'spectators' : team ? 'allies' : 'everyone', color: color ?? '#A3ADBA' };
    this.set({ lines: [...this.view.lines, line].slice(-200) });
    const encoded = bytes.encode(message.from + '\n' + message.text);
    const payload = new Uint8Array(encoded.length + 1);
    payload[0] = (team ? 1 : 0) | (spectators ? 2 : 0);
    payload.set(encoded, 1);
    this.send(ToGameChat, payload);
  }
}

export const frontend = new Frontend();

engine.onFrontend = (kind, payload) => frontend.receive(kind, payload);
engine.onMatchEnded = (detail) => frontend.matchEnded(detail);
engine.onMatchStarted = (detail) => frontend.engineMatchStarted(detail);
engine.onMatchFailed = () => frontend.launchFailed();
engine.onTouchChat = () => frontend.chatByTouch();

// The dev server lets the pages over a match be looked at without a server: window.__frontend.showPage(3).
if (import.meta.env.DEV)
  (window as unknown as { __frontend: Frontend }).__frontend = frontend;
