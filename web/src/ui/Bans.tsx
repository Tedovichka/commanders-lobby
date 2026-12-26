import { useEffect, useRef, useState } from 'react';
import type { BannedPlayer } from '../contracts';
import { lobby } from '../lobby';
import { fingerFirst } from '../screen';
import { t } from '../text';

/**
 * The players whom the player banned, the latest first: a window over the page of the chat with a search and the list
 * under it, which scrolls, each with the button that takes his ban away. Esc closes it, and so does the end of the list.
 */
export function Bans({ bans, onClose }: { bans: BannedPlayer[]; onClose: () => void }) {
  const [search, setSearch] = useState('');
  const field = useRef<HTMLInputElement>(null);
  const wanted = search.trim().toLowerCase();
  const found = wanted ? bans.filter((b) => b.login.toLowerCase().includes(wanted)) : bans;

  useEffect(() => {
    if (!fingerFirst())
      field.current?.focus();
    // The window's own Esc wherever the focus is: the button that had it goes with its player (Shell.tsx leaves the page on Esc).
    const onKey = (event: KeyboardEvent) => {
      if (event.key === 'Escape' && !event.defaultPrevented) {
        event.preventDefault();
        onClose();
      }
    };
    window.addEventListener('keydown', onKey, true);
    return () => window.removeEventListener('keydown', onKey, true);
  }, []);
  useEffect(() => {
    if (bans.length === 0)
      onClose();
  }, [bans.length]);

  return (
    <div className="overlay" onMouseDown={(event) => event.target === event.currentTarget && onClose()}>
      <div className="card ban-dialog" role="dialog" aria-modal="true" aria-label={t('Home.Banned')}>
        <div className="map-head">
          <span className="h3">{t('Home.Banned')} <span className="faint">{bans.length}</span></span>
          <input ref={field} className="input map-search" type="search" value={search} placeholder={t('Hotkeys.Search')}
            aria-label={t('Hotkeys.Search')} onChange={(event) => setSearch(event.target.value)} />
          <button type="button" className="btn secondary map-close" data-pad-back onClick={onClose}>{t('Common.Close')}</button>
        </div>
        <div className="scroll ban-list">
          {found.map((b) => (
            <div key={b.userId} className="ban-row">
              <span>{b.login}</span>
              <button type="button" className="btn secondary small" onClick={() => void lobby.run(() => lobby.unban(b.userId))}>{t('Home.Unban')}</button>
            </div>
          ))}
          {found.length === 0 && <span className="faint">{t('Home.NoBanned')}</span>}
        </div>
      </div>
    </div>
  );
}
