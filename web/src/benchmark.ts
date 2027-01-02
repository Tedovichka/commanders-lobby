// The BENCHMARK of the settings: a recorded battle of a game that the engine plays on this client, with no game server,
// and measures: the melee of eight armies in contact in the middle of a map, about 4000 units. A game with a benchmark has
// a recording for each protocol of the engine, <name>-p<protocol>-v2.bin of the site (tools/benchmark), which the lobby
// names with the game (GameInfo.benchmark) when it is of the game's data; a game without one has no benchmark.
import type { GameInfo } from './contracts';

/**
 * The address on the site of a game's recording for an engine of that protocol, with the build of the page in it (a
 * cache that kept the recording of an earlier kit under the same name misses it); null for a game without one, or for
 * an engine that has not said its protocol.
 */
export function benchmarkAddress(game: Pick<GameInfo, 'benchmark'>, protocol: number | undefined, build: string): string | null {
  const recording = game.benchmark;
  if (!recording || !protocol || protocol < 1)
    return null;
  return `/benchmark/${recording.name}-p${protocol}-v2.bin${build ? `?build=${encodeURIComponent(build)}` : ''}`;
}

/** The text of a result, as the settings show it and its report carries it: the game and the map, then the engine's. */
export const benchmarkText = (gameName: string, map: string, text: string) => `${gameName}, ${map}: ${text}`;

/**
 * Whether a run that ended with this error was stopped by the player, which is no failure: "stopped" after STOP of the
 * page, and in the native client "stopped in the game before its end" after Esc or STOP of the strip that its engine draws
 * over the run ("stopped with Esc before its end" from a shell of before).
 */
export const stoppedByPlayer = (error: string) => /^stopped\b/.test(error);
