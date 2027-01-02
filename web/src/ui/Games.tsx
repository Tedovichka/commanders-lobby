import { useEffect, useMemo, useRef, useState, type FormEvent } from 'react';
import { GameIds, MatchState, RoomPreset, SlotState, ratable, VISION_NORMAL, type GameInfo, type MapInfo, type MatchInfo, type RoomInfo } from '../contracts';
import { engine, nativeShell, shellGames } from '../engine';
import { gameIcon, gameOf, gameSync, inBrowser, liveCounts, playable, runsHere, sizeText } from '../games';
import { lobby } from '../lobby';
import { useEngine, useLobby, useWatch } from '../hooks';
import { cashOptions, cashText, count, f, locale, spectatorsText, t, visionOptions } from '../text';
import { modStore, modSupport } from '../modStore';
import { watchClick, watchVerdict } from '../watchRule';
import { GamePicker, type PickerGame } from './GamePicker';
import { GameIcon, GameTag } from './GameTag';
import { MapPreview } from './MapPreview';
import { MapButton, MapPicker } from './MapPicker';
import { Segmented } from './Segmented';
import { offeredMap } from '../mapChoice';
import type { LobbyView } from '../lobby';
import { getMod, ModUnavailable, useMods } from './ModGet';
import { SheetBack } from './SheetBack';

/**
 * A mod that this client has not yet: not kept in this browser, or not among the shell's in the native client, which gets it
 * on JOIN, CREATE or WATCH.
 */
const lacksMod = (g: GameInfo) => g.status === 'download' && (shellGames ? modStore.state(g.id).status !== 'ready' : !inBrowser(g));

/** What the MODS page asks of this one: the rooms of a game, or a new room of it. */
export interface PlayIntent { game: string; create: boolean }

/** MapChoice.Display of the desktop client: "Tournament Desert · 2 players". */
export const mapDisplay = (map: MapInfo) => `${map.name} · ${count('Common.Players', map.maxPlayers)}`;

export function sortedMaps(maps: MapInfo[]) {
  return [...maps].sort((a, b) => a.name.localeCompare(b.name));
}

const FILTER_KEY = 'commanders.gameFilter';

/** The game the player played last, which a new room offers when no game is chosen; null when none can be played. */
function lastPlayedGame(view: LobbyView): string | null {
  const id = view.recent?.matches[0]?.game;
  return id && playable(view.games).some((g) => g.id === id) ? id : null;
}

/** The maps of a game that the player played lately, the latest first. */
export function recentMaps(view: LobbyView, game: string): string[] {
  return (view.recent?.matches ?? []).filter((m) => m.game === game).map((m) => m.mapId);
}

const NEW_ROOM_KEY = 'commanders.newRoom';

/**
 * The settings of the last room that the player made in this browser, which the next one starts with, and the map he
 * chose last in each game, which it offers before the one he played last.
 */
interface KeptRoom { cash: number; limitSuperweapons: boolean; allowSpectators: boolean; spectatorDelay: boolean; rated: boolean; quickEnd: boolean; maps: Record<string, string> }

function keptRoom(): Partial<KeptRoom> {
  try {
    const kept = JSON.parse(window.localStorage.getItem(NEW_ROOM_KEY) ?? '{}') as Partial<KeptRoom>;
    return kept && typeof kept === 'object' ? kept : {};
  } catch {
    return {};
  }
}

function keepRoom(room: KeptRoom) {
  try {
    window.localStorage.setItem(NEW_ROOM_KEY, JSON.stringify(room));
  } catch {
    // The defaults next time.
  }
}

/** The game of the filter of PLAY that the player chose last in this browser; all games by default. */
function keptFilter(): string {
  try {
    return window.localStorage.getItem(FILTER_KEY) ?? 'all';
  } catch {
    return 'all';
  }
}

/** The games of a choice, the most played first, with what each row says: rooms and players, or how it gets here. */
function pickerGames(ids: string[], counts: Map<string, { playing: number; rooms: number }>, note: (game: GameInfo) => Pick<PickerGame, 'note' | 'accent'>): PickerGame[] {
  return ids.map(gameOf)
    .sort((a, b) => (counts.get(b.id)?.playing ?? 0) - (counts.get(a.id)?.playing ?? 0) || a.name.localeCompare(b.name))
    .map((game) => ({ id: game.id, name: game.name, swatch: game.colors.swatch, icon: gameIcon(game), words: [game.tag, ...game.authors.map((a) => a.name)],
      ...note(game) }));
}

