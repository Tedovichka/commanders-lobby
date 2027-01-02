import { useEffect, useMemo, useRef, useState } from 'react';
import { Army, BotDifficulty, Channels, isCustom, isTaken, ratable, SlotState, type MapInfo, type RoomInfo, type RoomSettings, type SlotChange, type SlotInfo } from '../contracts';
import { checkThisBrowser } from '../checks';
import { engine, nativeShell } from '../engine';
import { gameOf, gameSync, sizeText } from '../games';
import { modStore, modSupport } from '../modStore';
import { lobby } from '../lobby';
import { removableBots, slotControls } from '../mapBot';
import { customMaps } from '../maps';
import { useEngine, useGameFailure, useLobby, usePhone } from '../hooks';
import { armiesOf, armyName, botName, cashOptions, cashOrder, cashText, colorName, colorOf, f, paletteOf, problemText, spectatorsText, t, visionOptions, visionText } from '../text';
import { ChatInput, ChatLines } from './Chat';
import { GameTag } from './GameTag';
import { recentMaps, sortedMaps } from './Games';
import { MapPreview } from './MapPreview';
import { MapButton, MapPicker } from './MapPicker';
import { ArmyPicker, ColorPicker, TeamPicker } from './Pickers';
import { Segmented } from './Segmented';
import { allowFolder, getMod, ModProgress, ModUnavailable, useMods } from './ModGet';

