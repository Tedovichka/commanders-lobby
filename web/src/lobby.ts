// The connection to the lobby: its REST routes, its SignalR hub, and what the page shows of it, as
// LobbyApi and ShellViewModel of the desktop client keep it.
import { HubConnection, HubConnectionBuilder, HubConnectionState, LogLevel } from '@microsoft/signalr';
import {
  Channels, HubQuery, Routes,
  type AuthResponse, type BannedPlayer, type BotDifficulty, type ChatMessage, type CreateRoomRequest, type ErrorResponse, type GameInfo, type GameTicket,
  type LobbyState, type MapInfo, type MatchInfo, type MatchPlayerStatus, type MatchResult, type MatchServerStatus, type RegionInfo, type RoomInfo,
  type RecentPlay, type ReplayPage, type RoomSettings, type SavedGameInfo, type ServerCapacity, type SlotChange, type UserProfile, isOpenChannel,
} from './contracts';
import { errorText, f, t } from './text';
import { loadedBuild, siteVersion } from './siteVersion';

export class LobbyError extends Error {
  readonly code: string;

  constructor(code: string, message: string) {
    super(message);
    this.code = code;
  }
}

/** elsewhere: the account's lobby is in another window or app (LobbyView.elsewhere), and this page connects no more by itself. */
export type Phase = 'starting' | 'signedOut' | 'connecting' | 'online' | 'reconnecting' | 'elsewhere';

/** Where the account's lobby is when this page does not have it: another client has it, or plays the account's match. */
export type Elsewhere = 'lobby' | 'match';

export interface LobbyView {
  phase: Phase;
  me: UserProfile | null;
  online: string[];
  rooms: RoomInfo[];
  matches: MatchInfo[];
  myRoom: RoomInfo | null;
  /** The match that the player is in, to go back to. */
  activeGame: GameTicket | null;
  /** When the server stops waiting for the player to come back, in ms of Date.now(). */
  rejoinUntil: number;
  servers: ServerCapacity | null;
  chat: Record<string, ChatMessage[]>;
  /** The lines of each open channel that came while the player looked at another one. */
  unread: Record<string, number>;
  /** What the player played last, which the lobby offers first; null until it came. */
  recent: RecentPlay | null;
  /** The maps the player marked in the choice of a map, the latest last. */
  favorites: string[];
  /** The saved games of the player's matches, newest first. */
  saved: SavedGameInfo[];
  /** The players whom the player banned from his rooms and his chat, the latest first. */
  bans: BannedPlayer[];
  /** The ticket of a match that starts now, for the engine. */
  starting: GameTicket | null;
  result: MatchResult | null;
  /** The player's match that the engine left before its ending came from the server: its results page shows, waiting
   *  for the ending, rather than the lobby for the seconds until it comes; null when nothing is awaited. */
  awaitingResult: AwaitedResult | null;
  /** A notice above the page, as an error of a call. */
  notice: string;
  /** Why the page shows that the lobby is in another window or app, from SignedInElsewhere or PlayingElsewhere until it
   *  takes the lobby back (takeOver); null while it has it. */
  elsewhere: Elsewhere | null;
  maps: MapInfo[];
  regions: RegionInfo[];
  /** The games of the lobby, with how many played them this week; who plays them now comes from the rooms and matches. */
  games: GameInfo[];
}

const CHAT_KEPT = 200;
/** How long the results page waits for the ending of a match that the engine left (awaitResult); it comes in 1–3 s. */
const RESULT_WAIT_MS = 15000;

/** The player's match whose ending the results page waits for: its ticket, and whether he surrendered (his DEFEAT). */
export interface AwaitedResult { ticket: GameTicket; surrendered: boolean }

/** Whether two ids name the same match: the engine's page and the lobby may write a GUID in other cases. */
const sameMatch = (a: string, b: string) => a.toLowerCase() === b.toLowerCase();
const TOKEN_KEY = 'commanders.token';

/** How the page connects to the hub (HubQuery of the service): it opens, its player takes the lobby, or its link came back. */
type Connect = typeof HubQuery.open | typeof HubQuery.take | typeof HubQuery.resume;

const PAGE_KEY = 'commanders.page';

