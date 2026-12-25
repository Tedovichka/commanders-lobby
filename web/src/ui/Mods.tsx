import { useEffect, useMemo, useState } from 'react';
import type { GameInfo } from '../contracts';
import { engine, nativeShell, shellGames, type EngineView } from '../engine';
import { gameIcon, inBrowser, liveCounts, runsHere, sizeText } from '../games';
import { lobby } from '../lobby';
import { useEngine, useLobby } from '../hooks';
import { modStore, modSupport, type ModState } from '../modStore';
import { f, t } from '../text';
import { SheetBack } from './SheetBack';
import { GameIcon } from './GameTag';
import { allowFolder, getMod, ModProgress, ModUnavailable, NativeModProgress, placeText, removeMod, useMods } from './ModGet';

type Sort = 'now' | 'week' | 'newest' | 'az';

const SORTS: [Sort, string][] = [['now', 'Mods.SortNow'], ['week', 'Mods.SortWeek'], ['newest', 'Mods.SortNewest'], ['az', 'Mods.SortAz']];

/** The chip of how a game gets into the browser, in the colors of its state. */
function stateChip(game: GameInfo, mod: ModState, engineView: EngineView): { text: string; border: string; color: string } {
  if (game.status === 'download' && mod.status === 'ready')
    return { text: mod.place === 'native' ? t('Mods.ChipKept') : t('Mods.ChipFolder'), border: '#2E6B4A', color: 'var(--good)' };
  if (game.status === 'download' && mod.status === 'downloading') {
    // The shell of the native client reports its download through the engine.
    const shell = mod.place === 'native' ? engineView.download : null;
    const percent = shell ? (100 * shell.bytes) / Math.max(1, shell.totalBytes) : (100 * mod.done) / Math.max(1, mod.total);
    return { text: `${Math.floor(Math.min(100, percent))}%`, border: 'var(--accent)', color: 'var(--accent)' };
  }
  switch (game.status) {
    case 'builtin':
      return { text: t('Mods.BuiltIn'), border: '#2F4A6B', color: '#B9CDE6' };
    case 'folder':
      return { text: t('Mods.YourFolder'), border: '#3A4452', color: '#C4CCD6' };
    case 'download':
      return { text: f('Mods.Download', sizeText(game.size)), border: 'var(--accent)', color: 'var(--accent)' };
    default:
      return { text: t('Mods.Soon'), border: 'var(--line)', color: 'var(--faint)' };
  }
}

/**
 * The games of the lobby, the most played first: the Community Patch, Zero Hour 1.04 and the mods, with the one chosen
 * beside them, its authors and how to play it.
 */