/** RoomView: the header with the way back, the slots and the chat, and beside them the map, the settings and ready or start. */
export function Room({ room }: { room: RoomInfo }) {
  const view = useLobby();
  const meId = view.me?.id;
  const mySlot = room.slots.find((s) => s.state === SlotState.Player && s.userId === meId) ?? null;
  const isHost = mySlot?.isHost === true;
  // A room of a saved game changes nothing of the save: each person of its match comes into his own place.
  const resume = !!room.resume;
  const map = lobby.findMap(room.mapId);
  const download = useMapDownload(room);
  const game = gameOf(room.game);
  // The engine of this page loads the game of the room (games.ts): the seat is held meanwhile.
  const gettingGame = !!mySlot && (mySlot.gameProgress ?? 100) < 100;
  // The game of the room could not be had: the card says why, instead of waiting.
  const failure = useGameFailure();
  const gameFailed = failure?.game === game.id ? failure.message : null;
  const engineView = useEngine();
  const engineUp = (engineView.state === 'ready' || engineView.state === 'match') && !engineView.restarting;
  useMods();
  // A mod of the room that this browser lacks: it downloads here, while the room holds the seat.
  // A mod kept in this browser; the shell of the native client keeps its own, and loads it as the game of the room.
  const mod = game.status === 'download' && !nativeShell ? modStore.state(game.id) : null;

  // The checks of this browser while it is in the room, and again every minute, or every 10 s while they find a
  // problem, so that a fixed one clears soon: the others see what they find, and a match does not start with a
  // player who cannot play. An engine that comes up again, as with the game of the room, is checked at once.
  useEffect(() => {
    let live = true;
    let timer = 0;
    const run = async () => {
      const result = await checkThisBrowser();
      if (!live)
        return;
      void lobby.setChecks(result.problem, result.roundTripMs).catch(() => {});
      timer = window.setTimeout(() => void run(), result.problem ? 10000 : 60000);
    };
    void run();
    return () => {
      live = false;
      window.clearTimeout(timer);
    };
  }, [room.id, engineUp, engine.game.id]);

  // The army and the color that the player played this game with last, once a room he comes into: when
  // his army is still Random and that color is free. What he picks in the room stays his.
  const remembered = useRef<string | null>(null);
  useEffect(() => {
    if (!mySlot || remembered.current === room.id || !view.recent)
      return;
    remembered.current = room.id;
    const last = view.recent.matches.find((m) => m.game === game.id);
    if (!last || mySlot.army !== Army.Random)
      return;
    const change: SlotChange = {};
    if (last.army !== Army.Random && armiesOf(room.game ? game : null).includes(last.army))
      change.army = last.army;
    const taken = room.slots.some((s) => isTaken(s) && s.index !== mySlot.index && s.color === last.color);
    if (last.color >= 0 && last.color < paletteOf(game).length && mySlot.color < 0 && !taken)
      change.color = last.color;
    if (Object.keys(change).length > 0)
      void lobby.run(() => lobby.changeSlot(change));
  }, [room.id, mySlot?.index, view.recent]);

  // --- Starts on the map, as PickStart and ClearStart of the desktop client.
  const places = (slot: SlotInfo) => slotControls(slot, map, slot.index === mySlot?.index && !resume, isHost && !resume).start;
  const occupant = (start: number) => room.slots.find((s) => isTaken(s) && s.startPosition === start) ?? null;
  const nextWithoutStart = (from: number) =>
    room.slots.filter((s) => s.index >= from && s.startPosition < 0 && isTaken(s) && places(s)).sort((a, b) => a.index - b.index)[0] ?? null;
  const setStart = (slot: SlotInfo, start: number) =>
    slot.state === SlotState.Bot ? lobby.changeBot(slot.index, { startPosition: start }) : lobby.changeSlot({ startPosition: start });
  const pickStart = (start: number) =>
    void lobby.run(async () => {
      const there = occupant(start);
      if (there) {
        const next = nextWithoutStart(there.index + 1);
        await setStart(there, -1);
        if (next)
          await setStart(next, start);
        return;
      }
      const player = nextWithoutStart(0) ?? mySlot;
      if (player)
        await setStart(player, start);
    });
  const canPick = (start: number) => {
    if (start < 0 || start >= room.maxPlayers)
      return false;
    const there = occupant(start);
    return there ? places(there) : mySlot !== null || nextWithoutStart(0) !== null;
  };
  const clearStart = (start: number) => {
    const there = occupant(start);
    if (there && places(there))
      void lobby.run(() => setStart(there, -1));
  };

  // --- Ready and start.
  const players = room.slots.filter(isTaken);
  const othersReady = players.filter((p) => !p.isHost).every((p) => p.state === SlotState.Bot || p.ready);
  // The people of a saved game are all in its room before it plays on.
  const awaited = resume && room.slots.some((s) => s.state === SlotState.Open && !!s.login);
  // Nor with a problem of this browser, as while the game of the room comes up in it: the lobby would refuse the start.
  const canStart = isHost && players.length >= 2 && othersReady && !awaited && !gettingGame && !mySlot?.problem;
  const hint = !isHost ? t('Room.HintGuest') : players.length < 2 ? t('Room.HintNeedPlayer') : othersReady ? t('Room.HintAllReady') : t('Room.HintWaiting');
  const hasBots = players.some((p) => p.state === SlotState.Bot);

  return (
    <div className="room">
      <header className="room-head">
        <button className="btn secondary icon" title={t('Room.Leave')} onClick={() => void lobby.run(lobby.leaveRoom)}>
          <svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="var(--text)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round"><path d="M12.5,4 L6.5,10 L12.5,16" /></svg>
        </button>
        <div className="stack" style={{ gap: 2, minWidth: 0 }}>
          <span className="h2 ellipsis" style={{ fontSize: 32 }}>{room.name}</span>
          <div className="row" style={{ gap: 10, minWidth: 0 }}>
            <GameTag game={room.game} style={{ flex: 'none', maxWidth: 260 }} />
            <span className="muted ellipsis" style={{ fontSize: 15 }}>{f('Room.Subtitle', room.host, room.mapName)}{room.hasPassword ? t('Room.WithPassword') : ''}</span>
          </div>
        </div>
      </header>

      <div className="room-body">
        <div className="stack" style={{ gap: 16, minHeight: 0 }}>
          <section className="card" style={{ padding: 0 }}>
            <div className="cols-slots list-head faint">
              <span>{t('Col.Number')}</span>
              <span>{t('Col.Player')}</span>
              <span>{t('Col.Army')}</span>
              <span>{t('Col.Color')}</span>
              <span>{t('Col.Team')}</span>
              <span style={{ textAlign: 'end' }}>{t('Col.Status')}</span>
            </div>
            {/* Up to 32 places: eight rows show, the rest scroll; on a phone the page scrolls them (styles.css) */}
            <div className="scroll slot-list" style={{ maxHeight: 440 }}>
              {room.slots.filter((slot) => slot.index < room.maxPlayers).map((slot) => (
                <SlotRow key={slot.index} slot={slot} room={room} map={map} mine={slot.index === mySlot?.index} isHost={isHost} />
              ))}
            </div>
            {isHost && !resume && <QuickBots room={room} />}
          </section>
          <section className="card grow stack" style={{ padding: '16px 20px', gap: 8 }}>
            <span className="label" style={{ fontSize: 16 }}>{t('Room.Chat')}</span>
            <ChatLines channel={Channels.room(room.id)} times={false} />
            <ChatInput channel={Channels.room(room.id)} button={false} />
          </section>
        </div>

        <div className="stack room-side" style={{ gap: 16 }}>
          <section className="card stack room-map" style={{ padding: 18, gap: 12 }}>
            <MapPreview map={map} maxPlayers={room.maxPlayers} slots={room.slots} height={280} onPick={pickStart} onClear={clearStart} canPick={canPick} roomGame={game} />
            {isHost && !resume ? <MapChoice room={room} /> : (
              <div className="row" style={{ justifyContent: 'space-between', gap: 12 }}>
                <span className="h3 ellipsis" style={{ fontSize: 22 }}>{room.mapName}</span>
                <span className="muted" style={{ fontSize: 15 }}>{f('Room.UpTo', room.maxPlayers)}</span>
              </div>
            )}
            {download.status && !download.busy && <span className="muted" style={{ fontSize: 14 }}>{download.status}</span>}
            {download.failed && <button className="btn secondary" style={{ alignSelf: 'flex-start' }} onClick={download.retry}>{t('Room.MapRetry')}</button>}
          </section>
          <RoomSettingsCard room={room} isHost={isHost && !resume} hasBots={hasBots} />
          <span className="grow" />
          <div className="stack" style={{ gap: 10 }}>
            {mySlot?.problem && <span className="settings-note" style={{ color: 'var(--bad)', fontSize: 14 }}>{f('Room.CannotPlay', problemText(mySlot.problem))}</span>}
            <span className="faint">{hint}</span>
            {isHost ? (
              <button className="btn primary" style={{ height: 60, width: '100%' }} disabled={!canStart || download.busy}
                onClick={() => void lobby.run(lobby.startGame)}>{t('Room.Start')}</button>
            ) : mySlot ? (
              <button className="btn primary" style={{ height: 60, width: '100%' }} disabled={download.busy || gettingGame || (!mySlot.ready && !!mySlot.problem)}
                onClick={() => void lobby.run(() => lobby.setReady(!mySlot.ready))}>
                {mySlot.ready ? t('Room.NotReadyButton') : t('Room.ReadyButton')}
              </button>
            ) : null}
          </div>
        </div>
      </div>

      {gettingGame && !download.busy && (
        <div className="overlay" style={{ background: 'transparent', pointerEvents: 'none' }}>
          <div className="card stack" style={{ width: 520, maxWidth: '100%', padding: '28px 32px', gap: 14, borderColor: 'var(--accent)', pointerEvents: 'auto' }}>
            <span className="label" style={{ fontSize: 16 }}>{t('Room.GameLoad')}</span>
            <span className="h3 ellipsis" style={{ fontSize: 22 }}>{game.name}</span>
            {mod?.status === 'downloading' ? <ModProgress game={game} state={mod} onCancel={() => void lobby.run(lobby.leaveRoom)} /> : gameFailed ? (
              <>
                <span className="settings-note" style={{ color: 'var(--bad)' }}>{f('Room.GameFailed', game.name, gameFailed)}</span>
                <div className="row" style={{ gap: 12, justifyContent: 'flex-end' }}>
                  <button className="btn primary" style={{ height: 48 }} onClick={() => gameSync.retry()}>{t('Room.GameRetry')}</button>
                  <button className="btn secondary" style={{ width: 180 }} onClick={() => void lobby.run(lobby.leaveRoom)}>{t('Room.LeaveShort')}</button>
                </div>
              </>
            ) : (
              <>
                <div className="progress"><div style={{ width: `${Math.max(3, mySlot?.gameProgress ?? 0)}%` }} /></div>
                {mod && mod.status === 'error' && <span className="settings-note" style={{ color: 'var(--bad)' }}>{mod.error}</span>}
                {mod && mod.status !== 'ready' && <ModUnavailable game={game} />}
                <span className="faint">{mod && mod.status !== 'ready' ? f('Room.ModNeeded', game.name, sizeText(game.size)) : f('Room.GameLoadNote', game.name)}</span>
                <div className="row" style={{ gap: 12, justifyContent: 'flex-end' }}>
                  {mod?.status === 'permission' && <button className="btn primary" style={{ height: 48 }} onClick={() => void allowFolder(game)}>{t('Mods.AllowFolder')}</button>}
                  {mod && modSupport() !== 'no' && ['missing', 'old', 'error', 'unknown'].includes(mod.status) && (
                    <button className="btn primary" style={{ height: 48 }} onClick={() => void getMod(game)}>{f('Room.ModDownload', sizeText(game.size))}</button>
                  )}
                  <button className="btn secondary" style={{ width: 180 }} onClick={() => void lobby.run(lobby.leaveRoom)}>{t('Common.Cancel')}</button>
                </div>
              </>
            )}
          </div>
        </div>
      )}
      {download.busy && (
        <div className="overlay" style={{ background: 'transparent', pointerEvents: 'none' }}>
          <div className="card stack" style={{ width: 520, padding: '28px 32px', gap: 14, borderColor: 'var(--accent)', pointerEvents: 'auto' }}>
            <span className="label" style={{ fontSize: 16 }}>{t('Room.MapDownload')}</span>
            <span className="h3 ellipsis" style={{ fontSize: 22 }}>{map?.name ?? room.mapName}</span>
            <div className="progress"><div style={{ width: `${download.percent}%` }} /></div>
            <button className="btn secondary" style={{ alignSelf: 'flex-end', width: 180 }} onClick={() => void lobby.run(lobby.leaveRoom)}>{t('Common.Cancel')}</button>
          </div>
        </div>
      )}
    </div>
  );
}

