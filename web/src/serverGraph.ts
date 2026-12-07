import type { MatchServerStatus } from './contracts';

/** The seconds that the graph of the server spans: as many statuses as the lobby gives the players page, a second apart. */
export const SERVER_GRAPH_SECONDS = 180;
/** The top of the graph above the full speed, so that a server that catches up shows above the line of the full speed. */
export const SERVER_GRAPH_HEADROOM = 1.25;

/** The full speed of a status: the logic frames a second that keep the game at full speed, 30 before the server tells. */
export function serverTarget(status: MatchServerStatus | null): number {
  return status && status.targetFramesPerSecond > 0 ? status.targetFramesPerSecond : 30;
}

/** good at the full speed, warn a little below it, bad where every player's game runs visibly slower. */
export function serverClass(framesPerSecond: number, target: number): 'good' | 'warn' | 'bad' {
  const ratio = target > 0 ? framesPerSecond / target : 1;
  return ratio >= 0.97 ? 'good' : ratio >= 0.85 ? 'warn' : 'bad';
}

/** The height of the line of the full speed in a graph of this height, from its top. */
export function serverTargetY(height: number): number {
  return height - height / SERVER_GRAPH_HEADROOM;
}

/** The points of the graph in runs between the pauses of the game: newest at the right, a second a step. */
function serverGraphRuns(status: MatchServerStatus, width: number, height: number, seconds: number): Array<Array<[number, number]>> {
  const samples = status.samples;
  const top = serverTarget(status) * SERVER_GRAPH_HEADROOM;
  const step = width / (seconds - 1);
  const runs: Array<Array<[number, number]>> = [];
  let run: Array<[number, number]> | null = null;
  samples.forEach((sample, i) => {
    if (sample.paused) {
      run = null;
      return;
    }
    if (run === null)
      runs.push(run = []);
    const x = width - (samples.length - 1 - i) * step;
    const y = height - (Math.min(Math.max(sample.framesPerSecond, 0), top) / top) * height;
    run.push([x, y]);
  });
  return runs;
}

const point = ([x, y]: [number, number]) => `${x.toFixed(1)},${y.toFixed(1)}`;

/** The line of the graph: newest at the right, a second a step; a pause of the game breaks the line. */
export function serverGraphPath(status: MatchServerStatus, width: number, height: number, seconds = SERVER_GRAPH_SECONDS): string {
  return serverGraphRuns(status, width, height, seconds).map((run) => run.map((p, i) => (i === 0 ? 'M' : 'L') + point(p)).join('')).join('');
}

/** The area under the line down to the bottom of the graph, one shape for each run of the line. */
export function serverGraphArea(status: MatchServerStatus, width: number, height: number, seconds = SERVER_GRAPH_SECONDS): string {
  return serverGraphRuns(status, width, height, seconds)
    .map((run) => `M${run[0][0].toFixed(1)},${height.toFixed(1)}` + run.map((p) => 'L' + point(p)).join('') + `L${run[run.length - 1][0].toFixed(1)},${height.toFixed(1)}Z`)
    .join('');
}
