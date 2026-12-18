import { useEffect, useState } from 'react';
import { Army, BotDifficulty, MatchPlayerState, type GameInfo, type GameTicket, type MatchPlayerStatus } from '../contracts';
import { gameOf } from '../games';
import { lobby } from '../lobby';
import { armyName, botName, colorOf, f, t } from '../text';
import { GameTag } from './GameTag';

export interface PlayerCard { name: string; army: string; color: string; team: string; bot: boolean }

/** TicketPlayers of the desktop client: the players and bots of the game options of a ticket, their armies as their game names them. */
export function ticketPlayers(gameOptions: string, game?: GameInfo | null): PlayerCard[] {
  const players: PlayerCard[] = [];
  // ";S=" and not "S=": the options start with "US=".
  const start = gameOptions.indexOf(';S=');
  if (start < 0)
    return players;
  const army = (value: number) => game?.armies.some((a) => a.template === value) || (Object.values(Army) as number[]).includes(value)
    ? armyName(value as Army, game) : '?';
  const team = (value: number) => (value >= 0 ? f('Room.Team', value + 1) : '');
  for (const entry of gameOptions.slice(start + 3).replace(/;+$/, '').split(':')) {
    if (entry.startsWith('C')) {
      // A bot: C<difficulty>,<color>,<army>,<start>,<team>
      const bot = entry.slice(1).split(',');
      if (bot.length >= 5) {
        const difficulty = bot[0] === 'E' ? BotDifficulty.Easy : bot[0] === 'M' ? BotDifficulty.Medium : BotDifficulty.Hard;
        players.push({ name: botName(difficulty), army: army(Number(bot[2])), color: colorOf(Number(bot[1]), game), team: team(Number(bot[4])), bot: true });
      }
      continue;
    }
    if (!entry.startsWith('H'))
      continue;
    const fields = entry.slice(1).split(',');
    if (fields.length < 8 || Number(fields[5]) === -2)
      continue; // the observer of a spectator ticket
    players.push({ name: fields[0], army: army(Number(fields[5])), color: colorOf(Number(fields[4]), game), team: team(Number(fields[7])), bot: false });
  }
  return players;
}

/** LoadingView: the map, the players and who of them is in, while the game loads the match under it. */
export function Loading({ ticket, roomName, percent = -1 }: { ticket: GameTicket; roomName: string | null; percent?: number }) {
  const [statuses, setStatuses] = useState<MatchPlayerStatus[]>([]);
  const players = ticketPlayers(ticket.gameOptions, gameOf(ticket.game));
  const mapName = lobby.findMap(ticket.mapId)?.name ?? '';

  useEffect(() => {
    let live = true;
    const poll = async () => {
      try {
        const list = await lobby.matchPlayers(ticket.matchId);
        if (live)
          setStatuses(list);
      } catch {
        // A hiccup: the next time.
      }
    };
    void poll();
    const timer = window.setInterval(poll, 2000);
    return () => {
      live = false;
      window.clearInterval(timer);
    };
  }, [ticket.matchId]);

  const many = players.length > 8;
  const everyoneIn = statuses.length > 0 && statuses.filter((s) => s.bot === null).every((s) => s.state === MatchPlayerState.Playing);
  return (
    <div className="loading">
      <div className="stack" style={{ gap: 6 }}>
        <span className="label" style={{ fontSize: 16 }}>{ticket.spectator ? t('Loading.Spectator') : t('Loading.Starting')}</span>
        <span className="h1 ellipsis" style={{ fontSize: 64 }}>{mapName}</span>
        <div className="row" style={{ gap: 10, minWidth: 0 }}>
          <GameTag game={ticket.game} style={{ flex: 'none' }} />
          <span className="muted ellipsis">{roomName ?? t('Loading.Rejoin')}</span>
        </div>
      </div>
      <div className={'player-cards' + (many ? ' many' : '')}>
        {players.map((p, i) => {
          const status = p.bot ? null : statuses.find((s) => s.bot === null && s.name === p.name);
          const isIn = status?.state === MatchPlayerState.Playing;
          const statusText = !status ? '' : isIn ? t('Loading.PlayerIn')
            : status.state === MatchPlayerState.Lost ? t('MatchPlayers.Lost') : status.state === MatchPlayerState.Defeated ? t('MatchPlayers.Defeated') : t('Loading.PlayerComing');
          return (
            <div key={i} className="card player-card">
              <div className="bar" style={{ background: p.color }} />
              <div className="body">
                <div className="row" style={{ justifyContent: 'space-between', gap: 12 }}>
                  <span className="display ellipsis" style={{ fontSize: many ? 17 : 32 }}>{p.name}</span>
                  <span className={'label' + (isIn ? ' good' : '')} style={{ fontSize: many ? 11 : 14, color: isIn ? 'var(--good)' : undefined }}>{statusText}</span>
                </div>
                <div className="row muted" style={{ justifyContent: 'space-between', gap: 12, fontSize: many ? 12 : 16 }}>
                  <span className="ellipsis">{p.army}</span>
                  <span>{p.team}</span>
                </div>
              </div>
            </div>
          );
        })}
      </div>
      <div className="stack" style={{ gap: 10 }}>
        <span style={{ fontSize: 18 }}>{everyoneIn ? t('Loading.Beginning') : t('Loading.WaitingForPlayers')}</span>
        {/* How far the load is, as a line from start to end, once the game says */}
        {percent >= 0 ? <div className="progress"><div style={{ width: `${Math.min(100, percent)}%` }} /></div> : <div className="progress unknown"><div /></div>}
      </div>
    </div>
  );
}