function CrownIcon() {
  return (
    <svg width="16" height="16" viewBox="0 0 16 16" fill="none" stroke="var(--host)" strokeWidth="1.5" strokeLinejoin="round" style={{ flex: 'none' }}>
      <path d="M2.5,12.5 L3.5,5 L6.5,8 L8,3.5 L9.5,8 L12.5,5 L13.5,12.5 Z" />
    </svg>
  );
}

/** The host's quick bots: one of a difficulty into the first open slot, hard bots into every open slot, or none. */
function QuickBots({ room }: { room: RoomInfo }) {
  const inRoom = room.slots.filter((s) => s.index < room.maxPlayers);
  const open = inRoom.filter((s) => s.state === SlotState.Open).sort((a, b) => a.index - b.index);
  const bots = removableBots(inRoom);
  const add = (difficulty: BotDifficulty) => {
    const slot = open[0];
    if (slot)
      void lobby.run(() => lobby.setBot(slot.index, difficulty));
  };
  // One call a slot, in turn: a room has 32 at most, under the lobby's 40 calls at once.
  const fill = () => void lobby.run(async () => {
    for (const slot of open)
      await lobby.setBot(slot.index, BotDifficulty.Hard);
  });
  const clear = () => void lobby.run(async () => {
    for (const slot of bots)
      await lobby.setBot(slot.index, null);
  });
  const button = { height: 32, padding: '0 12px' };
  return (
    <div className="row" style={{ gap: 8, padding: '10px 20px', borderTop: '1px solid var(--line)', flexWrap: 'wrap' }}>
      <button className="btn secondary" style={button} disabled={!open.length} onClick={() => add(BotDifficulty.Easy)}>{t('Room.AddEasy')}</button>
      <button className="btn secondary" style={button} disabled={!open.length} onClick={() => add(BotDifficulty.Medium)}>{t('Room.AddMedium')}</button>
      <button className="btn secondary" style={button} disabled={!open.length} onClick={() => add(BotDifficulty.Hard)}>{t('Room.AddHard')}</button>
      <span className="grow" />
      <button className="btn secondary" style={button} disabled={!open.length} title={t('Room.FillBotsTip')} onClick={fill}>{t('Room.FillBots')}</button>
      <button className="btn secondary" style={button} disabled={!bots.length} onClick={clear}>{t('Room.ClearBots')}</button>
    </div>
  );
}