export function Mods({ picked, onPlay }: { picked: string | null; onPlay: (game: string, create: boolean) => void }) {
  const view = useLobby();
  const mods = useMods();
  const engineView = useEngine();
  const [search, setSearch] = useState('');
  const [sort, setSort] = useState<Sort>('now');
  const [chosen, setChosen] = useState<string | null>(picked);
  // On a phone the card of the game chosen covers the list as a page of its own, until its way back (styles.css
  // .sheet-open), as when PLAY sent the player to it; elsewhere it is beside the list.
  const [sheet, setSheet] = useState(!!picked);
  useEffect(() => {
    setChosen(picked);
    if (picked)
      setSheet(true);
  }, [picked]);
  const choose = (id: string) => {
    setChosen(id);
    setSheet(true);
  };
  // The players of this week come with the list of the lobby: asked again when the page shows.
  useEffect(() => {
    void lobby.refreshGames().catch(() => {});
  }, []);

  const counts = liveCounts(view);
  const now = (game: GameInfo) => counts.get(game.id)?.playing ?? 0;
  const words = search.trim().toLowerCase();
  const games = useMemo(() => view.games
    .filter((g) => !words || [g.name, g.tag, g.tagline, ...g.authors.map((a) => a.name)].some((s) => s.toLowerCase().includes(words)))
    .sort((a, b) => {
      // What is coming stays last, whatever the order.
      if ((a.status === 'soon') !== (b.status === 'soon'))
        return a.status === 'soon' ? 1 : -1;
      const byName = a.name.localeCompare(b.name);
      if (sort === 'week')
        return b.thisWeek - a.thisWeek || byName;
      if (sort === 'newest')
        return b.year - a.year || byName;
      if (sort === 'az')
        return byName;
      return now(b) - now(a) || b.thisWeek - a.thisWeek || byName;
    }), [view.games, view.rooms, view.matches, words, sort]);
  const selected = view.games.find((g) => g.id === chosen) ?? games[0] ?? null;
  const playing = [...counts.values()].reduce((sum, c) => sum + c.playing, 0);
  const places = [...counts.values()].reduce((sum, c) => sum + c.rooms, 0);

  return (
    <div className={'mods' + (sheet ? ' sheet-open' : '')}>
      <div className="stack" style={{ gap: 16, minHeight: 0, minWidth: 0 }}>
        <div className="toolbar" style={{ flexWrap: 'wrap', rowGap: 10 }}>
          <input className="input search" value={search} onChange={(e) => setSearch(e.target.value)} placeholder={t('Mods.Search')} aria-label={t('Mods.Search')} />
          <div className="chips" role="group" aria-label={t('Mods.Sort')}>
            <span className="label" style={{ marginInlineEnd: 4 }}>{t('Mods.Sort')}</span>
            {SORTS.map(([id, key]) => (
              <button key={id} className={'btn pill chip' + (sort === id ? ' on' : '')} aria-pressed={sort === id} onClick={() => setSort(id)}>{t(key)}</button>
            ))}
          </div>
          <span className="grow" />
          <span className="faint ellipsis" style={{ minWidth: 0 }}>{f('Mods.Summary', playing, places)}</span>
        </div>
        <section className="card grow stack list-box" style={{ padding: 0, position: 'relative' }}>
          <div className="list-wide mods-wide">
            <div className="cols-mods list-head faint">
              <span />
              <span>{t('Col.Name')}</span>
              <span>{t('Col.Authors')}</span>
              <span>{t('Col.Version')}</span>
              <span>{t('Col.PlayingNow')}</span>
              <span>{t('Col.Rooms')}</span>
              <span />
            </div>
            <div className="grow scroll" style={{ overflowX: 'hidden' }}>
              {games.map((game) => {
                const soon = game.status === 'soon';
                const chip = stateChip(game, mods[game.id] ?? modStore.state(game.id), engineView);
                return (
                  <div key={game.id} className={'cols-mods list-row' + (game.id === selected?.id ? ' selected' : '')} role="button" tabIndex={0}
                    aria-pressed={game.id === selected?.id} onClick={() => choose(game.id)} onKeyDown={(e) => e.key === 'Enter' && choose(game.id)}
                    style={{ padding: '14px 20px' }}>
                    <GameIcon game={game} size={44} className="mod-tile">
                      <span className="mod-tile" style={{ background: game.colors.tile, color: game.colors.tileText }}>{game.short}</span>
                    </GameIcon>
                    <span className="stack" style={{ minWidth: 0 }}>
                      <span className="semibold ellipsis">{game.name}</span>
                      <span className="faint ellipsis">{game.tagline}</span>
                    </span>
                    <span className="muted ellipsis">{game.authors.map((a) => a.name).join(', ')}</span>
                    <span className="muted ellipsis">{game.version || '—'}</span>
                    <span className="row" style={{ gap: 8 }}>
                      <span className="dot" style={{ background: now(game) > 0 ? 'var(--good)' : '#3A4452' }} />
                      <span className="semibold" style={{ fontVariantNumeric: 'tabular-nums' }}>{soon ? '—' : now(game)}</span>
                    </span>
                    <span className="muted" style={{ fontVariantNumeric: 'tabular-nums' }}>{soon ? '—' : counts.get(game.id)?.rooms ?? 0}</span>
                    <span className="state-chip" style={{ borderColor: chip.border, color: chip.color }}>{chip.text}</span>
                  </div>
                );
              })}
            </div>
          </div>
          {games.length === 0 && <div className="empty-note">{t('Mods.NoMatch')}</div>}
        </section>
      </div>
      {selected ? <ModCard game={selected} playing={now(selected)} rooms={counts.get(selected.id)?.rooms ?? 0} onPlay={onPlay} onClose={() => setSheet(false)} />
        : <section className="card side-card"><div className="row sheet-head"><SheetBack onClose={() => setSheet(false)} /></div></section>}
    </div>
  );
}