/**
 * The id of this page for the hub, by which the lobby keeps one client of an account at a time (ActiveClients of the
 * service): the page or app that opened last has the lobby. A reload of the page keeps the id, in the session storage
 * of its tab, so that a page that loads again in a match is the same client; a page opened anew takes another.
 */
const pageId = (() => {
  const fresh = () => Array.from(crypto.getRandomValues(new Uint8Array(12)), (b) => b.toString(16).padStart(2, '0')).join('');
  try {
    const navigation = performance.getEntriesByType('navigation')[0] as PerformanceNavigationTiming | undefined;
    const kept = navigation?.type === 'reload' ? window.sessionStorage.getItem(PAGE_KEY) : null;
    const id = kept && /^[0-9a-f]{24}$/.test(kept) ? kept : fresh();
    window.sessionStorage.setItem(PAGE_KEY, id);
    return id;
  } catch {
    // No storage: each load of the page is a client of its own.
    return fresh();
  }
})();

/** The address of the hub for a connection: the build of this page (SiteBuild of the service), its id and how it connects. */
const hubUrl = (connect: Connect) => new URL(`${Routes.hub}?build=${encodeURIComponent(loadedBuild ?? '')}`
  + `&${HubQuery.client}=${pageId}&${HubQuery.connect}=${connect}`, window.location.href).href;

function storage(remember: boolean): Storage | null {
  try {
    return remember ? window.localStorage : window.sessionStorage;
  } catch {
    return null;
  }
}

function storedToken(): string | null {
  for (const remember of [true, false]) {
    try {
      const token = storage(remember)?.getItem(TOKEN_KEY);
      if (token)
        return token;
    } catch {
      // A browser without storage signs in each time.
    }
  }
  return null;
}

function storeToken(token: string | null, remember: boolean) {
  for (const kind of [true, false]) {
    try {
      const place = storage(kind);
      if (token && kind === remember)
        place?.setItem(TOKEN_KEY, token);
      else
        place?.removeItem(TOKEN_KEY);
    } catch {
      // Nothing kept: the next visit signs in again.
    }
  }
}

/** The code and text of a HubException of the lobby: "…HubException: code: message". */
function hubError(error: unknown): LobbyError {
  const text = error instanceof Error ? error.message : String(error);
  const tail = text.split('HubException: ').pop() ?? text;
  const colon = tail.indexOf(': ');
  if (colon > 0 && /^[a-z_]+$/.test(tail.slice(0, colon))) {
    const code = tail.slice(0, colon);
    return new LobbyError(code, errorText(code, tail.slice(colon + 2)));
  }
  // The words of SignalR when the link went, as "Server timeout elapsed without receiving a message from the server."
  return new LobbyError('offline', /connection|disconnected|websocket|timeout/i.test(text) ? t('Error.offline') : text);
}

export class Lobby {
  private view: LobbyView = {
    phase: 'starting', me: null, online: [], rooms: [], matches: [], myRoom: null, activeGame: null, rejoinUntil: 0,
    servers: null, chat: {}, unread: {}, recent: null, favorites: [], saved: [], bans: [], starting: null, result: null, awaitingResult: null, notice: '', elsewhere: null,
    maps: [], regions: [], games: [],
  };
  private readonly listeners = new Set<() => void>();
  private token: string | null = null;

  /** The session of the signed-in player, for the problem reports of the engine page. */
  get session() {
    return this.view.me ? this.token : null;
  }
  private hub: HubConnection | null = null;

  get = () => this.view;

  subscribe = (listener: () => void) => {
    this.listeners.add(listener);
    return () => this.listeners.delete(listener);
  };

  private set(change: Partial<LobbyView>) {
    this.view = { ...this.view, ...change };
    for (const listener of this.listeners)
      listener();
  }

  // ------------------------------------------------------------------------------------------
  // REST