/**
 * The host's way to be rid of a player: out of this room, or out of all of his rooms and his chat (the list on the page
 * of the chat). Words on a computer; a compact page has no room for them beside a name in every language, and shows
 * the signs (styles.css).
 */
function KickAndBan({ userId }: { userId: string }) {
  return (
    <span className="slot-out">
      <button className="btn secondary" aria-label={t('Room.Kick')} title={t('Room.Kick')} onClick={() => void lobby.run(() => lobby.kick(userId))}>
        <span>{t('Room.Kick')}</span>
        <svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
          <path d="M8,3 H4 V17 H8" /><path d="M8.5,10 H17 M13.5,6.5 L17,10 L13.5,13.5" />
        </svg>
      </button>
      <button className="btn secondary ban" aria-label={t('Room.Ban')} title={t('Room.Ban')} onClick={() => void lobby.run(() => lobby.ban(userId))}>
        <span>{t('Room.Ban')}</span>
        <svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="currentColor" strokeWidth="1.8" strokeLinecap="round" aria-hidden="true">
          <circle cx="10" cy="10" r="7" /><path d="M5.1,5.1 L14.9,14.9" />
        </svg>
      </button>
    </span>
  );
}

function LockIcon() {
  return (
    <svg width="14" height="14" viewBox="0 0 14 14" fill="none" stroke="var(--text)" strokeWidth="1.5" strokeLinejoin="round" style={{ flex: 'none', opacity: 0.6 }}>
      <rect x="2.5" y="6.5" width="9" height="6" rx="1" /><path d="M4.5,6.5 V4.5 a2.5,2.5 0 0 1 5,0 V6.5" />
    </svg>
  );
}

