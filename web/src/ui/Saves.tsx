import { Fragment, useEffect, useMemo, useState } from 'react';
import type { SavedGameInfo, SavedGamePlayer } from '../contracts';
import { gameOf } from '../games';
import { useLobby } from '../hooks';
import { lobby } from '../lobby';
import { armyName, botName, colorOf, f, locale, t } from '../text';
import { gameFull } from './Games';
import { GameIcon, GameTag } from './GameTag';
import { MapPreview } from './MapPreview';
import { SheetBack } from './SheetBack';

/** The time of a game, h:mm:ss or m:ss. */
export const gameClock = (seconds: number) => {
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const sec = String(seconds % 60).padStart(2, '0');
  return h > 0 ? `${h}:${String(m).padStart(2, '0')}:${sec}` : `${m}:${sec}`;
};

function savedAt(iso: string) {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleString(locale(), { dateStyle: 'medium', timeStyle: 'short' });
}

const nameOf = (player: SavedGamePlayer) => (player.bot !== null ? botName(player.bot) : player.name);

/** The players of a save by their sides: a team together, a player of no team on his own. */
function saveSides(players: SavedGamePlayer[]) {
  const sides: SavedGamePlayer[][] = [];
  const byTeam = new Map<number, SavedGamePlayer[]>();
  for (const player of [...players].sort((a, b) => a.slot - b.slot)) {
    const side = player.team >= 0 ? byTeam.get(player.team) : undefined;
    if (side) {
      side.push(player);
      continue;
    }
    const fresh = [player];
    sides.push(fresh);
    if (player.team >= 0)
      byTeam.set(player.team, fresh);
  }
  return sides;
}

/**
 * TheSuperHackers @feature tedovichka 21/12/2026 SAVES: the saved games of the player's matches, the newest first, and
 * beside them the one chosen with its players, RESUME and Delete. A double click resumes a save at once.
 */
export function Saves() {
  const view = useLobby();
  const [savedId, setSavedId] = useState<string | null>(null);
  // On a phone the card of the save chosen covers the list as a page of its own, until its way back (styles.css .sheet-open).
  const [sheet, setSheet] = useState(false);
  const saves = useMemo(() => [...view.saved].sort((a, b) => Date.parse(b.savedAt) - Date.parse(a.savedAt)), [view.saved]);
  const selected = saves.find((s) => s.id === savedId) ?? saves[0] ?? null;
  // The save of the card went (deleted, or resumed into a match): the card that covered the list goes with it.
  useEffect(() => {
    if (sheet && !saves.some((s) => s.id === savedId))
      setSheet(false);
  }, [saves, sheet, savedId]);

  return (
    <div className={'games saves' + (sheet ? ' sheet-open' : '')}>
      <div className="stack" style={{ gap: 16, minHeight: 0, minWidth: 0 }}>
        <section className="card grow stack list-box" style={{ padding: 0, position: 'relative' }}>
          <div className="list-wide saves-wide">
            <div className="cols-saves list-head faint">
              <span>{t('Col.Name')}</span>
              <span>{t('Col.Game')}</span>
              <span>{t('Col.Map')}</span>
              <span>{t('Col.Length')}</span>
              <span>{t('Col.Date')}</span>
              <span>{t('Col.Players')}</span>
              <span />
            </div>
            <div className="grow scroll" style={{ overflowX: 'hidden' }}>
              {saves.map((save) => (
                <SaveRow key={save.id} save={save} selected={save.id === selected?.id}
                  onPick={() => { setSavedId(save.id); setSheet(true); }} />
              ))}
            </div>
          </div>
          {saves.length === 0 && <div className="empty-note">{t('Saves.None')}</div>}
        </section>
      </div>
      {selected ? <SelectedSave save={selected} onClose={() => setSheet(false)} />
        : (
          <section className="card side-card">
            <MapPreview map={null} maxPlayers={0} slots={[]} height={260} />
          </section>
        )}
    </div>
  );
}

