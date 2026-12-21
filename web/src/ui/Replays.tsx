import { Fragment, useEffect, useRef, useState } from 'react';
import { Routes, type ReplayInfo } from '../contracts';
import { engine, nativeShell, shellGames } from '../engine';
import { gameOf, gameSync, inBrowser, sizeText } from '../games';
import { useEngine, useLobby, useWatch } from '../hooks';
import { lobby } from '../lobby';
import { modStore, modSupport } from '../modStore';
import { downloadLink, nextSort, replayLength, replayQuery, replaySides, type ReplayOrder, type ReplaySortKey } from '../replays';
import { botName, colorOf, f, locale, t } from '../text';
import { watchClick, watchVerdict } from '../watchRule';
import { GameTag } from './GameTag';
import { getMod, useMods } from './ModGet';

/** The replays of a page of the list, and of each MORE. */
const PAGE = 50;

function playedAt(iso: string) {
  const date = new Date(iso);
  return Number.isNaN(date.getTime()) ? '' : date.toLocaleString(locale(), { dateStyle: 'medium', timeStyle: 'short' });
}

/**
 * The replays of the games of the lobby, the newest first: a column header sorts by it, again the other way; ONLY MINE
 * keeps the games of the player. Each row downloads its .rep, and WATCH has a game server play it for the player.
 */
export function Replays() {
  const view = useLobby();
  const [order, setOrder] = useState<{ sort: ReplaySortKey; order: ReplayOrder }>({ sort: 'date', order: 'desc' });
  const [mine, setMine] = useState(false);
  const [rows, setRows] = useState<ReplayInfo[]>([]);
  const [total, setTotal] = useState(0);
  const [loading, setLoading] = useState(true);
  // The last page asked for: an answer to an older question, of another order, comes too late and is dropped.
  const asked = useRef(0);

  const load = (offset: number) => {
    const ask = ++asked.current;
    setLoading(true);
    void lobby.run(async () => {
      try {
        const page = await lobby.replays(replayQuery({ ...order, offset, limit: PAGE, mine: mine && !!view.me }));
        if (ask !== asked.current)
          return;
        setRows((before) => (offset === 0 ? page.replays : [...before, ...page.replays]));
        setTotal(page.total);
      } finally {
        if (ask === asked.current)
          setLoading(false);
      }
    });
  };
  useEffect(() => load(0), [order, mine, view.me?.id]);

  const head = (sort: ReplaySortKey, label: string) => {
    const on = order.sort === sort;
    return (
      <button type="button" className={'sort-head' + (on ? ' on' : '')} onClick={() => setOrder(nextSort(order, sort))}
        aria-sort={on ? (order.order === 'asc' ? 'ascending' : 'descending') : undefined}>
        <span className="ellipsis">{label}</span>
        {on && <span aria-hidden="true">{order.order === 'asc' ? '▲' : '▼'}</span>}
      </button>
    );
  };

  return (
    <div className="replays">
      {view.me && (
        <div className="toolbar">
          <label className="check"><input type="checkbox" checked={mine} onChange={(e) => setMine(e.target.checked)} />{t('Replays.OnlyMine')}</label>
        </div>
      )}
      <section className="card grow stack list-box" style={{ padding: 0, position: 'relative' }}>
        <div className="list-wide replays-wide">
          <div className="cols-replays list-head faint">
            {head('date', t('Col.Date'))}
            <span className="replay-game-head">{t('Col.Game')}</span>
            {head('map', t('Col.Map'))}
            {head('players', t('Col.Players'))}
            {head('length', t('Col.Length'))}
            <span />
          </div>
          <div className="grow scroll" style={{ overflowX: 'hidden' }}>
            {rows.map((replay) => <ReplayRow key={replay.matchId} replay={replay} />)}
            {rows.length < total && (
              <div className="replays-more">
                <button className="btn secondary small" disabled={loading} onClick={() => load(rows.length)}>{t('Replays.More')}</button>
              </div>
            )}
          </div>
        </div>
        {!loading && rows.length === 0 && <div className="empty-note">{t('Replays.None')}</div>}
      </section>
    </div>
  );
}

function ReplayRow({ replay }: { replay: ReplayInfo }) {
  const game = gameOf(replay.game);
  const sides = replaySides(replay.players);
  const nameOf = (bot: ReplayInfo['players'][number]) => (bot.bot !== null ? botName(bot.bot) : bot.name);
  return (
    <div className="cols-replays list-row match">
      <span className="replay-date">{playedAt(replay.playedAt)}</span>
      <GameTag game={replay.game} />
      <span className="muted ellipsis replay-map">{replay.mapName || '—'}</span>
      <span className="ellipsis replay-players" title={sides.map((side) => side.map(nameOf).join(', ')).join(' — ')}>
        {sides.map((side, i) => (
          <Fragment key={i}>
            {i > 0 && <span className="faint"> — </span>}
            {side.map((player, j) => (
              <Fragment key={j}>
                {j > 0 && ', '}
                <span className="replay-swatch" style={{ background: colorOf(player.color, game) }} />
                <span className={player.result === 'won' ? 'semibold' : player.bot !== null ? 'muted' : undefined}>{nameOf(player)}</span>
              </Fragment>
            ))}
          </Fragment>
        ))}
      </span>
      <span className="replay-length">{replayLength(replay.seconds)}</span>
      <span className="replay-actions">
        <WatchReplay replay={replay} />
        <a className="btn secondary small replay-download" {...downloadLink(Routes.replayFile(replay.matchId), !!nativeShell)}>{t('Replays.Download')}</a>
      </span>
    </div>
  );
}

/**
 * WATCH of a replay that a game server can play, for a player whose engine watches matches: as WATCH of a match, the mod of
 * its game first where this client lacks it, then the engine on its game, then the ticket of the playback.
 */
function WatchReplay({ replay }: { replay: ReplayInfo }) {
  const view = useLobby();
  const game = useEngine();
  const watching = useWatch();
  useMods();
  const [asking, setAsking] = useState(false);
  if (!replay.canWatch || !view.me || !engine.canSpectate || game.state !== 'ready')
    return null;
  const info = gameOf(replay.game);
  // A mod is here once this browser keeps it, or the shell of the native client does.
  const ready = info.status === 'download' && nativeShell ? modStore.state(info.id).status === 'ready' : inBrowser(info);
  const verdict = watchVerdict({ status: info.status, ready, isDefault: info.isDefault }, { native: !!nativeShell, shellGames, folder: modSupport() });
  const why = verdict === 'old-shell' ? f('Games.NativePatchOnly', info.name) : verdict === 'no-mods' ? t('Mods.Unsupported')
    : verdict === 'soon' ? t('Mods.ComingSoon') : '';
  const downloadAndWatch = async () => {
    setAsking(false);
    gameSync.startWatch(replay.matchId, info.id, true);
    // The shell of the native client downloads it as the engine switches to it (games.ts); this browser downloads it now.
    if (!nativeShell && !(await getMod(info)))
      gameSync.cancelWatch();
  };
  return (
    <>
      <span title={why || undefined}>
        <button className="btn secondary small replay-watch" disabled={!!why || !!watching}
          onClick={() => watchClick(verdict, { ask: () => setAsking(true), watch: () => gameSync.startWatch(replay.matchId, info.id, true) })}>
          {t('Games.Watch').toLocaleUpperCase(locale())}
        </button>
      </span>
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
    </>
  );
}
