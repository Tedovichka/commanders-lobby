import { useEffect, useLayoutEffect, useRef, useState, type CSSProperties, type KeyboardEvent, type ReactNode, type RefObject } from 'react';
import { createPortal } from 'react-dom';
import { Army, type GameInfo } from '../contracts';
import { armySides } from '../armySides';
import { armyName, colorName, colorOf, f, paletteOf, t } from '../text';

interface Popover {
  open: boolean;
  setOpen: (open: boolean) => void;
  box: RefObject<HTMLDivElement | null>;
  button: RefObject<HTMLButtonElement | null>;
  panel: RefObject<HTMLDivElement | null>;
  close: () => void;
}

/** A panel over the page under its button: a click beside both or Esc closes it, and the focus goes back to the button. */
function usePopover(): Popover {
  const [open, setOpen] = useState(false);
  const box = useRef<HTMLDivElement>(null);
  const button = useRef<HTMLButtonElement>(null);
  const panel = useRef<HTMLDivElement>(null);
  useEffect(() => {
    if (!open)
      return;
    const away = (event: MouseEvent) => {
      const target = event.target as Node;
      if (!box.current?.contains(target) && !panel.current?.contains(target))
        setOpen(false);
    };
    window.addEventListener('mousedown', away);
    return () => window.removeEventListener('mousedown', away);
  }, [open]);
  const close = () => {
    setOpen(false);
    button.current?.focus();
  };
  return { open, setOpen, box, button, panel, close };
}

/**
 * A panel under its button that no box around them cuts, as the list of the slots, which scrolls: it is put over the
 * page (a portal into the page, which the scale of the pages zooms) and placed by the button, again as the page
 * scrolls or changes size. Under the button, at its start or its end; above it where the window has no room below.
 */
function Floating({ anchor, panel, align, className, children, onKeyDown, label }: {
  anchor: RefObject<HTMLElement | null>;
  panel: RefObject<HTMLDivElement | null>;
  align: 'start' | 'end';
  className: string;
  children: ReactNode;
  onKeyDown: (event: KeyboardEvent<HTMLDivElement>) => void;
  label: string;
}) {
  // Unseen until placed, yet able to take the focus, which a hidden one is not.
  const [place, setPlace] = useState<CSSProperties>({ opacity: 0, pointerEvents: 'none' });
  useLayoutEffect(() => {
    const put = () => {
      const button = anchor.current?.getBoundingClientRect();
      const own = panel.current?.getBoundingClientRect();
      if (!button || !own)
        return;
      // The pages are zoomed by --ui-scale (main.tsx): what the window measures, the panel's lengths are times it.
      const scale = parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--ui-scale')) || 1;
      const rtl = document.documentElement.dir === 'rtl';
      const atEnd = (align === 'end') !== rtl;
      const below = button.bottom + 6 + own.height <= window.innerHeight || button.top - 6 - own.height < 0;
      // A screen too low for it either way, as a phone's held sideways: over the button, wholly in the window.
      const top = Math.max(8, Math.min(window.innerHeight - own.height - 8, below ? button.bottom + 6 : button.top - 6 - own.height));
      const left = Math.max(8, Math.min(window.innerWidth - own.width - 8, atEnd ? button.right - own.width : button.left));
      setPlace({ position: 'fixed', top: top / scale, left: left / scale, margin: 0 });
    };
    put();
    // The choice, or the first option, takes the focus once, as the panel opens.
    panel.current?.querySelector<HTMLButtonElement>('[aria-selected="true"]:not(:disabled), [role="option"]:not(:disabled)')?.focus({ preventScroll: true });
    window.addEventListener('resize', put);
    window.addEventListener('scroll', put, true);
    return () => {
      window.removeEventListener('resize', put);
      window.removeEventListener('scroll', put, true);
    };
  }, []);
  // Into the page's own box, which the scale zooms like the button, not beside it.
  const host = document.querySelector('#root > :not(.engine)') ?? document.body;
  return createPortal(
    <div ref={panel} className={'picker-panel ' + className} style={place} role="listbox" aria-label={label} onKeyDown={onKeyDown}>
      {children}
    </div>,
    host,
  );
}

