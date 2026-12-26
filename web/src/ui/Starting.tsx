import type { ReactNode } from 'react';
import { Mark } from './Logo';

/** StartingView: the mark, the name and the site in the middle, what goes with it (the bar of a download) under them, and what happens at the bottom. */
export function Starting({ text, children }: { text: string; children?: ReactNode }) {
  return (
    <div className="starting">
      <div className="mark-row">
        <Mark size={121} />
        <div className="stack" style={{ gap: 4 }}>
          <div className="row" style={{ gap: 19 }}>
            <span className="name">COMMANDERS</span>
            <span className="name accent">ONLINE</span>
          </div>
          <span className="site">COMMANDERS-ONLINE.NET</span>
        </div>
      </div>
      <div className="under">
        {children}
        <p className="faint status">{text}</p>
      </div>
    </div>
  );
}