  private async http<T>(method: string, path: string, body?: unknown): Promise<T> {
    let response: Response;
    try {
      response = await fetch(path, {
        method,
        headers: {
          // The build of this page, which the service compares with that of the site (SiteBuild).
          'X-Commanders-Build': loadedBuild ?? '',
          ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
          ...(this.token ? { Authorization: 'Bearer ' + this.token } : {}),
        },
        body: body !== undefined ? JSON.stringify(body) : undefined,
      });
    } catch {
      throw new LobbyError('offline', t('Error.offline'));
    }
    if (response.status === 204)
      return undefined as T;
    if (!response.ok) {
      let error: ErrorResponse | null = null;
      try {
        error = (await response.json()) as ErrorResponse;
      } catch {
        // Not a message of the lobby: the status says it.
      }
      if (error?.code) {
        // A page of before an update of the site loads again (App).
        if (error.code === 'site_updated')
          siteVersion.markUpdated();
        throw new LobbyError(error.code, errorText(error.code, error.message));
      }
      if (response.status === 401)
        throw new LobbyError('unauthorized', t('Error.Session'));
      if (response.status === 429)
        throw new LobbyError('too_many_requests', t('Error.too_many_requests'));
      throw new LobbyError('http', f('Error.Http', response.status));
    }
    return (await response.json()) as T;
  }

  async isServerOnline(): Promise<boolean> {
    try {
      return (await fetch(Routes.ping, { cache: 'no-store' })).ok;
    } catch {
      return false;
    }
  }

  /** Signs in with the kept session, if there is one. connect: resume when the page only connects again. */
  async start(connect: Connect = HubQuery.open) {
    this.token = storedToken();
    if (!this.token) {
      this.set({ phase: 'signedOut' });
      return;
    }
    try {
      const me = await this.http<UserProfile>('GET', Routes.me);
      this.set({ me });
      await this.connect(connect);
    } catch (error) {
      // The hub said at once that the lobby is in another window or app: the page stays out of it.
      if (this.view.phase === 'elsewhere')
        return;
      // No answer: the kept session stays, and the page tries again in a while.
      if (error instanceof LobbyError && error.code === 'offline') {
        this.set({ phase: 'reconnecting' });
        window.setTimeout(() => void this.start(connect), 5000);
        return;
      }
      if (error instanceof LobbyError && error.code === 'unauthorized')
        storeToken(null, true);
      this.token = null;
      this.set({ phase: 'signedOut', notice: error instanceof LobbyError && error.code !== 'unauthorized' ? error.message : '' });
    }
  }

  async signIn(login: string, password: string, remember: boolean) {
    await this.signedIn(await this.http<AuthResponse>('POST', Routes.login, { login, password, remember }), remember);
  }

  async register(login: string, password: string) {
    await this.signedIn(await this.http<AuthResponse>('POST', Routes.register, { login, password }), true);
  }

  private async signedIn(auth: AuthResponse, remember: boolean) {
    this.token = auth.token;
    storeToken(auth.token, remember);
    this.set({ me: auth.user, notice: '' });
    await this.connect(HubQuery.open);
  }

  async signOut() {
    try {
      await this.http('POST', Routes.logout);
    } catch {
      // The session goes here anyway.
    }
    storeToken(null, true);
    this.token = null;
    const hub = this.hub;
    this.hub = null;
    await hub?.stop();
    this.set({ phase: 'signedOut', notice: '', elsewhere: null, me: null, myRoom: null, activeGame: null, rooms: [], matches: [], chat: {}, unread: {}, recent: null, saved: [], bans: [], starting: null, result: null, awaitingResult: null });
    this.historyLoaded.clear();
  }

  // ------------------------------------------------------------------------------------------
  // The hub

