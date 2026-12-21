import { useState } from 'react';
import { MatchState, type PlayerStats } from '../contracts';
import { gameOf } from '../games';
import { lobby, type AwaitedResult } from '../lobby';
import { useLobby } from '../hooks';
import { armyName, botName, colorOf, f, number, t } from '../text';
import { GameTag } from './GameTag';

interface Chart { title: string; values: number[]; total: string; minutes: number; color: string }

/**
 * ChartsOf of the desktop client: the charts of a player from the points of his timeline, every given seconds:
 * the money that came in and went out per minute, and the running counts of the score screen.
 */
function chartsOf(timeline: PlayerStats[] | null, seconds: number, color: string): Chart[] {
  if (!timeline || timeline.length < 2)
    return [];
  const minutes = ((timeline.length - 1) * seconds) / 60;
  const window = Math.max(1, Math.floor(60 / Math.max(1, seconds)));
  const perMinute = (of: (p: PlayerStats) => number) => timeline.map((_, i) => {
    const from = Math.max(0, i - window);
    return i === 0 ? 0 : ((of(timeline[i]) - of(timeline[from])) * 60) / ((i - from) * seconds);
  });
  const running = (of: (p: PlayerStats) => number) => timeline.map(of);
  const last = timeline[timeline.length - 1];
  return [
    { title: t('Chart.Income'), values: perMinute((p) => p.moneyEarned), total: money(last.moneyEarned), minutes, color: '#5CC98A' },
    { title: t('Chart.Spending'), values: perMinute((p) => p.moneySpent), total: money(last.moneySpent), minutes, color: '#F0A641' },
    { title: t('Chart.Score'), values: running((p) => p.score), total: number(last.score), minutes, color },
    { title: t('Chart.UnitsBuilt'), values: running((p) => p.unitsBuilt), total: number(last.unitsBuilt), minutes, color: '#7FD3F0' },
    { title: t('Chart.UnitsLost'), values: running((p) => p.unitsLost), total: number(last.unitsLost), minutes, color: '#F08A80' },
    { title: t('Chart.UnitsDestroyed'), values: running((p) => p.unitsDestroyed), total: number(last.unitsDestroyed), minutes, color: '#E9EDF2' },
    { title: t('Chart.BuildingsBuilt'), values: running((p) => p.buildingsBuilt), total: number(last.buildingsBuilt), minutes, color: '#7FD3F0' },
    { title: t('Chart.BuildingsDestroyed'), values: running((p) => p.buildingsDestroyed), total: number(last.buildingsDestroyed), minutes, color: '#E9EDF2' },
  ];
}

/** StatChart: the title and the total above, the line over its filled area, 0 and the minutes under it. */
function StatChart({ chart }: { chart: Chart }) {
  const max = Math.max(1, ...chart.values);
  const points = chart.values.map((v, i) => `${(100 * i) / (chart.values.length - 1)},${100 - (100 * Math.max(0, v)) / max}`);
  return (
    <div className="stat-chart">
      <div className="row" style={{ justifyContent: 'space-between', alignItems: 'baseline' }}>
        <span className="faint" style={{ fontSize: 13 }}>{chart.title}</span>
        <span className="semibold" style={{ fontSize: 18 }}>{chart.total}</span>
      </div>
      <svg className="stat-plot" viewBox="0 0 100 100" preserveAspectRatio="none" aria-hidden="true">
        <polygon points={`0,100 ${points.join(' ')} 100,100`} fill={chart.color} fillOpacity={0.15} />
        <polyline points={points.join(' ')} fill="none" stroke={chart.color} strokeWidth={2} strokeLinejoin="round" vectorEffect="non-scaling-stroke" />
      </svg>
      <div className="row faint" style={{ justifyContent: 'space-between', fontSize: 11 }}>
        <span>0</span>
        <span>{f('Chart.Minutes', Math.round(chart.minutes))}</span>
      </div>
    </div>
  );
}