function SaveRow({ save, selected, onPick }: { save: SavedGameInfo; selected: boolean; onPick: () => void }) {
  const game = gameOf(save.game);
  const sides = saveSides(save.players);
  return (
    <div className={'cols-saves list-row' + (selected ? ' selected' : '')} onClick={onPick}
      onDoubleClick={() => void lobby.run(() => lobby.resumeSaved(save.id))}>
      <span className="semibold ellipsis save-name">{save.name}</span>
      <GameTag game={save.game} />
      <span className="muted ellipsis save-map">{save.mapName || '—'}</span>
      <span className="save-clock">{gameClock(save.seconds)}</span>
      <span className="muted save-date">{savedAt(save.savedAt)}</span>
      <span className="ellipsis save-players" title={sides.map((side) => side.map(nameOf).join(', ')).join(' — ')}>
        {sides.map((side, i) => (
          <Fragment key={i}>
            {i > 0 && <span className="faint"> — </span>}
            {side.map((player, j) => (
              <Fragment key={player.slot}>
                {j > 0 && ', '}
                <span className="replay-swatch" style={{ background: colorOf(player.color, game) }} />
                <span className={player.defeated || player.bot !== null ? 'muted' : undefined}>{nameOf(player)}</span>
              </Fragment>
            ))}
          </Fragment>
        ))}
      </span>
      <span className="faint ellipsis save-kind">{save.autosave ? t('Games.Autosave') : t('Games.SavedGame')}</span>
    </div>
  );
}

/** The card of a saved game: its match, its players, and RESUME, which makes a room of it with the player in his place. */
function SelectedSave({ save, onClose }: { save: SavedGameInfo; onClose: () => void }) {
  const map = lobby.findMap(save.mapId);
  const game = gameOf(save.game);
  const players = [...save.players].sort((a, b) => a.slot - b.slot);
  return (
    <section className="card side-card">
      <MapPreview map={map} maxPlayers={map?.maxPlayers ?? 0} slots={[]} height={260} roomGame={game} />
      <div className="row sheet-head" style={{ gap: 10, minWidth: 0 }}>
        <SheetBack onClose={onClose} />
        <div className="stack" style={{ gap: 4, minWidth: 0, flex: 1 }}>
          <span className="h2 ellipsis">{save.name}</span>
          <span className="muted ellipsis">{`${save.mapName} · ${gameClock(save.seconds)} · ${savedAt(save.savedAt)}`}</span>
        </div>
      </div>
      <div className="row" style={{ gap: 10, minWidth: 0 }}>
        <GameIcon game={game} size={28} />
        <GameTag game={save.game} style={{ flex: 'none', maxWidth: '45%' }} />
        <span className="ellipsis">{gameFull(save.game)}</span>
      </div>
      <div className="grow scroll stack" style={{ gap: 8 }}>
        <span className="label">{t('Col.Players')}</span>
        {players.map((p) => (
          <div key={p.slot} className="save-player" style={{ opacity: p.defeated ? 0.45 : 1 }}>
            <span className="replay-swatch" style={{ background: colorOf(p.color, game) }} />
            <span className="semibold ellipsis">{nameOf(p)}</span>
            <span className="muted ellipsis">{armyName(p.army, game)}</span>
            <span className="muted ellipsis">{p.team >= 0 ? f('Room.Team', p.team + 1) : '—'}</span>
            <span className="faint ellipsis">{p.defeated ? t('MatchPlayers.Defeated') : ''}</span>
          </div>
        ))}
      </div>
      <div className="stack" style={{ gap: 10 }}>
        <button className="btn primary" style={{ width: '100%' }} onClick={() => void lobby.run(() => lobby.resumeSaved(save.id))}>{t('Games.Resume')}</button>
        <button className="btn link" style={{ alignSelf: 'flex-start' }} onClick={() => void lobby.run(() => lobby.deleteSaved(save.id))}>{t('Games.ForgetSave')}</button>
      </div>
    </section>
  );
}