  private async connect(connect: Connect) {
    this.set({ phase: 'connecting' });
    const [maps, regions, games] = await Promise.all([
      this.http<MapInfo[]>('GET', Routes.maps),
      this.http<RegionInfo[]>('GET', Routes.regions),
      // A lobby of before the games has none: the page plays the default one.
      this.http<GameInfo[]>('GET', Routes.games).catch(() => [] as GameInfo[]),
    ]);
    this.set({ maps, regions, games });

    const hub = new HubConnectionBuilder()
      // The build of this page, which the hub compares with that of the site (SiteBuild of the service).
      .withUrl(hubUrl(connect), { accessTokenFactory: () => this.token ?? '' })
      // A player in a match tries every 2 s: the server waits for him only so long, and his way back into the match
      // goes through the hub, after a drop that outlasted his session. Otherwise 1, 2, 4, 8, then every 15 s, so that
      // the pages of a lobby that starts again do not all come at once.
      .withAutomaticReconnect({ nextRetryDelayInMilliseconds: (retry) => Math.min(this.view.activeGame ? 2000 : 15000, 1000 * 2 ** Math.min(retry.previousRetryCount, 4)) })
      .configureLogging(LogLevel.Warning)
      .build();
    this.hub = hub;

    hub.on('RoomsChanged', (rooms: RoomInfo[]) => this.set({ rooms }));
    hub.on('RoomChanged', (room: RoomInfo) => this.roomChanged(room));
    hub.on('RoomClosed', (roomId: string) => {
      this.set({ rooms: this.view.rooms.filter((r) => r.id !== roomId) });
      if (this.view.myRoom?.id === roomId)
        this.set({ myRoom: null });
    });
    // The host removed the player, after RoomClosed took the room from the page.
    hub.on('RemovedFromRoom', (room: string, banned: boolean) => this.set({ notice: f(banned ? 'Room.WasBanned' : 'Room.WasKicked', room) }));
    hub.on('Chat', (message: ChatMessage) => this.addChat(message));
    hub.on('PresenceChanged', (online: string[]) => this.set({ online }));
    hub.on('MatchesChanged', (matches: MatchInfo[]) => this.set({ matches }));
    hub.on('GameStarting', (ticket: GameTicket) => this.set({ starting: ticket, activeGame: ticket.spectator ? this.view.activeGame : ticket, result: null, awaitingResult: null }));
    hub.on('MatchChanged', (match: MatchInfo) => {
      const matches = this.view.matches.some((m) => m.id === match.id)
        ? this.view.matches.map((m) => (m.id === match.id ? match : m))
        : [...this.view.matches, match];
      this.set({ matches });
    });
    hub.on('MatchEnded', (result: MatchResult) => {
      this.takeResult(result);
      void this.loadSaved();
    });
    hub.on('ServersChanged', (servers: ServerCapacity) => this.set({ servers }));
    hub.on('SiteUpdated', () => siteVersion.markUpdated());
    hub.on('SignedInElsewhere', () => this.goElsewhere(hub, 'lobby'));
    hub.on('PlayingElsewhere', () => this.goElsewhere(hub, 'match'));

    hub.onreconnecting(() => {
      // A link that comes back takes the lobby from no other window or app that has it meanwhile (SignedInElsewhere).
      try {
        hub.baseUrl = hubUrl(HubQuery.resume);
      } catch {
        // Not reconnecting after all: the address stays.
      }
      this.set({ phase: 'reconnecting' });
    });
    hub.onreconnected(() => void this.refresh().catch(() => {}));
    hub.onclose(() => {
      if (this.hub === hub)
        void this.start(HubQuery.resume);
    });

    try {
      await hub.start();
    } catch {
      if (this.hub === hub)
        this.hub = null;
      throw new LobbyError('offline', t('Error.offline'));
    }
    // Told at once that the lobby is in another window or app: nothing more of it here.
    if (this.hub !== hub)
      return;
    try {
      await this.refresh();
    } catch (error) {
      // Told so while the state was on its way: that is no error of the page.
      if (this.view.phase === 'elsewhere')
        return;
      throw error;
    }
  }

  /**
   * The account's lobby went to another window or app (SignedInElsewhere), or its match plays there (PlayingElsewhere):
   * the page lets its connection go and connects no more by itself, so that the two never take the account from each
   * other; the engine leaves its match (App). Its player takes the lobby back with takeOver.
   */
  private goElsewhere(hub: HubConnection, where: Elsewhere) {
    if (this.hub !== hub)
      return;
    this.hub = null;
    void hub.stop();
    clearTimeout(this.resultWait);
    this.set({
      phase: 'elsewhere', elsewhere: where, notice: '', myRoom: null, activeGame: null, rejoinUntil: 0, starting: null, result: null,
      awaitingResult: null,
    });
  }

  /** USE HERE, CONTINUE HERE: the page takes the account's lobby back, and the window or app that had it lets it go. */
  takeOver = async () => {
    if (this.view.phase !== 'elsewhere' || !this.token)
      return;
    try {
      await this.connect(HubQuery.take);
    } catch (error) {
      // Not connected: the page stays where it was, with why.
      this.set({ phase: 'elsewhere', notice: error instanceof Error ? error.message : String(error) });
    }
  };

