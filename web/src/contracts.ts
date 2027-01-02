// The messages of the lobby as its JSON carries them (src/Lobby.Contracts/Contracts.cs): camelCase
// fields, enums as numbers, Guids as strings with dashes, times as ISO strings.

export const Army = {
  Random: -1,
  Usa: 2,
  China: 3,
  Gla: 4,
  UsaSuperweapon: 5,
  UsaLaser: 6,
  UsaAirForce: 7,
  ChinaTank: 8,
  ChinaInfantry: 9,
  ChinaNuke: 10,
  GlaToxin: 11,
  GlaDemolition: 12,
  GlaStealth: 13,
} as const;
export type Army = (typeof Army)[keyof typeof Army];

export const SlotState = { Open: 0, Closed: 1, Player: 2, Bot: 3 } as const;
export type SlotState = (typeof SlotState)[keyof typeof SlotState];

export const BotDifficulty = { Easy: 0, Medium: 1, Hard: 2 } as const;
export type BotDifficulty = (typeof BotDifficulty)[keyof typeof BotDifficulty];

export const MatchState = { Starting: 0, Running: 1, Paused: 2, Finished: 3, Abandoned: 4, Saved: 5 } as const;
export type MatchState = (typeof MatchState)[keyof typeof MatchState];

export const MatchPlayerState = { Playing: 0, Defeated: 1, Lost: 2, Left: 3 } as const;
export type MatchPlayerState = (typeof MatchPlayerState)[keyof typeof MatchPlayerState];

export const RoomPreset = { None: 0, TwoSides: 1 } as const;
export type RoomPreset = (typeof RoomPreset)[keyof typeof RoomPreset];

export interface UserProfile { id: string; login: string; rating: number; wins: number; losses: number }
export interface AuthResponse { token: string; expiresAt: string; user: UserProfile }
export interface ErrorResponse { code: string; message: string }

export interface RegionInfo { id: string; name: string; pingHost: string; pingPort: number; pingPath: string }
export interface MapFileInfo { name: string; size: number; sha256: string }
/**
 * The computer player that a map's scripts are written for, as the attacker of an AOD map: a room on the map has it in
 * slot by itself, with this army, start (from 0) and team (-1 for none), and nobody changes them. Its color may change,
 * and its difficulty only where the map's scripts read it (difficulty).
 */
export interface MapBot { slot: number; army: Army; startPosition: number; team: number; difficulty: boolean }

/** The section of the choice of a map a map is in (MapKinds of the service). */
export type MapKind = 'official' | 'own' | 'defense' | 'coop' | 'community';

export interface MapInfo {
  id: string; name: string; maxPlayers: number; folder: string; files: MapFileInfo[] | null; sides: number[][] | null; games?: string[] | null;
  /** The bot that the map's scripts need, locked in its slot; none for most maps. */
  bot?: MapBot | null;
  /** Its section; an older lobby sends none. */
  kind?: MapKind;
  /** The width and height of its playable area in cells, when known. */
  field?: number[] | null;
  /** The matches played on it in the last 30 days. */
  plays?: number;
  /** Its place in the catalog: a map that came later has a higher one. */
  order?: number;
}

/** The games of every lobby (GameIds): rooms and matches without a game play the default one. */
export const GameIds = { Default: 'community-patch', ZeroHour: 'zh104', TedovichkaPatch: 'tedovichka-patch' } as const;

/** How a game gets into the browser (GameAvailability): with the site, from the player's folder, downloaded, or not yet. */
export type GameStatus = 'builtin' | 'folder' | 'download' | 'soon';

export interface ArmyInfo { template: number; name: string }
export interface GameAuthor { name: string; role: string; url: string }
export interface GameLink { label: string; url: string }
export interface GameColors { background: string; border: string; text: string; swatch: string; tile: string; tileText: string }

/**
 * A color of a game's players by its place in the game's list (PlayerColor of the service): "#RRGGBB" and its name, empty
 * for one of those the engine adds after a mod's own, which is named as Zero Hour's of the same place.
 */