/** "3 rooms · 7 playing" */
const roomsNote = (stats: { playing: number; rooms: number } | undefined) =>
  `${count('Games.Rooms', stats?.rooms ?? 0)} · ${f('Games.GamePlaying', stats?.playing ?? 0)}`;

/** GamesView: the rooms and the matches that run, and beside them the chosen room or a new one. */
export function Games({ intent, onIntentTaken, onAbout }: { intent: PlayIntent | null; onIntentTaken: () => void; onAbout: (game: string) => void }) {
  const view = useLobby();
  const [search, setSearch] = useState('');
  const [hideFull, setHideFull] = useState(false);
  const [hidePlaying, setHidePlaying] = useState(false);
  const [selectedId, setSelectedId] = useState<string | null>(null);
  const [creating, setCreating] = useState<string | null>(null);
  // On a phone the card of the room chosen covers the list as a page of its own, until its way back (styles.css
  // .sheet-open); elsewhere it is beside the list, whatever this says.
  const [sheet, setSheet] = useState(false);
  // The game of the filter stays for the next visits of this browser.
  const [gameFilter, setFilterState] = useState(keptFilter);
  const setGameFilter = (game: string) => {
    setFilterState(game);
    try {
      window.localStorage.setItem(FILTER_KEY, game);
    } catch {
      // All games next visit.
    }
  };

  // The MODS page sends the player to the rooms of a game, or to a new room of it.
  useEffect(() => {
    if (!intent)
      return;
    setGameFilter(intent.create ? 'all' : intent.game);
    setCreating(intent.create ? intent.game : null);
    onIntentTaken();
  }, [intent]);

  const counts = liveCounts(view);
  // The filter shows the games that rooms may play, and one that the lobby no longer lists while rooms play it.
  const filterGames = playable(view.games).map((g) => g.id);
  for (const game of counts.keys())
    if (!filterGames.includes(game))
      filterGames.push(game);
  // A game kept from a visit before that the lobby has no more: all games.
  const filter = gameFilter === 'all' || filterGames.includes(gameFilter) ? gameFilter : 'all';
  const total = { playing: [...counts.values()].reduce((sum, c) => sum + c.playing, 0), rooms: view.rooms.length + view.matches.length };
  const words = search.trim().toLowerCase();
  const ofGame = (game: string) => filter === 'all' || (game || GameIds.Default) === filter;
  const rooms = useMemo(() => view.rooms
    .filter((r) => ofGame(r.game))
    .filter((r) => !words || [r.name, r.host, r.mapName, gameOf(r.game).name].some((s) => s.toLowerCase().includes(words)))
    .filter((r) => !hideFull || r.players < r.maxPlayers)
    .filter((r) => !hidePlaying || !r.inGame), [view.rooms, words, hideFull, hidePlaying, filter, view.games]);
  const matches = useMemo(() => hidePlaying ? [] : view.matches
    .filter((m) => ofGame(m.game))
    .filter((m) => !words || [m.name, m.mapName, gameOf(m.game).name, ...m.players].some((s) => s.toLowerCase().includes(words))),
  [view.matches, words, hidePlaying, filter, view.games]);
  const selected = rooms.find((r) => r.id === selectedId) ?? rooms[0] ?? null;
  // The room of the card went (started, closed, or left by the filter): the card that covered the list goes with it.
  useEffect(() => {
    if (sheet && !rooms.some((r) => r.id === selectedId))
      setSheet(false);
  }, [rooms, sheet, selectedId]);

  return (
    <div className={'games' + (sheet || creating ? ' sheet-open' : '')}>
      <div className="stack" style={{ gap: 16, minHeight: 0, minWidth: 0 }}>
        <div className="toolbar">
          <input className="input search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Games.Search')} />
          <label className="check"><input type="checkbox" checked={hideFull} onChange={(e) => setHideFull(e.target.checked)} />{t('Games.HideFull')}</label>
          <label className="check" style={{ marginInlineStart: 4 }}><input type="checkbox" checked={hidePlaying} onChange={(e) => setHidePlaying(e.target.checked)} />{t('Games.HidePlaying')}</label>
          {filterGames.length > 1 && (
            <GamePicker label={t('Col.Game')} value={filter} all={{ note: roomsNote(total) }} onChange={setGameFilter}
              games={pickerGames(filterGames, counts, (game) => ({ note: roomsNote(counts.get(game.id)) }))}
              closedNote={`· ${filter === 'all' ? total.rooms : counts.get(filter)?.rooms ?? 0}`} />
          )}
          <span className="grow" />
          <button className="btn primary" style={{ height: 48, flex: 'none' }} onClick={() => setCreating(creating ? null : filter === 'all' ? lastPlayedGame(view) ?? GameIds.Default : filter)}>
            {t('Games.Create')}
          </button>
        </div>
        <section className="card grow stack list-box" style={{ padding: 0, position: 'relative' }}>
          <div className="list-wide">
            <div className="cols-rooms list-head faint">
              <span />
              <span>{t('Col.Name')}</span>
              <span>{t('Col.Host')}</span>
              <span>{t('Col.Game')}</span>
              <span>{t('Col.Map')}</span>
              <span>{t('Col.Players')}</span>
              <span />
            </div>
            <div className="grow scroll" style={{ overflowX: 'hidden' }}>
              {rooms.map((room) => (
                <div key={room.id} className={'cols-rooms list-row' + (room.id === selected?.id ? ' selected' : '')}
                  onClick={() => { setSelectedId(room.id); setCreating(null); setSheet(true); }}
                  onDoubleClick={() => !room.hasPassword && void lobby.run(() => lobby.joinRoom(room.id, null))}>
                  <span>{room.hasPassword && <LockIcon />}</span>
                  <span className="semibold ellipsis">{room.name}</span>
                  <span className="muted ellipsis">{room.host}</span>
                  <GameTag game={room.game} />
                  <span className="muted ellipsis">{room.mapName}</span>
                  <span style={{ opacity: room.players >= room.maxPlayers ? 0.6 : 1, fontVariantNumeric: 'tabular-nums' }}>{room.players} / {room.maxPlayers}</span>
                  <span />
                </div>
              ))}
              {matches.map((match) => <MatchRow key={match.id} match={match} />)}
            </div>
          </div>
          {rooms.length === 0 && matches.length === 0 && <div className="empty-note">{t('Games.NoRooms')}</div>}
        </section>
        <span className="faint ellipsis">{t('Games.ListNote')}</span>
      </div>
      {creating ? <NewRoom key={creating} game={creating} onDone={() => { setCreating(null); setSheet(false); }} />
        : <SelectedRoom room={selected} onAbout={onAbout} onClose={() => setSheet(false)} />}
    </div>
  );
}