function SlotRow({ slot, room, map, mine, isHost }: { slot: SlotInfo; room: RoomInfo; map: MapInfo | null; mine: boolean; isHost: boolean }) {
  const bot = slot.state === SlotState.Bot;
  const player = slot.state === SlotState.Player;
  const resume = !!room.resume;
  const can = slotControls(slot, map, mine && !resume, isHost && !resume);
  const change = (c: SlotChange) => void lobby.run(() => (bot ? lobby.changeBot(slot.index, c) : lobby.changeSlot(c)));
  const taken = useMemo(() => new Set(room.slots.filter((s) => isTaken(s) && s.index !== slot.index && s.color >= 0).map((s) => s.color)), [room.slots, slot.index]);
  const game = room.game ? gameOf(room.game) : null;
  // A phone has no room in a slot for the row of five teams: the team is a choice over the page there, as the color.
  const phone = usePhone();

  let name: React.ReactNode;
  if (bot) {
    name = (
      <>
        {slot.locked && <LockIcon />}
        {can.difficulty ? (
          <Segmented compact label={botName(slot.bot)} value={slot.bot ?? BotDifficulty.Hard}
            onChange={(d) => void lobby.run(() => lobby.setBot(slot.index, d))}
            options={[{ value: BotDifficulty.Easy, label: t('Bot.EasyShort') }, { value: BotDifficulty.Medium, label: t('Bot.MediumShort') },
              { value: BotDifficulty.Hard, label: t('Bot.HardShort') }]} />
        ) : <span className="semibold">{botName(slot.bot)}</span>}
        {can.remove && (
          <button className="btn secondary" style={{ width: 36, height: 36, padding: 0 }} title={t('Room.RemoveBotTip')} onClick={() => void lobby.run(() => lobby.setBot(slot.index, null))}>
            <svg width="16" height="16" viewBox="0 0 16 16" stroke="var(--text)" strokeWidth="1.8" strokeLinecap="round"><path d="M4,4 L12,12 M12,4 L4,12" /></svg>
          </button>
        )}
      </>
    );
  } else if (player) {
    name = (
      <>
        {slot.isHost && <CrownIcon />}<span className="semibold ellipsis">{slot.login}</span>
        {(slot.roundTripMs ?? -1) >= 0 && <span className="faint" style={{ fontSize: 13 }} title={t('Room.RoundTripTip')}>{f('MatchPlayers.Ping', slot.roundTripMs ?? 0)}</span>}
        {isHost && !mine && slot.userId && <KickAndBan userId={slot.userId} />}
      </>
    );
  } else if (resume && slot.state === SlotState.Open && slot.login) {
    // The place of a person of the saved game who is not in the room yet.
    name = <span className="semibold ellipsis" style={{ opacity: 0.45 }}>{slot.login}</span>;
  } else if (isHost && slot.state === SlotState.Open && !resume) {
    name = <button className="btn secondary" style={{ height: 36, padding: '0 14px' }} title={t('Room.AddBotTip')} onClick={() => void lobby.run(() => lobby.setBot(slot.index, BotDifficulty.Hard))}>{t('Room.AddBot')}</button>;
  } else {
    name = <span className="semibold" style={{ opacity: 0.45 }}>{slot.state === SlotState.Closed ? t('Room.Closed') : t('Room.Open')}</span>;
  }

  const status = !isTaken(slot) ? null
    : bot ? <span className="muted">{t('Room.Bot')}</span>
      : slot.problem ? <span className="semibold" style={{ color: 'var(--bad)' }} title={problemText(slot.problem)}>{t('Room.CannotPlayShort')}</span>
      : (slot.gameProgress ?? 100) < 100 ? <span className="muted" title={gameOf(room.game).name}>{f('Room.GameLoading', slot.gameProgress ?? 0)}</span>
      : slot.mapProgress < 100 ? <span className="muted">{f('Room.MapLoading', slot.mapProgress)}</span>
        : slot.isHost ? <span className="semibold" style={{ color: 'var(--host)' }}>{t('Room.Host')}</span>
          : slot.ready ? <span className="semibold good">{t('Room.Ready')}</span> : <span className="muted">{t('Room.NotReady')}</span>;

  return (
    <div className={'cols-slots slot-row' + (mine ? ' mine' : '') + (isTaken(slot) ? '' : ' empty')}>
      <span className="faint" style={{ fontSize: 16 }}>{slot.index + 1}</span>
      <div className="row" style={{ gap: 8, minWidth: 0 }}>{name}</div>
      {can.army ? (
        <ArmyPicker value={slot.army} game={game} onChange={(army) => change({ army })} />
      ) : <span className="muted ellipsis">{isTaken(slot) ? armyName(slot.army, game) : '—'}</span>}
      {can.color ? (
        <ColorPicker value={slot.color} taken={taken} game={game} onChange={(color) => change({ color })} />
      ) : isTaken(slot) ? <span className="swatch" style={{ background: colorOf(slot.color, game) }} title={colorName(slot.color, game)} /> : <span />}
      {can.team && phone ? <TeamPicker value={slot.team} onChange={(team) => change({ team })} /> : can.team ? (
        <Segmented compact label={t('Col.Team')} value={slot.team} onChange={(team) => change({ team })}
          options={[{ value: -1, label: '—', title: t('Room.NoTeam') }, ...[0, 1, 2, 3].map((team) => ({ value: team, label: String(team + 1), title: f('Room.Team', team + 1) }))]} />
      ) : <span className="muted">{isTaken(slot) && slot.team >= 0 ? f('Room.Team', slot.team + 1) : '—'}</span>}
      <span style={{ textAlign: 'end' }}>{status}</span>
    </div>
  );
}