  private async refresh() {
    const state = await this.invoke<LobbyState>('GetState');
    this.set({
      phase: 'online',
      elsewhere: null,
      me: state.me,
      online: state.online,
      rooms: state.rooms,
      matches: state.matches,
      myRoom: state.myRoom,
      activeGame: state.activeGame,
      rejoinUntil: state.activeGame && state.rejoinSeconds > 0 ? Date.now() + state.rejoinSeconds * 1000 : 0,
      servers: state.servers,
    });
    // An ending that came while the page was offline, as for a player kicked while his network was gone.
    if (state.result && this.view.result?.matchId !== state.result.matchId)
      this.takeResult(state.result);
    void this.loadRecent();
    void this.loadFavorites();
    void this.loadSaved();
    void this.loadBans();
    // The open channels shown before the link went take the lines they missed.
    this.reloadChatHistory();
  }

  private reloadChatHistory() {
    const shown = [...this.historyLoaded];
    this.historyLoaded.clear();
    for (const channel of shown)
      void this.loadChatHistory(channel);
  }

  /** What the player played last, again: after a match it names that one first. */
  private async loadRecent() {
    try {
      this.set({ recent: await this.invoke<RecentPlay>('GetRecentPlay') });
    } catch {
      // A lobby of before it has none: nothing is offered.
    }
  }

  /** The saved games of the player's matches: after the state, and after each ending, which may bring one. */
  loadSaved = async () => {
    try {
      this.set({ saved: await this.invoke<SavedGameInfo[]>('GetSavedGames') });
    } catch {
      // A lobby of before them has none.
    }
  };

  /** A room of the saved game, with the player in his place of its match. */
  resumeSaved = async (id: string) => this.mine(await this.invoke<RoomInfo>('ResumeSavedGame', id));

  /** The player lets a saved game go. */
  deleteSaved = async (id: string) => {
    await this.invoke<boolean>('DeleteSavedGame', id);
    this.set({ saved: this.view.saved.filter((s) => s.id !== id) });
  };

  /** The players whom the player banned. */
  private async loadBans() {
    try {
      this.set({ bans: await this.invoke<BannedPlayer[]>('GetBans') });
    } catch {
      // A lobby of before them has none.
    }
  }

  /** The host removes a player from the room, who may come again. */
  kick = (userId: string) => this.invoke<boolean>('KickPlayer', userId);

  /** The player bans another one: out of his room, and of all of his rooms and his chat until he takes the ban away. */
  ban = async (userId: string) => this.set({ bans: await this.invoke<BannedPlayer[]>('BanPlayer', userId) });

  unban = async (userId: string) => {
    this.set({ bans: await this.invoke<BannedPlayer[]>('UnbanPlayer', userId) });
    // What he wrote meanwhile did not come: the open channels again.
    this.reloadChatHistory();
  };

  /** The maps the player marked, from his account. */
  private async loadFavorites() {
    try {
      this.set({ favorites: await this.invoke<string[]>('GetFavoriteMaps') });
    } catch {
      // A lobby of before them keeps none.
    }
  }

  /** Marks a map for the player or takes the mark away: at once on the page, then as his account keeps it. */
  setFavoriteMap = async (mapId: string, favorite: boolean) => {
    const others = this.view.favorites.filter((id) => id !== mapId);
    this.set({ favorites: favorite ? [...others, mapId] : others });
    try {
      this.set({ favorites: await this.invoke<string[]>('SetFavoriteMap', mapId, favorite) });
    } catch (error) {
      void this.loadFavorites();
      throw error;
    }
  };

  private readonly historyLoaded = new Set<string>();
  private activeChannel: string | null = null;

  /**
   * The talk of an open channel from before the page came, once a visit: it goes before the lines that came since,
   * each line once.
   */
  async loadChatHistory(channel: string) {
    if (this.historyLoaded.has(channel) || !isOpenChannel(channel))
      return;
    this.historyLoaded.add(channel);
    try {
      const old = await this.invoke<ChatMessage[]>('GetChatHistory', channel);
      const key = (m: ChatMessage) => `${m.at}\u0000${m.from}\u0000${m.text}`;
      const kept = this.view.chat[channel] ?? [];
      const seen = new Set(kept.map(key));
      const merged = [...old.filter((m) => !seen.has(key(m))), ...kept]
        .sort((a, b) => Date.parse(a.at) - Date.parse(b.at))
        .slice(-CHAT_KEPT);
      this.set({ chat: { ...this.view.chat, [channel]: merged } });
    } catch {
      this.historyLoaded.delete(channel);
    }
  }

