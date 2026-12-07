import { useEffect, useReducer } from 'react';
import { useEngine } from '../hooks';
import { enterFullscreen, fullscreenAtNextTouch, readScreen, wantsFullscreen, wantsLandscape, watchScreen } from '../screen';
import { t } from '../text';

/** The window of the frame of the engine, of the same site, while it shows a page of this site. */
function engineWindow(): Window | null {
  const frame = document.querySelector<HTMLIFrameElement>('iframe.engine');
  try {
    return frame?.contentWindow?.document ? frame.contentWindow : null;
  } catch {
    return null;
  }
}

/**
 * Over the match on a phone or a tablet: the next touch takes the page into the full screen, the button takes it there
 * again once the player left it, and a sign to turn the device covers the match held upright. Nothing on a computer.
 */
export function ScreenOverMatch() {
  const game = useEngine();
  const inMatch = game.state === 'match';
  const [, changed] = useReducer((n: number) => n + 1, 0);
  useEffect(() => watchScreen(changed), []);
  const state = readScreen(inMatch);
  const wanted = wantsFullscreen(state);
  // Once a match starts: its first touch, wherever it lands.
  useEffect(() => (inMatch && wantsFullscreen(readScreen(true)) ? fullscreenAtNextTouch(engineWindow()) : undefined), [inMatch]);
  if (!wanted && !wantsLandscape(state))
    return null;
  return (
    <div className="screen-over-match">
      {wanted && (
        <button type="button" className="fullscreen-button" aria-label={t('Settings.FullScreen')} title={t('Settings.FullScreen')}
          onClick={enterFullscreen}>
          <svg width="22" height="22" viewBox="0 0 22 22" fill="none" stroke="currentColor" strokeWidth="2" aria-hidden="true">
            <path d="M2 8V2h6M14 2h6v6M20 14v6h-6M8 20H2v-6" />
          </svg>
        </button>
      )}
      {wantsLandscape(state) && (
        <div className="turn-device" role="img" aria-label={t('Match.TurnDevice')}>
          <svg width="96" height="96" viewBox="0 0 96 96" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round"
            strokeLinejoin="round" aria-hidden="true">
            <rect x="12" y="20" width="30" height="52" rx="4" stroke="var(--faint)" />
            <rect x="40" y="46" width="50" height="30" rx="4" stroke="var(--accent)" />
            <path d="M50 18a20 20 0 0 1 20 20M70 38l-5-6M70 38l5-6" />
          </svg>
        </div>
      )}
    </div>
  );
}