function ExternalIcon() {
  return (
    <svg width="12" height="12" viewBox="0 0 12 12" aria-hidden="true" style={{ flex: 'none' }}>
      <path d="M4 2 H10 V8 M10 2 L3 9" fill="none" stroke="var(--muted)" strokeWidth="1.4" />
    </svg>
  );
}

/** The chosen game: its cover, who made it, how many play it, and the way to play it as its state allows. */
function ModCard({ game, playing, rooms, onPlay, onClose }: {
  game: GameInfo;
  playing: number;
  rooms: number;
  onPlay: (game: string, create: boolean) => void;
  onClose: () => void;
}) {
  const view = useLobby();
  const soon = game.status === 'soon';
  // A mod in the native client is ready once its shell keeps it; elsewhere once this browser can play it.
  const ready = game.status === 'download' && nativeShell ? modStore.state(game.id).status === 'ready' : inBrowser(game);
  const running = engine.game.id === game.id;
  const primary = soon ? t('Mods.ComingSoon') : ready ? t('Mods.Play') : f('Mods.DownloadAndPlay', sizeText(game.size));
  useMods();
  const mod = modStore.state(game.id);
  const download = game.status === 'download';
  // What a mod needs, and where it goes: the game folder where this browser may write it, else this browser.
  const needs = !download ? game.needs : shellGames ? f('Mods.NeedsNative', sizeText(game.size)) : f('Mods.NeedsFolder', sizeText(game.size));
  // A native client of an older shell plays the Community Patch alone; a browser without File System Access, and no Brave
  // whose setting would give it, gets no mods.
  const elsewhere = !runsHere(game);
  const unsupported = elsewhere || (download && modSupport() === 'no');
  // A mod that the room of the player plays, or the engine runs in a match, stays.
  const busy = running && (!!view.myRoom || engine.get().state === 'match');
  const remove = () => removeMod(game);
  return (
    <section className="card side-card" aria-label={game.name}>
      {gameIcon(game)
        ? <div className="mod-cover with-icon" style={{ background: game.colors.tile }}><GameIcon game={game} size={128} /></div>
        : <div className="mod-cover initials" style={{ background: game.colors.tile, color: game.colors.tileText }}>{game.short}</div>}
      <div className="row sheet-head" style={{ gap: 10, minWidth: 0 }}>
        <SheetBack onClose={onClose} />
        <div className="stack" style={{ gap: 4, minWidth: 0, flex: 1 }}>
          <span className="h2 ellipsis" title={game.name}>{game.name}</span>
          <span className="muted ellipsis" title={game.byline}>{game.byline}</span>
        </div>
      </div>
      <div className="grow scroll stack" style={{ gap: 18, overflowX: 'hidden' }}>
        <div className="mod-stats">
          <div className="mod-stat">
            <span className="label">{t('Col.PlayingNow')}</span>
            <span className="value"><span className="dot" style={{ background: playing > 0 ? 'var(--good)' : '#3A4452' }} />{soon ? '—' : playing}</span>
          </div>
          <div className="mod-stat">
            <span className="label">{t('Col.Rooms')}</span>
            <span className="value">{soon ? '—' : rooms}</span>
          </div>
          <div className="mod-stat">
            <span className="label">{t('Mods.ThisWeek')}</span>
            <span className="value">{soon ? '—' : game.thisWeek}</span>
          </div>
        </div>
        <div className="stack" style={{ gap: 6 }}>
          <p style={{ color: 'var(--chat-text)', overflowWrap: 'anywhere' }}>{game.description}</p>
          {game.source && <a href={game.source.url} target="_blank" rel="noreferrer" style={{ fontSize: 14, alignSelf: 'flex-start' }}>{game.source.label}</a>}
        </div>
        {game.authors.length > 0 && (
          <div className="stack" style={{ gap: 8 }}>
            <span className="label">{t('Col.Authors')}</span>
            {game.authors.map((author) => (
              <div key={author.name} className="row" style={{ flexWrap: 'wrap', alignItems: 'baseline', columnGap: 10, minWidth: 0 }}>
                <a href={author.url} target="_blank" rel="noreferrer" className="semibold" style={{ overflowWrap: 'anywhere' }}>{author.name}</a>
                <span className="faint">{author.role}</span>
              </div>
            ))}
            {game.creditsNote && <span className="faint">{game.creditsNote}</span>}
          </div>
        )}
        {game.links.length > 0 && (
          <div className="row" style={{ flexWrap: 'wrap', gap: 8 }}>
            {game.links.map((link) => (
              <a key={link.url + link.label} className="link-chip" href={link.url} target="_blank" rel="noreferrer"><span>{link.label}</span><ExternalIcon /></a>
            ))}
          </div>
        )}
      </div>
      <div className="stack" style={{ gap: 10 }}>
        {download && mod.status === 'downloading' ? (nativeShell ? <NativeModProgress game={game} /> : <ModProgress game={game} state={mod} />) : download && mod.status === 'ready' ? (
          <>
            <span className="row good" style={{ gap: 8, fontSize: 14 }}>
              <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true" style={{ flex: 'none' }}><path d="M3 8.5 L6.5 12 L13 4.5" fill="none" stroke="var(--good)" strokeWidth="2" /></svg>
              <span className="ellipsis">{`${placeText(mod)} · ${sizeText(mod.keptBytes)}`}</span>
            </span>
            <button className="btn primary" style={{ width: '100%', overflow: 'hidden' }} onClick={() => onPlay(game.id, true)}>
              <span className="ellipsis">{f('Mods.PlayThis', game.tag.toUpperCase())}</span>
            </button>
            <button className="btn link" style={{ minHeight: 32, fontSize: 14 }} disabled={busy} onClick={() => void remove()}>
              {mod.place === 'native' ? t('Mods.RemoveNative') : t('Mods.RemoveFolder')}
            </button>
          </>
        ) : download && mod.status === 'permission' ? (
          <>
            <span className="faint">{t('Mods.PermissionNote')}</span>
            <button className="btn primary" style={{ width: '100%' }} onClick={() => void allowFolder(game)}>{t('Mods.AllowFolder')}</button>
          </>
        ) : download && mod.status === 'checking' ? (
          <>
            <span className="faint">{f('Mods.Checking', game.name)}</span>
            <button className="btn primary" style={{ width: '100%' }} disabled>{primary}</button>
          </>
        ) : download && mod.status === 'old' ? (
          <>
            <span className="faint">{f('Mods.UpdateNote', game.name)}</span>
            <button className="btn primary" style={{ width: '100%', overflow: 'hidden' }} onClick={() => void getMod(game)}>{f('Mods.Update', sizeText(game.size))}</button>
          </>
        ) : (
          <>
            {mod.status === 'error' && mod.error && <span className="settings-note" style={{ color: 'var(--bad)' }}>{mod.error}</span>}
            {(download || elsewhere) && <ModUnavailable game={game} />}
            {!unsupported && <span className="faint">{running && !soon ? t('Mods.PlayingThis') + ' · ' + needs : needs}</span>}
            <button className="btn primary" style={{ width: '100%', overflow: 'hidden' }} disabled={soon || unsupported}
              onClick={() => (download && !ready ? void getMod(game) : onPlay(game.id, true))}>
              <span className="ellipsis">{primary}</span>
            </button>
          </>
        )}
        <button className="btn secondary" style={{ width: '100%', overflow: 'hidden' }} disabled={soon || rooms === 0} onClick={() => onPlay(game.id, false)}>
          <span className="ellipsis">{rooms > 0 ? f('Mods.RoomsOf', game.tag.toUpperCase(), rooms) : t('Mods.NoRooms')}</span>
        </button>
      </div>
    </section>
  );
}
