import { useEffect, useId, useMemo, useRef, useState, type KeyboardEvent } from 'react';
import { fingerFirst } from '../screen';
import { t } from '../text';

/** A game in the picker: its swatch, its name, and what the row says on its right. */
export interface PickerGame {
  id: string;
  name: string;
  swatch: string;
  /** What the search finds it by besides its name: its tag and authors. */
  words: string[];
  /** Its picture, in place of the swatch; null for none. */
  icon?: string | null;
  /** The text on the right of its row, as "3 rooms · 7 playing". */
  note: string;
  /** The note in the accent, as a download. */
  accent?: boolean;
}

/**
 * The choice of a game: a button that shows the choice, and under it a search over the games with a list of them. Arrows
 * move in the list, Enter takes, Esc closes; the focus goes back to the button. Floating over the page under the button,
 * or inline, pushing what follows down, where a box that scrolls holds it (NEW LOBBY).
 */
export function GamePicker({ label, value, games, all, onChange, inline = false, closedNote, labelAbove = false }: {
  label: string;
  value: string;
  games: PickerGame[];
  /** "All games" before the games, with its note, where the choice may be none of them; its id is 'all'. */
  all?: { note: string } | null;
  onChange: (id: string) => void;
  inline?: boolean;
  /** What the closed button says after the choice, as its count of rooms. */
  closedNote?: string;
  /** The page shows the label above the picker, as the settings do theirs: the button names the game alone. */
  labelAbove?: boolean;
}) {
  const [open, setOpen] = useState(false);
  const [query, setQuery] = useState('');
  const [active, setActive] = useState(0);
  const button = useRef<HTMLButtonElement>(null);
  const box = useRef<HTMLDivElement>(null);
  const listId = useId();
  const words = query.trim().toLowerCase();
  const rows = useMemo(() => {
    const found = games.filter((g) => !words || [g.name, ...g.words].some((w) => w.toLowerCase().includes(words)));
    return all && !words ? [{ id: 'all', name: t('Games.AllGames'), swatch: 'var(--text)', words: [], note: all.note } as PickerGame, ...found] : found;
  }, [games, words, all]);
  const chosen = value === 'all' ? null : games.find((g) => g.id === value) ?? null;

  // The row of the choice is the active one when the list opens.
  useEffect(() => {
    if (open) {
      setQuery('');
      setActive(Math.max(0, (all ? [{ id: 'all' }, ...games] : games).findIndex((g) => g.id === value)));
    }
  }, [open]);
  // A click elsewhere closes it.
  useEffect(() => {
    if (!open)
      return;
    const away = (event: MouseEvent) => {
      if (!box.current?.contains(event.target as Node))
        setOpen(false);
    };
    window.addEventListener('mousedown', away);
    return () => window.removeEventListener('mousedown', away);
  }, [open]);

  const close = () => {
    setOpen(false);
    button.current?.focus();
  };
  const take = (id: string) => {
    onChange(id);
    close();
  };
  const onKey = (event: KeyboardEvent) => {
    if (event.key === 'ArrowDown' || event.key === 'ArrowUp') {
      event.preventDefault();
      const step = event.key === 'ArrowDown' ? 1 : -1;
      setActive((index) => (rows.length === 0 ? 0 : (index + step + rows.length) % rows.length));
    } else if (event.key === 'Enter') {
      event.preventDefault();
      if (rows[active])
        take(rows[active].id);
    } else if (event.key === 'Escape') {
      // Esc closes the list and nothing else: not the page under it, as the settings, which Esc leaves.
      event.preventDefault();
      event.stopPropagation();
      close();
    } else if (event.key === 'Tab') {
      setOpen(false);
    }
  };
  useEffect(() => {
    if (active >= rows.length)
      setActive(Math.max(0, rows.length - 1));
  }, [rows.length]);
  useEffect(() => {
    if (open)
      document.getElementById(`${listId}-${active}`)?.scrollIntoView({ block: 'nearest' });
  }, [active, open]);

  return (
    <div className={'game-picker' + (inline ? ' inline' : '')} ref={box}>
      <button ref={button} type="button" className="game-picker-button" aria-haspopup="listbox" aria-expanded={open}
        aria-label={`${label}: ${chosen?.name ?? t('Games.AllGames')}`}
        onClick={() => setOpen(!open)}
        onKeyDown={(event) => {
          if (event.key === 'ArrowDown' && !open) {
            event.preventDefault();
            setOpen(true);
          }
        }}>
        {!labelAbove && <span className="label">{label}</span>}
        {chosen?.icon ? <img className="game-picker-icon" src={chosen.icon} width={20} height={20} alt="" />
          : <span className="game-swatch" style={{ background: chosen?.swatch ?? 'var(--text)' }} />}
        <span className="name">{chosen?.name ?? t('Games.AllGames')}</span>
        {closedNote && <span className="note">{closedNote}</span>}
        <svg width="12" height="8" viewBox="0 0 12 8" aria-hidden="true" style={{ flex: 'none' }}>
          <path d={open ? 'M1 6.5l5-5 5 5' : 'M1 1.5l5 5 5-5'} fill="none" stroke="var(--muted)" strokeWidth="1.4" />
        </svg>
      </button>
      {open && (
        <div className="game-picker-panel">
          <input className="input game-picker-search" type="search" autoFocus={!fingerFirst()} value={query} placeholder={t('Games.SearchGames')}
            aria-label={t('Games.SearchGames')} role="combobox" aria-expanded aria-controls={listId}
            aria-activedescendant={rows[active] ? `${listId}-${active}` : undefined}
            onChange={(event) => { setQuery(event.target.value); setActive(0); }} onKeyDown={onKey} />
          <div className="game-picker-list" role="listbox" id={listId} aria-label={label}>
            {rows.map((row, index) => (
              <button type="button" key={row.id} id={`${listId}-${index}`} role="option" tabIndex={-1} aria-selected={row.id === value}
                className={'game-picker-option' + (index === active ? ' active' : '') + (row.id === value ? ' chosen' : '')}
                onMouseEnter={() => setActive(index)} onClick={() => take(row.id)}>
                {row.icon ? <img className="game-picker-icon" src={row.icon} width={20} height={20} alt="" />
                  : <span className="game-swatch" style={{ background: row.swatch }} />}
                <span className="name" title={row.name}>{row.name}</span>
                <span className={'note' + (row.accent ? ' accent' : '')}>{row.note}</span>
              </button>
            ))}
            {rows.length === 0 && <span className="faint" style={{ padding: '10px 12px' }}>{t('Games.NoGameFound')}</span>}
          </div>
        </div>
      )}
    </div>
  );
}