  /** The open channel that the player looks at, whose lines are read as they come; null when he looks at none. */
  showChannel(channel: string | null) {
    this.activeChannel = channel;
    if (channel && this.view.unread[channel])
      this.set({ unread: { ...this.view.unread, [channel]: 0 } });
  }

  /** The ending of a match for the player: the results show, unless he closed them or went on to another match. */
  private takeResult(result: MatchResult) {
    // The results page that waited for this ending waits no more, whether the ending shows or not.
    const awaited = this.view.awaitingResult;
    const awaitingResult = awaited && sameMatch(awaited.ticket.matchId, result.matchId) ? null : awaited;
    const mine = !!this.view.activeGame && sameMatch(this.view.activeGame.matchId, result.matchId);
    // A match that ended is over for the player whether its ending shows or not: the lobby offers no way back into
    // it (YOU ARE IN A MATCH, BACK TO THE GAME), which the hub would refuse (no_game).
    const skip = () => {
      if (awaitingResult !== awaited || mine)
        this.set(mine ? { awaitingResult, activeGame: null, rejoinUntil: 0 } : { awaitingResult });
    };
    // The result of the whole match, for one who got his own ending and went back to the lobby since, is not
    // shown again over what he does now. The end of a match he watched since is a spectator's, not his result.
    if (!result.watched && this.closedResults.has(result.matchId))
      return skip();
    // Nor over a match or room he went on to: the ending of one he left long ago comes late, as when he was out
    // early and the others played on.
    const now = this.view.starting ?? this.view.activeGame;
    if (now && now.matchId !== result.matchId)
      return skip();
    // A ticket of the match that ended is none to start any more: an engine that was still changing for it, or that waited
    // for its folder, would join a match that is over, and a page of before an update of the site waits for it (App).
    const starting = this.view.starting && sameMatch(this.view.starting.matchId, result.matchId) ? null : this.view.starting;
    this.set({ result, awaitingResult, starting, activeGame: mine ? null : this.view.activeGame, rejoinUntil: mine ? 0 : this.view.rejoinUntil });
    // The match just played comes first in what the lobby offers.
    void this.loadRecent();
  }

  private roomChanged(room: RoomInfo) {
    const rooms = this.view.rooms.some((r) => r.id === room.id)
      ? this.view.rooms.map((r) => (r.id === room.id ? room : r))
      : this.view.rooms;
    this.set({ rooms, myRoom: this.view.myRoom?.id === room.id ? room : this.view.myRoom });
  }

  private readonly chatListeners = new Set<(message: ChatMessage) => void>();

  /** Every chat line as it comes, for the chat of the match over the game. */
  onChat(listener: (message: ChatMessage) => void) {
    this.chatListeners.add(listener);
    return () => {
      this.chatListeners.delete(listener);
    };
  }

  private addChat(message: ChatMessage) {
    const kept = this.view.chat[message.channel] ?? [];
    const unread = isOpenChannel(message.channel) && message.channel !== this.activeChannel && message.from !== this.view.me?.login
      ? { ...this.view.unread, [message.channel]: (this.view.unread[message.channel] ?? 0) + 1 } : this.view.unread;
    this.set({ chat: { ...this.view.chat, [message.channel]: [...kept, message].slice(-CHAT_KEPT) }, unread });
    for (const listener of this.chatListeners)
      listener(message);
  }

  private async invoke<T>(method: string, ...args: unknown[]): Promise<T> {
    if (!this.hub || this.hub.state !== HubConnectionState.Connected)
      throw new LobbyError('offline', t('Error.offline'));
    try {
      return await this.hub.invoke<T>(method, ...args);
    } catch (error) {
      throw hubError(error);
    }
  }

  /** Runs a call of the page, and shows its error above it. */
  async run<T>(call: () => Promise<T>): Promise<T | undefined> {
    try {
      const value = await call();
      if (this.view.notice)
        this.set({ notice: '' });
      return value;
    } catch (error) {
      this.set({ notice: error instanceof Error ? error.message : String(error) });
      return undefined;
    }
  }

  clearNotice = () => this.set({ notice: '' });
  showNotice = (notice: string) => this.set({ notice });

  // ------------------------------------------------------------------------------------------
  // The calls of the hub

  private mine = (room: RoomInfo) => {
    this.roomChanged(room);
    this.set({ myRoom: room });
    return room;
  };