/** The arrows over the options of a panel in a grid of so many columns: sideways by one, up and down by a row. */
function gridKeys(event: KeyboardEvent<HTMLElement>, columns: number, close: () => void) {
  if (event.key === 'Escape') {
    event.preventDefault();
    event.stopPropagation();
    close();
    return;
  }
  const options = [...event.currentTarget.querySelectorAll<HTMLButtonElement>('[role="option"]:not(:disabled)')];
  const at = options.indexOf(document.activeElement as HTMLButtonElement);
  const rtl = document.documentElement.dir === 'rtl';
  const moves: Record<string, number> = { ArrowRight: rtl ? -1 : 1, ArrowLeft: rtl ? 1 : -1, ArrowDown: columns, ArrowUp: -columns };
  if (!(event.key in moves))
    return;
  event.preventDefault();
  options[Math.max(0, Math.min(options.length - 1, (at < 0 ? 0 : at) + moves[event.key]))]?.focus();
}

function Caret({ open }: { open: boolean }) {
  return (
    <svg width="10" height="7" viewBox="0 0 12 8" aria-hidden="true" style={{ flex: 'none' }}>
      <path d={open ? 'M1 6.5l5-5 5 5' : 'M1 1.5l5 5 5-5'} fill="none" stroke="var(--muted)" strokeWidth="1.5" />
    </svg>
  );
}

/** The swatch of a color of a game (Zero Hour's without one); Random is the colors of the game in a circle. */
export function ColorSwatch({ color, size = 20, game }: { color: number; size?: number; game?: GameInfo | null }) {
  const own = game?.playerColors?.length ? paletteOf(game).slice(0, 8) : null;
  const random = own ? `conic-gradient(${[...own, own[0]].join(', ')})` : 'conic-gradient(#FF0000, #FFA019, #DDE20D, #3ED12E, #32D7E6, #4368FE, #9600C8, #FF96FF, #FF0000)';
  return <span className="swatch" style={{ width: size, height: size, background: color < 0 ? random : colorOf(color, game) }} />;
}

/**
 * The choice of a color, in place of a select of 33: its swatch, and over the page a grid of the
 * colors of the game with Random first; a color that another player has cannot be taken. A mod's
 * room has the mod's colors, in the game's order.
 */
export function ColorPicker({ value, taken, onChange, game }: { value: number; taken: Set<number>; onChange: (color: number) => void; game?: GameInfo | null }) {
  const { open, setOpen, box, button, panel, close } = usePopover();
  const take = (color: number) => {
    close();
    if (color !== value)
      onChange(color);
  };
  return (
    <div className="picker" ref={box}>
      <button ref={button} type="button" className="picker-button" aria-haspopup="listbox" aria-expanded={open}
        title={colorName(value, game)} aria-label={`${t('Col.Color')}: ${colorName(value, game)}`} onClick={() => setOpen(!open)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}>
        <ColorSwatch color={value} game={game} />
        <Caret open={open} />
      </button>
      {open && (
        <Floating anchor={button} panel={panel} align="end" className="color-panel" label={t('Col.Color')} onKeyDown={(event) => gridKeys(event, 8, close)}>
          <button type="button" role="option" aria-selected={value < 0} className={'color-random' + (value < 0 ? ' chosen' : '')} onClick={() => take(-1)}>
            <ColorSwatch color={-1} size={18} game={game} />{t('Common.Random')}
          </button>
          <div className="color-grid">
            {paletteOf(game).map((_, color) => (
              <button type="button" key={color} role="option" aria-selected={color === value} className={'color-cell' + (color === value ? ' chosen' : '')}
                disabled={taken.has(color)} title={colorName(color, game)} aria-label={colorName(color, game)} onClick={() => take(color)}>
                <ColorSwatch color={color} size={22} game={game} />
              </button>
            ))}
          </div>
        </Floating>
      )}
    </div>
  );
}