export interface PlayerColor { hex: string; name: string }

/** A recording of the BENCHMARK of the settings (BenchmarkInfo of the service): the name of its files and of its map. */
export interface BenchmarkInfo { name: string; map: string }

/** A game of the lobby (GameInfo of the service): the Community Patch, Zero Hour 1.04 or a mod. */
export interface GameInfo {
  id: string;
  name: string;
  tag: string;
  short: string;
  tagline: string;
  version: string;
  byline: string;
  description: string;
  status: GameStatus;
  size: number;
  /** The data checksum that its engine reports and its servers check, 8 hex digits; empty when not known. */
  dataChecksum: string;
  /** The index of its archives for the engine page (?mod=), empty for none. */
  index: string;
  isDefault: boolean;
  ladder: boolean;
  year: number;
  authors: GameAuthor[];
  creditsNote: string;
  links: GameLink[];
  source: GameLink | null;
  needs: string;
  permission: string;
  colors: GameColors;
  armies: ArmyInfo[];
  maps: string[];
  playingNow: number;
  rooms: number;
  thisWeek: number;
  /** Its picture among those of this lobby (assets/games), as "contra.png"; none for its initials. */
  icon?: string;
  /** The colors of its players in the game's order, for a mod with colors of its own; none for Zero Hour's (colorHex). */
  playerColors?: PlayerColor[] | null;
  /** The engine page of a game that runs on an engine of its own; empty or none for the page's (ENGINE_PATH). */
  enginePath?: string;
  /** Its recording of the BENCHMARK of the settings; none for a game without one. */
  benchmark?: BenchmarkInfo | null;
}

/** quickEnd: the results show as soon as the game ends, not after the end the game shows (EndShowSeconds of the server). */
export interface RoomSettings { startingCash: number; limitSuperweapons: boolean; allowSpectators: boolean; spectatorDelay: boolean; rated: boolean; vision: number; quickEnd?: boolean }
/** The starting cash of money that never runs out (RoomSettings.UnlimitedCash of the server). */
export const UNLIMITED_CASH = -1;
/** What the players see of the map (RoomVision of the server): the game's fog of war, or everything. */
export const VISION_NORMAL = 0;
export const VISION_ALL = 2;
/** Whether settings may be rated: the game's fog of war and money that runs out, as RoomSettings.Ratable. */
export function ratable(s: { startingCash: number; vision?: number }): boolean {
  return (s.vision ?? VISION_NORMAL) === VISION_NORMAL && s.startingCash >= 0 && s.startingCash <= 100000;
}

export interface SlotInfo {
  index: number;
  state: SlotState;
  userId: string | null;
  login: string | null;
  army: Army;
  color: number;
  team: number;
  startPosition: number;
  ready: boolean;
  isHost: boolean;
  bot: BotDifficulty;
  mapProgress: number;
  /** Why the player's browser cannot play, from the checks of his page; null when it can. */
  problem?: string | null;
  /** The round trip of his page to the lobby through the way of the game, in milliseconds; -1 unknown. */
  roundTripMs?: number;
  /** How far his browser has the game of the room, 0 to 100: 100 once his engine runs it. */
  gameProgress?: number;
  /** The bot of the room's map (MapInfo.bot): it stays, with the map's army, team and start. */
  locked?: boolean;
}

export interface RoomInfo {
  id: string;
  name: string;
  mapId: string;
  mapName: string;
  region: string;
  host: string;
  players: number;
  maxPlayers: number;
  hasPassword: boolean;
  inGame: boolean;
  settings: RoomSettings;
  slots: SlotInfo[];
  /** The game the room plays, an id of the GameInfo list. */
  game: string;
  /** The saved game the room plays on from (SavedGameInfo.id): its slots are those of the save, each person's kept for him. */
  resume?: string | null;
}

/** A saved game of a match the player played: one a player asked for in the menu of the match, or the autosave of a match
 *  whose game server went down. Resume makes a room of it. */