function LockIcon() {
  return (
    <svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="var(--muted)" strokeWidth="1.6" aria-label={t('Games.RoomPassword')}>
      <rect x="3" y="7" width="10" height="7" rx="1.5" />
      <path d="M5.5,7 V5 A2.5,2.5 0 0 1 10.5,5 V7" />
    </svg>
  );
}

function matchState(match: MatchInfo) {
  const state = match.state === MatchState.Starting ? t('Games.MatchStarting') : match.state === MatchState.Paused ? t('Games.MatchPaused') : t('Games.MatchRunning');
  return state + (match.spectators > 0 ? f('Games.Watching', match.spectators) : !match.canSpectate ? t('Games.NoWatching') : '');
}

/**
 * A match that runs, under the rooms, with WATCH where it lets spectators in and the engine page can watch. One who
 * went out of it (surrendered, defeated, left) may watch it too; one who still plays in it goes back by its banner.
 */
function MatchRow({ match }: { match: MatchInfo }) {
  const game = useEngine();
  const view = useLobby();
  const watching = useWatch();
  useMods();
  const stillMine = view.activeGame?.matchId === match.id;
  const watchable = match.canSpectate && engine.canSpectate && game.state === 'ready' && match.state !== MatchState.Starting && !stillMine;
  // A match of any game this client can play: its mod comes first where it lacks it, then the engine on its game. Where
  // it cannot play the game, WATCH stays greyed, with why.
  const info = gameOf(match.game);
  // A mod is here once this browser keeps it, or the shell of the native client does.
  const ready = info.status === 'download' && nativeShell ? modStore.state(info.id).status === 'ready' : inBrowser(info);
  const verdict = watchVerdict({ status: info.status, ready, isDefault: info.isDefault }, { native: !!nativeShell, shellGames, folder: modSupport() });
  const why = verdict === 'old-shell' ? f('Games.NativePatchOnly', info.name) : verdict === 'no-mods' ? t('Mods.Unsupported')
    : verdict === 'soon' ? t('Mods.ComingSoon') : '';
  // A mod to download first is asked about; DOWNLOAD AND WATCH starts it, within its click (the folder's permission).
  const [asking, setAsking] = useState(false);
  const downloadAndWatch = async () => {
    setAsking(false);
    gameSync.startWatch(match.id, info.id);
    // The shell of the native client downloads it as the engine switches to it (games.ts); this browser downloads it now.
    if (!nativeShell && !(await getMod(info)))
      gameSync.cancelWatch();
  };
  return (
    <div className="cols-rooms list-row match">
      <span className="dot" />
      <span className="semibold ellipsis">{match.players.join(' — ')}</span>
      <span className="muted ellipsis">{matchState(match)}</span>
      <GameTag game={match.game} />
      <span className="muted ellipsis">{match.mapName}</span>
      <span className="muted">{match.players.length}</span>
      {watchable
        ? (
          <span title={why || undefined} style={{ justifySelf: 'start' }}>
            <button className="btn secondary small" disabled={!!why || !!watching}
              onClick={() => watchClick(verdict, { ask: () => setAsking(true), watch: () => gameSync.startWatch(match.id, info.id) })}>
              {t('Games.Watch').toLocaleUpperCase(locale())}
            </button>
          </span>
        )
        : <span />}
      {asking && (
        <div className="overlay">
          <div className="card stack" style={{ width: 520, maxWidth: '100%', padding: '28px 32px', gap: 18, borderColor: 'var(--accent)' }} role="dialog"
            aria-label={t('Games.WatchAsk')}>
            <span style={{ fontSize: 18 }}>{f('Games.WatchNeeds', info.name, sizeText(info.size))}</span>
            <div className="row" style={{ gap: 12, justifyContent: 'flex-end' }}>
              <button className="btn primary" style={{ height: 48 }} onClick={() => void downloadAndWatch()}>{t('Games.DownloadAndWatch')}</button>
              <button className="btn secondary" style={{ width: 160 }} data-pad-back onClick={() => setAsking(false)}>{t('Common.Cancel').toLocaleUpperCase(locale())}</button>
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

function SelectedRoom({ room, onAbout, onClose }: { room: RoomInfo | null; onAbout: (game: string) => void; onClose: () => void }) {
  const me = useLobby().me?.login;
  const [password, setPassword] = useState('');
  useEffect(() => setPassword(''), [room?.id]);
  useMods();
  if (!room)
    return (
      <section className="card side-card">
        <MapPreview map={null} maxPlayers={0} slots={[]} height={260} />
        <span className="h2">{t('Games.ChooseRoom')}</span>
      </section>
    );
  const game = gameOf(room.game);
  // A native client of an older shell plays the Community Patch alone: the rooms of the other games are for the browser.
  const elsewhere = !runsHere(game);
  // A mod that this browser has not yet downloads on the click that joins: the room holds the seat meanwhile.
  const download = !elsewhere && !inBrowser(game) && game.status === 'download';
  const join = () => lobby.joinRoom(room.id, password || null);
  // A browser without File System Access gets no mods: the room of one cannot be joined from it.
  const unsupported = elsewhere || (download && modSupport() === 'no');
  const map = lobby.findMap(room.mapId);
  // A room of a saved game takes only its own people, each into his place.
  const notMine = !!room.resume && !room.slots.some((slot) => slot.state === SlotState.Open && slot.login === me);
  const full = room.players >= room.maxPlayers || notMine;
  const s = room.settings;
  const players = room.slots.filter((slot) => slot.state === SlotState.Player);
  return (
    <section className="card side-card">
      <MapPreview map={map} maxPlayers={room.maxPlayers} slots={room.slots} height={260} roomGame={game} />
      <div className="row sheet-head" style={{ gap: 10, minWidth: 0 }}>
        <SheetBack onClose={onClose} />
        <div className="stack" style={{ gap: 4, minWidth: 0, flex: 1 }}>
          <span className="h2 ellipsis">{room.name}</span>
          <span className="muted ellipsis">{f('Games.SelectedDetails', room.mapName, room.host)}</span>
        </div>
      </div>
      <div className="stack" style={{ gap: 8, minWidth: 0 }}>
        <span className="label">{t('Col.Game')}</span>
        <div className="row" style={{ gap: 10, minWidth: 0 }}>
          <GameIcon game={game} size={28} />
          <GameTag game={room.game} style={{ flex: 'none', maxWidth: '45%' }} />
          <span className="ellipsis" title={gameFull(room.game)}>{gameFull(room.game)}</span>
          <button className="btn link" style={{ flex: 'none', fontSize: 14 }} onClick={() => onAbout(game.id)}>{t('Games.AboutGame')}</button>
        </div>
      </div>
      <span className="faint">
        {f('Games.SelectedSettings', cashText(s.startingCash), s.limitSuperweapons ? t('Common.Limited') : t('Common.Unlimited'), spectatorsText(s))}
      </span>
      <div className="grow scroll stack" style={{ gap: 8 }}>
        <span className="label">{t('Games.InRoom')}</span>
        {players.map((slot) => (
          <div key={slot.index} className="row" style={{ gap: 10 }}>
            <span className="semibold">{slot.login}</span>
            {slot.isHost && <span className="faint">{t('Games.HostLower')}</span>}
          </div>
        ))}
      </div>
      <div className="stack" style={{ gap: 10 }}>
        {elsewhere && <ModUnavailable game={game} />}
        {download && !full && !room.inGame && (modSupport() === 'yes' ? (
          <div className="note-box">
            <svg width="20" height="20" viewBox="0 0 20 20" aria-hidden="true" style={{ flex: 'none', marginTop: 1 }}>
              <path d="M10 3 V13 M5.5 8.5 L10 13 L14.5 8.5 M4 16.5 H16" fill="none" stroke="var(--accent)" strokeWidth="1.8" />
            </svg>
            <span>{f('Games.ModNoteFolder', game.name, sizeText(game.size))}</span>
          </div>
        ) : <ModUnavailable game={game} />)}
        {room.hasPassword && (
          <input className="input" type="password" value={password} onChange={(e) => setPassword(e.target.value)} placeholder={t('Games.RoomPassword')} />
        )}
        <button className="btn primary" disabled={full || room.inGame || unsupported} style={{ width: '100%', overflow: 'hidden' }}
          onClick={() => void (download ? getMod(game, join) : lobby.run(join))}>
          <span className="ellipsis">
            {full ? t('Games.RoomFull') : elsewhere && nativeShell ? t('Games.BrowserOnly') : unsupported ? t('Games.ModNotHere')
              : download || (shellGames && lacksMod(game)) ? f('Games.DownloadAndJoin', sizeText(game.size)) : t('Games.Join')}
          </span>
        </button>
      </div>
    </section>
  );
}

/** A game with its version, as the card of a room names it; a name that holds its version, as Zero Hour 1.04, alone. */
export function gameFull(id: string) {
  const game = gameOf(id);
  return game.version && !game.name.includes(game.version) ? `${game.name} · ${game.version}` : game.name;
}

function NewRoom({ game: firstGame, onDone }: { game: string; onDone: () => void }) {
  const view = useLobby();
  const [game, setGame] = useState(firstGame);
  const info = gameOf(game);
  // The maps of the game; all of them from a lobby of before the games.
  const maps = useMemo(() => sortedMaps(info.maps.length ? view.maps.filter((m) => info.maps.includes(m.id)) : view.maps), [view.maps, view.games, game]);
  const [name, setName] = useState(() => f('Games.DefaultName', view.me?.login ?? ''));
  // The settings of the last room the player made.
  const kept = useMemo(keptRoom, []);
  // The map the player chose or played last in this game first, else Tournament Desert; until he picks one.
  const played = useMemo(() => recentMaps(view, game), [view.recent, game]);
  const offered = useMemo(() => {
    const chosen = kept.maps && typeof kept.maps[game] === 'string' ? [kept.maps[game]] : [];
    return [...chosen, ...played];
  }, [played, game]);
  const [mapId, setMapId] = useState(() => offeredMap(maps, offered, ['tournament-desert']));
  const picked = useRef(false);
  useEffect(() => {
    if (!picked.current || !maps.some((m) => m.id === mapId))
      setMapId(offeredMap(maps, offered, ['tournament-desert']));
  }, [maps, offered]);
  const [picking, setPicking] = useState(false);
  const mapButton = useRef<HTMLButtonElement>(null);
  const [password, setPassword] = useState('');
  const [cash, setCash] = useState(typeof kept.cash === 'number' && cashOptions.includes(kept.cash) ? kept.cash : 10000);
  const [vision, setVision] = useState(VISION_NORMAL);
  const [rated, setRated] = useState(kept.rated ?? true);
  const counts = liveCounts(view);
  const games = playable(view.games);
  const ladder = view.games.find((g) => g.ladder);
  useMods();
  // What each game says in the choice: how many play it, or how a mod gets here.
  const choiceNote = (g: GameInfo): Pick<PickerGame, 'note' | 'accent'> => !runsHere(g) ? { note: nativeShell ? t('Games.BrowserOnlyNote') : t('Games.ModNoBrowser') }
    : lacksMod(g)
      ? { note: modSupport() === 'no' ? t('Games.ModNoBrowser') : f('Games.GameDownloads', sizeText(g.size)), accent: true }
      : { note: f('Games.GamePlaying', counts.get(g.id)?.playing ?? 0) };
  // A native client of an older shell plays the Community Patch alone.
  const elsewhere = !runsHere(info);
  // A mod that this browser lacks downloads on CREATE, which makes the room first: it holds the seat meanwhile.
  const download = !elsewhere && info.status === 'download' && !inBrowser(info);
  const unsupported = elsewhere || (download && modSupport() === 'no');
  const [limitSuperweapons, setLimitSuperweapons] = useState(kept.limitSuperweapons ?? false);
  const [allowSpectators, setAllowSpectators] = useState(kept.allowSpectators ?? true);
  const [spectatorDelay, setSpectatorDelay] = useState(kept.spectatorDelay ?? true);
  const [quickEnd, setQuickEnd] = useState(kept.quickEnd ?? false);
  const map = maps.find((m) => m.id === mapId) ?? null;

  async function create(event: FormEvent) {
    event.preventDefault();
    const region = view.regions[0]?.id;
    if (!region) {
      lobby.showNotice(t('Error.NoRegions'));
      return;
    }
    keepRoom({ cash, limitSuperweapons, allowSpectators, spectatorDelay, rated, quickEnd, maps: { ...(kept.maps ?? {}), [game]: mapId } });
    const make = () => lobby.createRoom({
      name: name.trim(), mapId, region, password: password || null,
      settings: { startingCash: cash, limitSuperweapons, allowSpectators, spectatorDelay, vision, quickEnd, rated: rated && info.ladder && ratable({ startingCash: cash, vision }) },
      preset: RoomPreset.None,
      game: view.games.length ? game : null,
    });
    if (download) {
      await getMod(info, make);
      return;
    }
    const room = await lobby.run(() => lobby.createRoom({
      name: name.trim(), mapId, region, password: password || null,
      settings: { startingCash: cash, limitSuperweapons, allowSpectators, spectatorDelay, vision, quickEnd, rated: rated && info.ladder && ratable({ startingCash: cash, vision }) },
      preset: RoomPreset.None,
      game: view.games.length ? game : null,
    }));
    if (room)
      onDone();
  }

  return (
    <>
    <form className="card side-card" style={{ gap: 16 }} onSubmit={create}>
      <div className="row sheet-head" style={{ gap: 10 }}>
        <SheetBack onClose={onDone} />
        <span className="h2">{t('Games.NewRoom')}</span>
      </div>
      <div className="grow scroll stack" style={{ gap: 16 }}>
        <div className="stack" style={{ gap: 8 }}>
          <span className="label">{t('Col.Name')}</span>
          <input className="input" value={name} onChange={(e) => setName(e.target.value)} maxLength={40} required />
        </div>
        {games.length > 1 && (
          <div className="stack" style={{ gap: 8 }}>
            <GamePicker label={t('Col.Game')} value={game} onChange={setGame} inline closedNote={choiceNote(info).note}
              games={pickerGames(games.map((g) => g.id), counts, choiceNote)} />
            <span className="faint" style={{ fontSize: 13 }}>{t('Games.GameNote')}</span>
            {(download || elsewhere) && <ModUnavailable game={info} />}
          </div>
        )}
        <div className="stack" style={{ gap: 8 }}>
          <span className="label">{t('Col.Map')}</span>
          <MapPreview map={map} maxPlayers={map?.maxPlayers ?? 0} slots={[]} height={130} />
          <MapButton map={map} buttonRef={mapButton} onClick={() => setPicking(true)} />
        </div>
        <div className="stack" style={{ gap: 8 }}>
          <span className="label">{t('Games.StartingCash')}</span>
          <Segmented label={t('Games.StartingCash')} value={cash} onChange={setCash} options={cashOptions.map((c) => ({ value: c, label: cashText(c) }))} />
        </div>
        <div className="stack" style={{ gap: 8 }}>
          <span className="label">{t('Games.Vision')}</span>
          <Segmented label={t('Games.Vision')} value={vision} onChange={setVision} options={visionOptions()} />
        </div>
        <label className={'check' + (info.ladder && ratable({ startingCash: cash, vision }) ? '' : ' disabled')}>
          <input type="checkbox" checked={rated && info.ladder && ratable({ startingCash: cash, vision })} disabled={!info.ladder || !ratable({ startingCash: cash, vision })}
            onChange={(e) => setRated(e.target.checked)} />{t('Room.RatedGame')}
        </label>
        {!info.ladder && ladder && <span className="faint" style={{ fontSize: 13, marginTop: -8 }}>{f('Games.RatedLadderOnly', ladder.name)}</span>}
        <label className="check"><input type="checkbox" checked={limitSuperweapons} onChange={(e) => setLimitSuperweapons(e.target.checked)} />{t('Games.LimitSuperweapons')}</label>
        <label className="check"><input type="checkbox" checked={allowSpectators} onChange={(e) => setAllowSpectators(e.target.checked)} />{t('Games.AllowSpectators')}</label>
        <label className={'check' + (allowSpectators ? '' : ' disabled')} style={{ marginInlineStart: 24 }}>
          <input type="checkbox" checked={spectatorDelay} disabled={!allowSpectators} onChange={(e) => setSpectatorDelay(e.target.checked)} />{t('Games.SpectatorDelay')}
        </label>
        <label className="check"><input type="checkbox" checked={quickEnd} onChange={(e) => setQuickEnd(e.target.checked)} />{t('Games.QuickEnd')}</label>
        <div className="stack" style={{ gap: 8 }}>
          <span className="label">{t('Games.PasswordOptional')}</span>
          <input className="input" type="password" value={password} onChange={(e) => setPassword(e.target.value)} maxLength={64} />
        </div>
      </div>
      <div className="row" style={{ gap: 10 }}>
        <button className="btn primary grow" disabled={!mapId || unsupported} style={{ overflow: 'hidden' }}>
          <span className="ellipsis">{elsewhere && nativeShell ? t('Games.BrowserOnly') : unsupported ? t('Games.ModNotHere')
            : download || (shellGames && lacksMod(info)) ? f('Games.DownloadAndCreate', sizeText(info.size)) : t('Games.CreateButton')}</span>
        </button>
        <button type="button" className="btn secondary" style={{ height: 54 }} data-pad-back onClick={onDone}>{t('Common.Cancel')}</button>
      </div>
    </form>
    {/* Beside the form, not in it: Enter in its search does not send the form. */}
    {picking && (
      <MapPicker maps={maps} value={mapId} recent={played} favorites={view.favorites}
        onFavorite={(id, favorite) => void lobby.run(() => lobby.setFavoriteMap(id, favorite))}
        onPick={(id) => { picked.current = true; setMapId(id); setPicking(false); mapButton.current?.focus(); }}
        onClose={() => { setPicking(false); mapButton.current?.focus(); }} />
    )}
    </>
  );
}
