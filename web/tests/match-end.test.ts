// The end of the player's own match in the lobby (src/lobby.ts), with a hub of the test: after SURRENDER the results
// page waits for the server's ending (awaitResult). MAIN MENU on that page, or the ending itself, leaves no match to go
// back to (the banner YOU ARE IN A MATCH of Shell.tsx shows while activeGame is set), and BACK TO THE GAME on a match
// that is over already lands in the lobby, or on its results, never on the hub's error (no_game).
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { fake, fakePackage } from './harness.mjs';

fakePackage('@microsoft/signalr', new URL('./fakes/signalr.mjs', import.meta.url));
fake('siteVersion.ts', new URL('./fakes/siteVersion.mjs', import.meta.url));
const { Lobby, LobbyError } = await import('../src/lobby.ts');

const MATCH_1 = 'aaaaaaaa-0000-0000-0000-000000000001';
const MATCH_2 = 'aaaaaaaa-0000-0000-0000-000000000002';
const ticket = (matchId: string) => ({ matchId, host: 'localhost', port: 1, token: 't', slot: 0, gameOptions: '', spectator: false,
  mapId: 'map', spectatorDelaySeconds: 0, relayPath: '', tunnel: false, directUrl: '', directCertificate: '' });
const ending = (matchId: string) => ({ matchId, state: 3 as const, players: [], rated: false, serverFailed: false, timelineSeconds: 0 });
const me = { id: 'u', login: 'player', rating: 1000, wins: 0, losses: 0 };
/** What GetState of the hub says once the match is over: no match, and the ending kept for the player when there is one. */
const stateAfter = (result: ReturnType<typeof ending> | null) => ({ me, online: [], rooms: [], matches: [], myRoom: null, activeGame: null,
  servers: null, rejoinSeconds: 0, result });

type Answer = (...args: unknown[]) => unknown;
/** A lobby on a hub of the test, online, in the player's match: what each method of the hub answers, and the calls it got. */
function inMatch(answers: Record<string, Answer> = {}) {
  const lobby = new Lobby();
  const calls: string[] = [];
  const page = lobby as unknown as { hub: unknown; set(change: object): void; takeResult(result: object): void };
  page.hub = {
    state: 'Connected',
    invoke: async (method: string, ...args: unknown[]) => {
      calls.push(method);
      const answer = answers[method];
      if (!answer)
        throw new Error(`HubException: no_answer: the test has no answer for ${method}`);
      return answer(...args);
    },
  };
  page.set({ phase: 'online', me, activeGame: ticket(MATCH_1), rejoinUntil: 0 });
  return { lobby, page, calls };
}
/** The error of the hub for a player in no match, as SignalR gives it. */
const notInGame = () => {
  throw new Error("An unexpected error occurred invoking 'Rejoin' on the server. HubException: no_game: You are not in a game.");
};

test('MAIN MENU of the results page that waits leaves no match to go back to, before the ending and after it', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { lobby, page } = inMatch();
  lobby.awaitResult(ticket(MATCH_1), true);
  assert.equal(lobby.get().awaitingResult?.ticket.matchId, MATCH_1);
  lobby.stopAwaitingResult();
  assert.equal(lobby.get().awaitingResult, null);
  assert.equal(lobby.get().activeGame, null, 'no YOU ARE IN A MATCH while the ending is on its way');
  page.takeResult(ending(MATCH_1));
  assert.equal(lobby.get().result, null, 'the ending of the match left for the lobby does not show over it');
  assert.equal(lobby.get().activeGame, null, 'no YOU ARE IN A MATCH after the ending came');
});

test('the ending of a match whose results the player closed drops that match from the lobby too', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { lobby, page } = inMatch();
  lobby.awaitResult(ticket(MATCH_1), true);
  lobby.stopAwaitingResult();
  // The hub's state of before the server ended the match, as after the lobby's link came back in between.
  page.set({ activeGame: ticket(MATCH_1) });
  page.takeResult(ending(MATCH_1));
  assert.equal(lobby.get().result, null);
  assert.equal(lobby.get().activeGame, null);
  assert.equal(lobby.get().rejoinUntil, 0);
});

test('the ending of a match left for the lobby leaves the next match alone', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { lobby, page } = inMatch();
  lobby.awaitResult(ticket(MATCH_1), true);
  lobby.stopAwaitingResult();
  // The player started the next match before the ending of the one before came.
  page.set({ activeGame: ticket(MATCH_2) });
  page.takeResult(ending(MATCH_1));
  assert.equal(lobby.get().activeGame?.matchId, MATCH_2);
});

test('the ending that the results page waited for shows, and the match is over', (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { lobby, page } = inMatch();
  lobby.awaitResult(ticket(MATCH_1), true);
  page.takeResult(ending(MATCH_1));
  assert.equal(lobby.get().result?.matchId, MATCH_1);
  assert.equal(lobby.get().awaitingResult, null);
  assert.equal(lobby.get().activeGame, null);
});

test('BACK TO THE GAME on a match that is over lands on its results, which the lobby kept, without an error', async () => {
  const { lobby, calls } = inMatch({ Rejoin: notInGame, GetState: () => stateAfter(ending(MATCH_1)) });
  await lobby.run(lobby.rejoin);
  assert.equal(lobby.get().notice, '', 'no error over the page');
  assert.equal(lobby.get().activeGame, null);
  assert.equal(lobby.get().starting, null, 'no engine start for a match that is over');
  assert.equal(lobby.get().result?.matchId, MATCH_1);
  assert.deepEqual(calls.slice(0, 2), ['Rejoin', 'GetState']);
});

test('BACK TO THE GAME on a match that is over and closed lands in the lobby, without an error', async (t) => {
  t.mock.timers.enable({ apis: ['setTimeout'] });
  const { lobby } = inMatch({ Rejoin: notInGame, GetState: () => stateAfter(ending(MATCH_1)) });
  lobby.awaitResult(ticket(MATCH_1), true);
  lobby.stopAwaitingResult();
  (lobby as unknown as { set(change: object): void }).set({ activeGame: ticket(MATCH_1) });
  await lobby.run(lobby.rejoin);
  assert.equal(lobby.get().notice, '');
  assert.equal(lobby.get().activeGame, null);
  assert.equal(lobby.get().result, null, 'the results the player left are not shown again');
});

test('BACK TO THE GAME into a match that still runs takes its ticket', async () => {
  const { lobby } = inMatch({ Rejoin: () => ticket(MATCH_1) });
  await lobby.rejoin();
  assert.equal(lobby.get().starting?.matchId, MATCH_1);
  assert.equal(lobby.get().activeGame?.matchId, MATCH_1);
});

test('another error of BACK TO THE GAME is still said', async () => {
  const { lobby } = inMatch({
    Rejoin: () => {
      throw new Error("An unexpected error occurred invoking 'Rejoin' on the server. HubException: no_server: The game server is gone.");
    },
  });
  await assert.rejects(lobby.rejoin(), (error: unknown) => error instanceof LobbyError && error.code === 'no_server');
  assert.equal(lobby.get().activeGame?.matchId, MATCH_1, 'the match stays offered');
});