  sendChat = (channel: string, text: string) => this.invoke<boolean>('SendChat', channel, text);
  createRoom = async (request: CreateRoomRequest) => this.mine(await this.invoke<RoomInfo>('CreateRoom', request));
  joinRoom = async (roomId: string, password: string | null) => this.mine(await this.invoke<RoomInfo>('JoinRoom', roomId, password));
  leaveRoom = async () => {
    await this.invoke<boolean>('LeaveRoom');
    this.set({ myRoom: null });
  };
  changeSlot = async (change: SlotChange) => this.mine(await this.invoke<RoomInfo>('ChangeSlot', change));
  setReady = async (ready: boolean) => this.mine(await this.invoke<RoomInfo>('SetReady', ready));
  setBot = async (slot: number, difficulty: BotDifficulty | null) => this.mine(await this.invoke<RoomInfo>('SetBot', slot, difficulty));
  changeBot = async (slot: number, change: SlotChange) => this.mine(await this.invoke<RoomInfo>('ChangeBot', slot, change));
  setMap = async (mapId: string) => this.mine(await this.invoke<RoomInfo>('SetMap', mapId));
  setSettings = async (settings: RoomSettings) => this.mine(await this.invoke<RoomInfo>('SetSettings', settings));
  setMapProgress = (percent: number) => this.invoke<number>('SetMapProgress', percent);
  /** Which game the engine of this page runs, and how far it has the game of the room while it gets it, 0 to 100. */
  setGame = (running: string, progress: number) => this.invoke<number>('SetGame', running, progress);
  /** The settings the player keeps in his account, or null while he has none. */
  getSettings = () => this.invoke<Record<string, number> | null>('GetSettings');
  /** The whole dictionary of the settings page into the player's account. */
  saveSettings = (settings: Record<string, number>) => this.invoke<number>('SaveSettings', settings);

  /** The player's own hotkeys in the account (customHotkeys.ts), "" for none. */
  getHotkeys = () => this.invoke<string>('GetHotkeys');

  saveHotkeys = (text: string) => this.invoke<number>('SaveHotkeys', text);

  setChecks = (problem: string | null, roundTripMs: number) => this.invoke<number>('SetChecks', problem, roundTripMs);
  startGame = () => this.invoke<string>('StartGame');
  spectate = async (matchId: string) => {
    const ticket = await this.invoke<GameTicket>('Spectate', matchId);
    this.set({ starting: ticket, result: null, awaitingResult: null });
  };
  /** WATCH of a replay: a game server plays it for this player, whose engine watches it as a spectator. */
  watchReplay = async (replayId: string) => {
    const ticket = await this.invoke<GameTicket>('WatchReplay', replayId);
    this.set({ starting: ticket, result: null, awaitingResult: null });
  };
  rejoin = async () => {
    const ticket = await this.invoke<GameTicket>('Rejoin').catch((error: unknown) => {
      if (error instanceof LobbyError && error.code === 'no_game')
        return null;
      throw error;
    });
    if (!ticket) {
      // The match is over already, as when its ending reached the page late or not at all: the lobby as the hub has
      // it now, with the results of the match if it kept them for the player, rather than an error.
      this.set({ activeGame: null, rejoinUntil: 0 });
      await this.refresh();
      return;
    }
    this.set({ starting: ticket, activeGame: ticket, result: null, awaitingResult: null });
  };
  abandonMatch = async () => {
    await this.invoke<boolean>('AbandonMatch');
    this.set({ activeGame: null, rejoinUntil: 0 });
  };
  matchPlayers = (matchId: string) => this.invoke<MatchPlayerStatus[]>('GetMatchPlayers', matchId);
  /** How the game server of the match kept up over the last minutes, for the graph of the players page. */
  matchServer = (matchId: string) => this.invoke<MatchServerStatus>('GetMatchServer', matchId);

  /** The engine took the ticket of a starting match, or could not. */
  ticketTaken = () => this.set({ starting: null });
  /** The matches whose result the player closed in this visit. */
  private readonly closedResults = new Set<string>();

  /** The player went back to the lobby from the results. */
  closeResult = () => {
    if (this.view.result) {
      this.closedResults.add(this.view.result.matchId);
      // The lobby keeps the last ending for a page that was offline: this one has seen it.
      void this.invoke<number>('ResultSeen', this.view.result.matchId).catch(() => {});
    }
    this.set({ result: null });
  };