function MapChoice({ room }: { room: RoomInfo }) {
  const view = useLobby();
  // The maps of the room's game; all from a lobby of before the games.
  const maps = useMemo(() => {
    const ofGame = gameOf(room.game).maps;
    return sortedMaps(ofGame.length ? view.maps.filter((m) => ofGame.includes(m.id)) : view.maps);
  }, [view.maps, view.games, room.game]);
  const players = room.slots.filter(isTaken).length;
  const [picking, setPicking] = useState(false);
  const button = useRef<HTMLButtonElement>(null);
  const close = () => {
    setPicking(false);
    button.current?.focus();
  };
  return (
    <>
      <MapButton map={maps.find((m) => m.id === room.mapId) ?? null} fallbackName={room.mapName} buttonRef={button} onClick={() => setPicking(true)} />
      {picking && (
        <MapPicker maps={maps} value={room.mapId} recent={recentMaps(view, gameOf(room.game).id)} minPlayers={players}
          favorites={view.favorites} onFavorite={(id, favorite) => void lobby.run(() => lobby.setFavoriteMap(id, favorite))}
          onPick={(id) => {
            close();
            if (id !== room.mapId)
              void lobby.run(() => lobby.setMap(id));
          }} onClose={close} />
      )}
    </>
  );
}

function RoomSettingsCard({ room, isHost, hasBots }: { room: RoomInfo; isHost: boolean; hasBots: boolean }) {
  const s = room.settings;
  const view = useLobby();
  // Only the ladder's game is rated; a lobby of before the games rates its one game.
  const offLadder = view.games.length > 0 && !gameOf(room.game).ladder;
  const ladder = view.games.find((g) => g.ladder);
  const set = (change: Partial<RoomSettings>) => void lobby.run(() => lobby.setSettings({ ...s, ...change }));
  // Two in a row, the delay of the spectators beside them: without Rated, Quick end takes its place.
  const quickEnd = <label className="check"><input type="checkbox" checked={!!s.quickEnd} onChange={(e) => set({ quickEnd: e.target.checked })} />{t('Games.QuickEnd')}</label>;
  return (
    <section className="card stack" style={{ padding: 18, gap: 10 }}>
      <span className="label" style={{ fontSize: 16 }}>{t('Room.Settings')}</span>
      {isHost ? (
        <div className="stack" style={{ gap: 2 }}>
          <div className="setting-row" style={{ marginBottom: 4 }}>
            <span className="muted">{t('Room.StartingCash')}</span>
            <Segmented compact label={t('Room.StartingCash')} value={s.startingCash} onChange={(cash) => set({ startingCash: cash })}
              options={[...new Set([...cashOptions, s.startingCash])].sort(cashOrder).map((c) => ({ value: c, label: cashText(c) }))} />
          </div>
          <div className="setting-row" style={{ marginBottom: 4 }}>
            <span className="muted">{t('Room.Vision')}</span>
            <Segmented label={t('Room.Vision')} value={s.vision ?? 0} onChange={(vision) => set({ vision })} options={visionOptions()} />
          </div>
          <div className="checks-2">
            {!offLadder && (
              <label className={'check' + (hasBots || !ratable(s) ? ' disabled' : '')} title={t('Room.RatedBots')}>
                <input type="checkbox" checked={s.rated && !hasBots && ratable(s)} disabled={hasBots || !ratable(s)} onChange={(e) => set({ rated: e.target.checked })} />{t('Room.Rated')}
              </label>
            )}
            <label className="check"><input type="checkbox" checked={s.limitSuperweapons} onChange={(e) => set({ limitSuperweapons: e.target.checked })} />{t('Games.LimitSuperweapons')}</label>
            {offLadder && quickEnd}
            <label className="check"><input type="checkbox" checked={s.allowSpectators} onChange={(e) => set({ allowSpectators: e.target.checked })} />{t('Room.Spectators')}</label>
            <label className={'check' + (s.allowSpectators ? '' : ' disabled')}>
              <input type="checkbox" checked={s.spectatorDelay} disabled={!s.allowSpectators} onChange={(e) => set({ spectatorDelay: e.target.checked })} />{t('Room.SpectatorDelayShort')}
            </label>
            {!offLadder && quickEnd}
          </div>
        </div>
      ) : (
        <div className="stack" style={{ gap: 10 }}>
          <div className="setting-row"><span className="muted">{t('Room.StartingCash')}</span><span>{cashText(s.startingCash)}</span></div>
          <div className="setting-row"><span className="muted">{t('Room.Vision')}</span><span>{visionText(s.vision)}</span></div>
          <div className="setting-row"><span className="muted">{t('Room.Superweapons')}</span><span>{s.limitSuperweapons ? t('Common.Limited') : t('Common.Unlimited')}</span></div>
          <div className="setting-row"><span className="muted">{t('Room.Spectators')}</span><span>{spectatorsText(s)}</span></div>
          <div className="setting-row"><span className="muted">{t('Games.QuickEnd')}</span><span>{s.quickEnd ? t('Room.RatedYes') : t('Room.RatedNo')}</span></div>
          <div className="setting-row"><span className="muted">{t('Room.Rated')}</span>
            <span className="ellipsis" style={{ minWidth: 0 }}>{offLadder && ladder ? f('Games.RatedLadderOnly', ladder.name) : hasBots ? t('Room.RatedBots') : s.rated ? t('Room.RatedYes') : t('Room.RatedNo')}</span>
          </div>
        </div>
      )}
    </section>
  );
}