/**
 * The choice of a team on a phone, where the row of five of a computer is too narrow for a finger: the
 * team on its button, and over the page none and the four teams, each a key as large as a finger.
 */
export function TeamPicker({ value, onChange }: { value: number; onChange: (team: number) => void }) {
  const { open, setOpen, box, button, panel, close } = usePopover();
  const name = (team: number) => (team < 0 ? t('Room.NoTeam') : f('Room.Team', team + 1));
  const take = (team: number) => {
    close();
    if (team !== value)
      onChange(team);
  };
  return (
    <div className="picker" ref={box}>
      <button ref={button} type="button" className="picker-button team-button" aria-haspopup="listbox" aria-expanded={open}
        title={name(value)} aria-label={`${t('Col.Team')}: ${name(value)}`} onClick={() => setOpen(!open)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}>
        <span className="ellipsis grow">{value < 0 ? '—' : f('Room.Team', value + 1)}</span>
        <Caret open={open} />
      </button>
      {open && (
        <Floating anchor={button} panel={panel} align="end" className="team-panel" label={t('Col.Team')} onKeyDown={(event) => gridKeys(event, 5, close)}>
          {[-1, 0, 1, 2, 3].map((team) => (
            <button type="button" key={team} role="option" aria-selected={team === value} className={'team-option' + (team === value ? ' chosen' : '')}
              title={name(team)} aria-label={name(team)} onClick={() => take(team)}>
              {team < 0 ? '—' : team + 1}
            </button>
          ))}
        </Floating>
      )}
    </div>
  );
}

/**
 * The choice of an army, in place of a select of thirteen: its name, and over the page the armies in
 * a column for each side, USA, China and GLA, each with its generals, Random above them. A mod's armies are in the
 * sides that their names begin with (armySides), Russia or America as well; those of no side in a list under them.
 */
export function ArmyPicker({ value, game, onChange }: { value: Army; game: GameInfo | null; onChange: (army: Army) => void }) {
  const { open, setOpen, box, button, panel, close } = usePopover();
  const { columns, rest } = armySides(game);
  const take = (army: Army) => {
    close();
    if (army !== value)
      onChange(army);
  };
  const option = (army: Army, children?: ReactNode) => (
    <button type="button" key={army} role="option" aria-selected={army === value} className={'army-option' + (army === value ? ' chosen' : '')}
      onClick={() => take(army)}>
      {children ?? armyName(army, game)}
    </button>
  );
  const side = columns.find((column) => column.armies.some((a) => a.army === value));
  return (
    <div className="picker" ref={box}>
      <button ref={button} type="button" className="picker-button army-button" aria-haspopup="listbox" aria-expanded={open}
        aria-label={`${t('Col.Army')}: ${armyName(value, game)}`} onClick={() => setOpen(!open)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}>
        <span className={'side-dot' + (value === Army.Random ? ' random' : '')} style={value === Army.Random ? undefined : { background: side?.color ?? 'var(--muted)' }} />
        <span className="ellipsis grow">{armyName(value, game)}</span>
        <Caret open={open} />
      </button>
      {open && (
        <Floating anchor={button} panel={panel} align="start" className="army-panel" label={t('Col.Army')} onKeyDown={(event) => gridKeys(event, 1, close)}>
          {option(Army.Random, <><span className="side-dot random" />{t('Common.Random')}</>)}
          {columns.length > 0 && (
            <div className="army-sides" style={{ gridTemplateColumns: `repeat(${columns.length}, minmax(0, 1fr))` }}>
              {columns.map((column) => (
                <div key={column.key} className="army-side">
                  <span className="label" style={{ color: column.color }}>{column.label}</span>
                  {column.armies.map(({ army, name }) => option(army, name))}
                </div>
              ))}
            </div>
          )}
          {rest.length > 0 && <div className="army-list">{rest.map((army) => option(army))}</div>}
        </Floating>
      )}
    </div>
  );
}