  private resultWait: ReturnType<typeof setTimeout> | undefined;

  /**
   * The engine left the player's own match before its ending came from the server, as after SURRENDER: the results
   * page shows at once and waits for the ending, rather than the lobby for the seconds until it comes.
   * A server that sends none leaves the lobby after RESULT_WAIT_MS.
   */
  awaitResult = (ticket: GameTicket, surrendered: boolean) => {
    if (ticket.spectator || this.closedResults.has(ticket.matchId) || (this.view.result && sameMatch(this.view.result.matchId, ticket.matchId)))
      return;
    // The same match told again keeps its wait and its timer: DEFEAT once either said so.
    const awaited = this.view.awaitingResult;
    if (awaited && sameMatch(awaited.ticket.matchId, ticket.matchId)) {
      if (surrendered && !awaited.surrendered)
        this.set({ awaitingResult: { ticket: awaited.ticket, surrendered } });
      return;
    }
    this.set({ awaitingResult: { ticket, surrendered } });
    clearTimeout(this.resultWait);
    this.resultWait = setTimeout(() => {
      if (this.view.awaitingResult?.ticket === ticket)
        this.set({ awaitingResult: null });
    }, RESULT_WAIT_MS);
  };

  /** The match goes on after all, as after a lost connection that the lobby joins again: nothing to wait for. */
  cancelAwaitResult = () => {
    clearTimeout(this.resultWait);
    if (this.view.awaitingResult)
      this.set({ awaitingResult: null });
  };

  /**
   * MAIN MENU of the results page that waits: the lobby now, and the ending of that match is not shown over it later.
   * The engine left that match for good (awaitResult), so the lobby does not offer it as one that still runs either
   * (YOU ARE IN A MATCH), while its ending is on its way or after it came.
   */
  stopAwaitingResult = () => {
    const awaited = this.view.awaitingResult;
    if (awaited)
      this.closedResults.add(awaited.ticket.matchId);
    const left = !!awaited && !!this.view.activeGame && sameMatch(this.view.activeGame.matchId, awaited.ticket.matchId);
    this.set(left ? { awaitingResult: null, activeGame: null, rejoinUntil: 0 } : { awaitingResult: null });
  };

  findMap = (mapId: string) => this.view.maps.find((m) => m.id === mapId) ?? null;

  findGame = (gameId: string | undefined) => this.view.games.find((g) => g.id === gameId) ?? null;

  /** The list of games again, with the players of this week. */
  refreshGames = async () => this.set({ games: await this.http<GameInfo[]>('GET', Routes.games) });

  /** A page of the list of the replays, by its query (replays.ts replayQuery); only mine with the session of the player. */
  replays = async (query: string) => this.http<ReplayPage>('GET', Routes.replays + query);

  /** The list of maps again, for a room on a map that the page did not know. */
  refreshMaps = async () => this.set({ maps: await this.http<MapInfo[]>('GET', Routes.maps) });

  /** A file of a custom map from the lobby, with the progress of its bytes. */
  async downloadMapFile(mapId: string, name: string, progress: (bytes: number) => void): Promise<ArrayBuffer> {
    const response = await fetch(Routes.mapFile(mapId, name));
    if (response.status === 404)
      throw new LobbyError('map_missing', t('Error.MapMissing'));
    if (!response.ok || !response.body)
      throw new LobbyError('http', f('Error.MapDownload', f('Error.Http', response.status)));
    const reader = response.body.getReader();
    const parts: Uint8Array[] = [];
    let bytes = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done)
        break;
      parts.push(value);
      bytes += value.length;
      progress(bytes);
    }
    const whole = new Uint8Array(bytes);
    let at = 0;
    for (const part of parts) {
      whole.set(part, at);
      at += part.length;
    }
    return whole.buffer;
  }
}

export const lobby = new Lobby();
export { Channels };

// The dev server lets the page be looked at in states that need a match: window.__lobby.preview({ result }).
if (import.meta.env.DEV)
  (window as unknown as { __lobby: unknown }).__lobby = Object.assign(lobby, { preview: (change: Partial<LobbyView>) => (lobby as unknown as { set: (c: Partial<LobbyView>) => void }).set(change) });