export interface SavedGameInfo {
  id: string;
  matchId: string;
  name: string;
  mapId: string;
  mapName: string;
  game: string;
  autosave: boolean;
  /** The time of the game at the save. */
  seconds: number;
  savedAt: string;
  players: SavedGamePlayer[];
}

export interface SavedGamePlayer { slot: number; name: string; bot: BotDifficulty | null; army: Army; color: number; team: number; defeated: boolean }

export interface CreateRoomRequest { name: string; mapId: string; region: string; password: string | null; settings: RoomSettings | null; preset: RoomPreset; game: string | null }
export interface SlotChange { army?: Army | null; color?: number | null; team?: number | null; startPosition?: number | null }
export interface ChatMessage { channel: string; from: string; text: string; at: string }

export interface GameTicket {
  matchId: string;
  host: string;
  port: number;
  token: string;
  slot: number;
  gameOptions: string;
  spectator: boolean;
  mapId: string;
  spectatorDelaySeconds: number;
  relayPath: string;
  tunnel: boolean;
  directUrl: string;
  directCertificate: string;
  /** The logic frames a second of the game server; 0 or none when the server tells it itself. */
  logicFramesPerSecond?: number;
  /** How long the game waits in all for a player who lost the connection, and what a vote to wait adds; 0 or none from older lobbies. */
  rejoinWindowSeconds?: number;
  voteWaitSeconds?: number;
  /** The game of the match, whose data the engine must run. */
  game?: string;
  /**
   * What the match runs on, which the engine joins it with, also when a deploy since brought newer ones (engine.ts
   * ticketPin): the build of its game server, the engine page of the browser, the index of its game's archives, the game's
   * version and its data checksum. Empty or none from a lobby before them, or for a match of before them: the page's own.
   */
  build?: string;
  enginePath?: string;
  gameIndex?: string;
  gameVersion?: string;
  dataChecksum?: string;
}

export interface MatchInfo {
  id: string;
  name: string;
  mapName: string;
  region: string;
  state: MatchState;
  players: string[];
  spectators: number;
  startedAt: string | null;
  canSpectate: boolean;
  game: string;
  /** The logic frame of the newest save a player asked for, 0 for none; absent from a lobby of before the saves. */
  lastSaveFrame?: number;
}

export interface MatchPlayerStatus {
  name: string; bot: BotDifficulty | null; army: Army; color: number; team: number; state: MatchPlayerState;
  /** Null for bots, and with a game server of before 03/11/2026. */
  connection?: MatchConnection | null;
}

/** A person's connection to the game server over the last seconds, as the server measures it. */
export interface MatchConnection { pingMs: number | null; jitterMs: number | null; lossPercent: number; silentMs: number }

/** How the game server of a running match kept up over the last minutes: a sample for each of its statuses, oldest first;
 *  none from a game server before engine b7be8061. */
export interface MatchServerStatus { targetFramesPerSecond: number; samples: MatchServerSample[] }

/** A second or so of a game server: the logic frames it stepped a second of real time, the work of its frames on average and
 *  the slowest, in ms, and whether the game was paused. */
export interface MatchServerSample { framesPerSecond: number; workMs: number; worstMs: number; paused: boolean }

export interface PlayerStats {
  score: number;
  moneyEarned: number;
  moneySpent: number;
  unitsBuilt: number;
  unitsLost: number;
  unitsDestroyed: number;
  buildingsBuilt: number;
  buildingsLost: number;
  buildingsDestroyed: number;
}

export interface MatchPlayerResult {
  login: string;
  won: boolean;
  ratingBefore: number;
  ratingAfter: number;
  stats: PlayerStats | null;
  bot: BotDifficulty | null;
  army: Army;
  color: number;
  timeline: PlayerStats[] | null;
}

/** watched: the end of a match the person watched as a spectator, not his own result, even if he played in it before he went out. */
export interface MatchResult { matchId: string; state: MatchState; players: MatchPlayerResult[]; rated: boolean; serverFailed: boolean; timelineSeconds: number; watched?: boolean; game?: string }

