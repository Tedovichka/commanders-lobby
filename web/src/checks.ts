// Whether this browser can play a match, looked at while its player is in a room: the connection of the game
// gets through to the lobby, the same way as the tunnel of a match, and the engine is up with the data of the
// servers and draws. The room shows the others what the page found, and a match does not start with a player
// who cannot play: he would hold it up at its start.
import { Routes } from './contracts';
import { engine } from './engine';
import { english } from './text';

export interface CheckResult {
  /** What stops this browser from playing, in English words for the other players too (problemText shows them); null when nothing does. */
  problem: string | null;
  /** The middle round trip to the lobby through the way of the game, in milliseconds; -1 when it did not get through. */
  roundTripMs: number;
}

/** The round trips of a few small messages through the WebSocket of the probe; null when it does not get through. */
async function probe(): Promise<number | null> {
  const url = `${location.protocol === 'https:' ? 'wss' : 'ws'}://${location.host}${Routes.connectionProbe}`;
  return new Promise((resolve) => {
    let socket: WebSocket;
    try {
      socket = new WebSocket(url);
    } catch {
      resolve(null);
      return;
    }
    const trips: number[] = [];
    let sentAt = 0;
    const done = (value: number | null) => {
      window.clearTimeout(timer);
      socket.onclose = socket.onerror = socket.onmessage = null;
      try {
        socket.close();
      } catch {
        // Closed already.
      }
      resolve(value);
    };
    const timer = window.setTimeout(() => done(null), 8000);
    const send = () => {
      sentAt = performance.now();
      socket.send('probe');
    };
    socket.onopen = send;
    socket.onmessage = () => {
      trips.push(performance.now() - sentAt);
      if (trips.length < 3)
        send();
      else
        done(Math.round([...trips].sort((a, b) => a - b)[1]));
    };
    socket.onerror = () => done(null);
    socket.onclose = () => done(trips.length > 0 ? Math.round(trips[0]) : null);
  });
}

export async function checkThisBrowser(): Promise<CheckResult> {
  const problems: string[] = [];
  const game = engine.get();
  if (game.state !== 'ready' && game.state !== 'match')
    problems.push(english('Room.CheckNotUp'));
  else if (!engine.readyWithGame)
    problems.push(english('Room.CheckOtherData'));
  const self = await engine.selfCheck();
  if (self && !self.ok)
    problems.push(english('Room.CheckNoDraw', self.problems.join('; ') || english('Room.CheckNoReason')));
  const roundTrip = await probe();
  if (roundTrip === null)
    problems.push(english('Room.CheckBlocked'));
  return { problem: problems.length > 0 ? problems.join('; ') : null, roundTripMs: roundTrip ?? -1 };
}