/** The files of a custom map of the room, downloaded from the lobby, with their progress for the others. */
function useMapDownload(room: RoomInfo) {
  const [status, setStatus] = useState('');
  const [busy, setBusy] = useState(false);
  const [failed, setFailed] = useState(false);
  const [percent, setPercent] = useState(0);
  const [attempt, setAttempt] = useState(0);
  const view = useLobby();
  const game = useEngine();
  const gameUp = game.state === 'ready';
  const map = view.maps.find((m) => m.id === room.mapId) ?? null;

  // A room on a map that the page does not know: the list of the lobby again.
  useEffect(() => {
    if (!map)
      void lobby.refreshMaps().catch(() => {});
  }, [room.mapId, map === null]);

  useEffect(() => {
    if (!map || !isCustom(map)) {
      setStatus('');
      setFailed(false);
      return;
    }
    let live = true;
    let reported = -1;
    // The others in the room see how far the download is, in steps of 5 percent. 100 only once the game itself lists
    // the files of the map: the room starts no match on a map that a player's game lacks.
    const report = (value: number) => {
      if (!live || (value !== 100 && reported >= 0 && value < reported + 5))
        return;
      reported = value;
      void lobby.setMapProgress(value).catch(() => {});
    };
    const downloading = !customMaps.has(map);
    setFailed(false);
    if (downloading) {
      setBusy(true);
      setPercent(0);
      setStatus(t('Room.MapDownload'));
      report(0);
    }
    customMaps
      .putInEngine(map, (share) => {
        if (!live)
          return;
        const value = Math.min(1, share) * 100;
        setPercent(value);
        setStatus(f('Room.MapProgress', value));
        report(Math.min(99, Math.floor(value)));
      })
      .then((there) => {
        if (there) {
          report(100);
          if (live)
            setStatus(downloading ? t('Room.MapDownloaded') : '');
          return;
        }
        // Not in the game: while it starts it takes the map once it is up; when up and still without it, try again.
        report(99);
        if (live) {
          setStatus(t(gameUp ? 'Room.MapNotInGame' : 'Room.MapWaitsForGame'));
          setFailed(gameUp);
        }
      })
      .catch((error: unknown) => {
        if (!live)
          return;
        setStatus(error instanceof Error ? error.message : String(error));
        setFailed(true);
      })
      .finally(() => live && setBusy(false));
    return () => {
      live = false;
    };
  }, [map?.id, attempt, gameUp]);

  return { status, busy, failed, percent, retry: () => setAttempt((n) => n + 1) };
}