export interface ServerCapacity { freeGames: number; servers: number }

export interface LobbyState {
  me: UserProfile;
  online: string[];
  rooms: RoomInfo[];
  matches: MatchInfo[];
  myRoom: RoomInfo | null;
  activeGame: GameTicket | null;
  servers: ServerCapacity | null;
  rejoinSeconds: number;
  /** The last ending the player was sent, while recent and not closed: one that came while the page was offline. */
  result?: MatchResult | null;
}

/**
 * The query of a page's connection to the hub (HubQuery of the service), by which the lobby keeps one client of an account
 * at a time: client, the id of the page; connect, how it connects: open, take (its player takes the lobby over) or resume
 * (its link came back).
 */
export const HubQuery = { client: 'client', connect: 'connect', open: 'open', take: 'take', resume: 'resume' } as const;

export const Routes = {
  hub: '/hub/lobby',
  connectionProbe: '/play/probe',
  register: '/api/auth/register',
  login: '/api/auth/login',
  logout: '/api/auth/logout',
  me: '/api/me',
  regions: '/api/regions',
  maps: '/api/maps',
  games: '/api/games',
  ping: '/api/ping',
  status: '/api/status',
  mapFile: (mapId: string, name: string) => `/api/maps/${encodeURIComponent(mapId)}/files/${encodeURIComponent(name)}`,
  replays: '/api/replays',
  replayFile: (matchId: string) => `/api/replays/${encodeURIComponent(matchId)}/file`,
} as const;

/** A player of a game with a replay (ReplayPlayer of the service): a person by name, or a bot. */
export interface ReplayPlayer { name: string; bot: BotDifficulty | null; army: Army; color: number; team: number; result: '' | 'won' | 'lost' }

/** The replay of a game (ReplayInfo of the service); seconds of the game, size in bytes. */
export interface ReplayInfo {
  matchId: string; playedAt: string; seconds: number; mapId: string; mapName: string; game: string; players: ReplayPlayer[];
  complete: boolean; size: number;
  /** A game server can play it now for a spectator (watchReplay); false from a lobby of before WATCH. */
  canWatch?: boolean;
}

/** A page of the list of the replays, and how many the whole list has. */
export interface ReplayPage { replays: ReplayInfo[]; total: number }

/** A match the player played (RecentMatch of the service): its game and map, and his army, color and team in it. */
export interface RecentMatch { game: string; mapId: string; army: Army; color: number; team: number }

/** What the player played last, the latest first, one match a map of a game (RecentPlay of the service). */
export interface RecentPlay { matches: RecentMatch[] }

/** A player whom the player banned from his rooms and his chat (BannedPlayer of the service). */
export interface BannedPlayer { userId: string; login: string; at: string }

/** Whether a chat channel is one that every player reads: the global one, a language's or a game's. */
export const isOpenChannel = (channel: string) => channel === 'global' || channel.startsWith('lang:') || channel.startsWith('game:');

/** ChatChannels of the lobby: a Guid goes in its "N" form, 32 digits without dashes. */
export const Channels = {
  global: 'global',
  /** The players who speak a language of the lobby, by its code (LANGUAGES of text.ts). */
  language: (code: string) => 'lang:' + code,
  /** The players of a game of the lobby. */
  game: (gameId: string) => 'game:' + gameId,
  room: (roomId: string) => 'room:' + guidN(roomId),
  match: (matchId: string) => 'match:' + guidN(matchId),
  team: (matchId: string) => 'team:' + guidN(matchId),
} as const;

export function guidN(id: string): string {
  return id.replace(/[-{}]/g, '').toLowerCase();
}

export const isTaken = (slot: SlotInfo) => slot.state === SlotState.Player || slot.state === SlotState.Bot;
export const isCustom = (map: MapInfo) => (map.files?.length ?? 0) > 0;
