import { useCallback, useState } from 'react';
import { engine, engineUrl, nativeShell } from '../engine';
import { useEngine } from '../hooks';

/**
 * The frame of the engine page. It stays in one place of the page for the whole visit, since a frame
 * that moves loads again: only its look changes. Over the whole window in a match (the screen of the
 * start covers it until the match shows), out of sight the rest of the time, so that it keeps its size
 * for WebGL. The folder of the game is picked in the lobby, not in the frame.
 */
export function EngineLayer() {
  return nativeShell ? null : <EngineFrame />;
}

/** The native client draws no frame: its engine is a window of its own. */
function EngineFrame() {
  const game = useEngine();
  const attach = useCallback((frame: HTMLIFrameElement | null) => engine.attach(frame), []);
  // The address the frame starts with. Another renderer loads it again through engine.restart(), not here:
  // a new src of a render would load it without the folder of the game.
  const [src] = useState(engineUrl);
  return (
    <iframe
      ref={attach}
      className={'engine engine-' + (game.state === 'match' ? 'match' : 'parked')}
      src={src}
      title="Commanders Online"
      allow="fullscreen; autoplay; gamepad"
    />
  );
}