const money = (value: number) => '$' + number(value);

/** ResultsView: the title and the change of the rating, the numbers of every player and bot, the way back. */
export function Results() {
  const view = useLobby();
  // A click on the row of a player shows his numbers through the match, as on the desktop.
  const [expanded, setExpanded] = useState<number | null>(null);
  const result = view.result!;
  const me = view.me?.login;
  // The end of a match he watched is no result of his, though he may have played in it before he went out.
  const mine = result.watched ? undefined : result.players.find((p) => p.login === me && p.bot === null);
  // The player's own ending in a match that goes on for the others: his numbers now, the whole result later.
  const out = result.state === MatchState.Running;
  // Every player agreed to save and exit: nobody won or lost.
  const saved = result.state === MatchState.Saved;
  const decided = !saved && !result.serverFailed && result.state !== MatchState.Abandoned && result.players.some((p) => p.won);
  const withBots = result.players.some((p) => p.bot !== null);
  const title = out ? t('Results.Defeat') : saved ? t('Results.Saved') : !decided ? t('Results.NoResult') : mine ? (mine.won ? t('Results.Victory') : t('Results.Defeat')) : t('Results.Over');
  const subtitle = out ? t('Results.GoesOn') : saved ? '' : result.serverFailed ? t('Results.ServerFailed')
    : !decided ? t('Results.NoWinner')
      : withBots ? t('Results.WithBots')
        : result.rated ? t('Results.Rated') : '';
  const change = mine ? mine.ratingAfter - mine.ratingBefore : 0;
  const showRating = !!mine && decided && result.rated && !withBots;

  return (
    <div className="results">
      <div className="row" style={{ alignItems: 'flex-end', gap: 24 }}>
        <div className="grow stack" style={{ gap: 6 }}>
          <span className="h1" style={{ fontSize: 104, color: mine?.won && decided ? 'var(--accent)' : undefined }}>{title}</span>
          <div className="row" style={{ gap: 12, minWidth: 0 }}>
            <GameTag game={result.game} style={{ flex: 'none' }} />
            <span className="muted ellipsis" style={{ fontSize: 19 }}>{subtitle}</span>
          </div>
        </div>
        {showRating && (
          <div className="stack" style={{ gap: 4, alignItems: 'flex-end' }}>
            <span className="label" style={{ fontSize: 15 }}>{t('Col.Rating')}</span>
            <span className={'display ' + (change >= 0 ? 'good' : 'bad')} style={{ fontSize: 44 }}>
              {(change > 0 ? '+' : change < 0 ? '−' : '') + Math.abs(change)} · {mine!.ratingAfter}
            </span>
          </div>
        )}
      </div>
      <section className="card scroll" style={{ padding: 0, alignSelf: 'start', maxHeight: '100%' }}>
        <div className="cols-results faint" style={{ padding: '14px 24px 14px 0', borderBottom: '1px solid var(--line)', alignItems: 'end' }}>
          <span />
          <span>{t('Col.Player')}</span>
          <span>{t('Col.Result')}</span>
          <span className="num">{t('Col.Score')}</span>
          <span className="num">{t('Col.Earned')}</span>
          <span className="num">{t('Col.Spent')}</span>
          <span className="num stack"><span>{t('Col.Units')}</span><span style={{ fontSize: 12 }}>{t('Col.UnitsDetail')}</span></span>
          <span className="num stack"><span>{t('Col.Buildings')}</span><span style={{ fontSize: 12 }}>{t('Col.BuildingsDetail')}</span></span>
          <span className="num">{t('Col.Rating')}</span>
        </div>
        {result.players.map((p, i) => {
          const s = p.stats;
          const charts = chartsOf(p.timeline, result.timelineSeconds, colorOf(p.color, gameOf(result.game)));
          const open = expanded === i;
          const delta = p.ratingAfter - p.ratingBefore;
          const isMe = p.bot === null && p.login === me;
          return (
            <div key={i} className={'result-row' + (isMe ? ' mine' : '')}>
            <div className={'cols-results' + (charts.length > 0 ? ' clickable' : '')} style={{ alignItems: 'center', fontSize: 17, minHeight: 64 }}
              onClick={() => charts.length > 0 && setExpanded(open ? null : i)}>
              <span style={{ alignSelf: 'stretch', background: colorOf(p.color, gameOf(result.game)) }} />
              <span className="stack" style={{ gap: 2, marginInlineStart: 10, minWidth: 0 }}>
                <span className="semibold ellipsis" style={{ fontSize: 18 }}>{p.bot !== null ? botName(p.bot) : p.login}</span>
                <span className="muted" style={{ fontSize: 14 }}>{armyName(p.army, gameOf(result.game))}</span>
              </span>
              <span className={p.won ? 'good' : ''}>{saved ? '—' : p.won ? t('Results.Win') : t('Results.Loss')}</span>
              <span className="num semibold" data-label={t('Col.Score')}>{s ? number(s.score) : '—'}</span>
              <span className="num" data-label={t('Col.Earned')}>{s ? money(s.moneyEarned) : '—'}</span>
              <span className="num muted" data-label={t('Col.Spent')}>{s ? money(s.moneySpent) : '—'}</span>
              <span className="num" data-label={`${t('Col.Units')} · ${t('Col.UnitsDetail')}`}>{s ? `${s.unitsBuilt} / ${s.unitsLost} / ${s.unitsDestroyed}` : '—'}</span>
              <span className="num" data-label={`${t('Col.Buildings')} · ${t('Col.BuildingsDetail')}`}>
                {s ? `${s.buildingsBuilt} / ${s.buildingsLost} / ${s.buildingsDestroyed}` : '—'}
              </span>
              <span className="num stack" style={{ gap: 2 }} data-label={t('Col.Rating')}>
                {p.bot !== null ? <span className="muted">—</span> : (
                  <>
                    <span className="muted" style={{ fontSize: 16 }}>{p.ratingBefore} → {p.ratingAfter}</span>
                    {delta !== 0 && <span style={{ fontSize: 14 }}>{delta > 0 ? '+' + delta : '−' + -delta}</span>}
                  </>
                )}
              </span>
            </div>
            {open && (
              <div className="stat-charts">
                {charts.map((chart) => <StatChart key={chart.title} chart={chart} />)}
              </div>
            )}
            </div>
          );
        })}
      </section>
      <div className="row">
        <button className="btn primary" data-pad-back onClick={lobby.closeResult}>{t('Common.ToLobby')}</button>
      </div>
    </div>
  );
}

/**
 * The results page before the ending of the match comes from the server: the engine has left the match, and the player
 * sees its end here, as the results will show it, rather than the lobby for the seconds until the numbers come.
 */
export function ResultsWait({ awaited }: { awaited: AwaitedResult }) {
  const mapName = lobby.findMap(awaited.ticket.mapId)?.name ?? '';
  return (
    <div className="results-wait">
      <div className="stack" style={{ gap: 6 }}>
        <span className="h1" style={{ fontSize: 104 }}>{awaited.surrendered ? t('Results.Defeat') : t('Results.Over')}</span>
        <div className="row" style={{ gap: 12, minWidth: 0 }}>
          <GameTag game={awaited.ticket.game} style={{ flex: 'none' }} />
          <span className="muted ellipsis" style={{ fontSize: 19 }}>{mapName}</span>
        </div>
      </div>
      <div className="progress unknown" role="progressbar" aria-label={t('Results.Over')}><div /></div>
      <div className="row">
        <button className="btn primary" data-pad-back onClick={lobby.stopAwaitingResult}>{t('Common.ToLobby')}</button>
      </div>
    </div>
  );
}
