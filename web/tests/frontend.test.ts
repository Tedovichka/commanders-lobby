// The lobby over the running match (src/frontend.ts), with a fake engine and lobby: what was the page half of the suite's
// cases esc-loop and stale-end (Esc opens the menu in every match of a tab, an end of the match before touches nothing
// of the next), chat-line (Enter, the line, back to the game, the chat of the match) and settings-live (the dictionary
// that goes to the game).
import assert from 'node:assert/strict';
import { beforeEach, test } from 'node:test';
import { fake } from './harness.mjs';

fake('engine.ts', new URL('./fakes/engine.mjs', import.meta.url));
fake('lobby.ts', new URL('./fakes/lobby.mjs', import.meta.url));
fake('siteVersion.ts', new URL('./fakes/siteVersion.mjs', import.meta.url));
const { Frontend, GamePage, isPaused } = await import('../src/frontend.ts');
const { engine, sent } = await import('./fakes/engine.mjs');
const { chats, awaited, lobby: fakeLobby } = await import('./fakes/lobby.mjs');
const { siteVersion } = await import('./fakes/siteVersion.mjs');

// The messages of the protocol (LobbyFrontend.h of the game).
const ToGameOverlay = 5, ToGameSettings = 6, ToGameSurrender = 7, ToGameChat = 8, ToGameVote = 9;
const ToLobbyMatchEnded = 7, ToLobbyShowPage = 9, ToLobbySettings = 10, ToLobbyChat = 13;

const MATCH_1 = 'aaaaaaaa-0000-0000-0000-000000000001';
const MATCH_2 = 'aaaaaaaa-0000-0000-0000-000000000002';
const ticket = (matchId: string, spectator = false) => ({ matchId, host: 'localhost', port: 1, token: 't', slot: spectator ? -1 : 0, gameOptions: '',
  spectator, mapId: 'map', spectatorDelaySeconds: 0, relayPath: '', tunnel: false, directUrl: '', directCertificate: '' });
const encode = (text: string) => new TextEncoder().encode(text);
const esc = (frontend: InstanceType<typeof Frontend>) => frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.Menu]));
const overlays = () => sent.filter((m) => m.kind === ToGameOverlay).map((m) => m.payload[0]);

let frontend: InstanceType<typeof Frontend>;
beforeEach(() => {
  frontend = new Frontend();
  sent.length = 0;
  chats.length = 0;
  fakeLobby.resetAwait();
  engine.focused = 0;
});

// esc-loop: Esc in a match opens the menu, the menu covers the game (overlay 1) and SURRENDER goes to the game.
test('Esc opens the menu in each of four matches of a tab, and surrender gives the game back', () => {
  for (let i = 1; i <= 4; i++) {
    const id = `aaaaaaaa-0000-0000-0000-00000000000${i}`;
    frontend.matchStarting(ticket(id));
    frontend.engineMatchStarted({ matchId: id });
    esc(frontend);
    assert.equal(frontend.get().page, 'menu', `match ${i}: the menu`);
    frontend.surrender();
    assert.equal(frontend.get().page, null, `match ${i}: back to the game after SURRENDER`);
    frontend.receive(ToLobbyMatchEnded, new Uint8Array([0]));
    assert.equal(frontend.get().ticket, null, `match ${i}: its end ends it`);
  }
  assert.equal(sent.filter((m) => m.kind === ToGameSurrender).length, 4);
  assert.deepEqual(overlays(), [1, 0, 1, 0, 1, 0, 1, 0]);
});

test('Esc outside a match opens nothing', () => {
  esc(frontend);
  assert.equal(frontend.get().page, null);
});

// stale-end: the engine's end of the match before reaches the page after the lobby began the next one.
test('an end of the match before, after the next began, leaves the new match its menu', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  frontend.matchStarting(ticket(MATCH_2));
  frontend.receive(ToLobbyMatchEnded, new Uint8Array([0]));
  frontend.matchEnded({ reason: 'ended', matchId: MATCH_1 });
  assert.equal(frontend.get().ticket?.matchId, MATCH_2, 'the ticket of the new match stays');
  frontend.engineMatchStarted({ matchId: MATCH_2 });
  esc(frontend);
  assert.equal(frontend.get().page, 'menu');
});

test('the end of the match itself ends it, by its id in any case', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1.toUpperCase() });
  frontend.receive(ToLobbyMatchEnded, new Uint8Array([0]));
  assert.equal(frontend.get().ticket, null);
});

// The results page waits for the ending of the player's own match that the engine left: a player was put in the
// lobby by SURRENDER for the seconds until the server's ending came. Not for a spectator, nor for data the server refused.
test("the end of the player's own match has the results page wait for its ending, DEFEAT after SURRENDER", () => {
  const end = (matchId: string, spectator: boolean, payload: Uint8Array, surrender: boolean) => {
    frontend.matchStarting(ticket(matchId, spectator));
    frontend.engineMatchStarted({ matchId });
    if (surrender)
      frontend.surrender();
    frontend.receive(ToLobbyMatchEnded, payload);
    assert.equal(frontend.get().ticket, null);
  };
  end(MATCH_1, false, new Uint8Array([0]), true);
  end(MATCH_2, false, new Uint8Array([0]), false);
  // The native shell's engine says how it ended: surrendered (3) is DEFEAT too.
  end(MATCH_1, false, new Uint8Array([0, 3]), false);
  assert.deepEqual(awaited, [{ matchId: MATCH_1, surrendered: true }, { matchId: MATCH_2, surrendered: false }, { matchId: MATCH_1, surrendered: true }]);
  fakeLobby.resetAwait();
  end(MATCH_1, true, new Uint8Array([0]), true);
  const refused = new Uint8Array(9);
  refused[0] = 2;
  end(MATCH_2, false, refused, false);
  // A match that could not start (1), another rate of the logic (3) or protocol (4), a lost connection of the native shell.
  for (const payload of [[1], [3, 0, 0, 0, 0, 0, 0, 0, 0], [4, 0, 0, 0, 0, 0, 0, 0, 0], [0, 1]])
    end(MATCH_1, false, new Uint8Array(payload), false);
  assert.deepEqual(awaited, [], 'no wait for a spectator, for refused data, a failed start, another rate or protocol, a lost link');
});

// The browser's engine page tells the end only by its event (no ToLobbyMatchEnded comes): the results page waits from
// it. Not for a spectator, another rate or protocol, refused data, or a lost link that the lobby joins again.
test("the browser's end of the match has the results page wait too, by the page's reason", () => {
  const end = (matchId: string, reason: string, spectator = false, surrender = false) => {
    frontend.matchStarting(ticket(matchId, spectator));
    frontend.engineMatchStarted({ matchId });
    if (surrender)
      frontend.surrender();
    frontend.matchEnded({ reason, matchId });
  };
  end(MATCH_1, 'surrendered', false, true);
  end(MATCH_2, 'normal');
  end(MATCH_1, 'left');
  assert.deepEqual(awaited, [{ matchId: MATCH_1, surrendered: true }, { matchId: MATCH_2, surrendered: false }, { matchId: MATCH_1, surrendered: false }]);
  fakeLobby.resetAwait();
  end(MATCH_1, 'surrendered', true, true);
  end(MATCH_2, 'frameRate');
  end(MATCH_1, 'protocol');
  end(MATCH_2, 'rejected');
  end(MATCH_1, 'connectionLost');
  assert.deepEqual(awaited, [], 'no wait for a spectator, another rate or protocol, refused data, a lost link');
  // The native shell tells the end twice, its engine's message and then the page's event: one wait, from the first.
  fakeLobby.resetAwait();
  frontend.matchStarting(ticket(MATCH_2));
  frontend.engineMatchStarted({ matchId: MATCH_2 });
  frontend.receive(ToLobbyMatchEnded, new Uint8Array([0, 3]));
  frontend.matchEnded({ reason: 'surrendered', matchId: MATCH_2 });
  assert.deepEqual(awaited, [{ matchId: MATCH_2, surrendered: true }]);
});

// The end of a match of another protocol (hot-deploy): the page looks whether the site has a newer build, which it loads only
// then (siteVersion.check). It does not mark itself updated at once: a page as new as the site's would load the same engine
// again and again, where a match of another build is joined with its own engine page (engine.ts ticketPin).
test('the end of a match of another protocol looks for a newer site instead of loading the page again', () => {
  const updated = siteVersion.updated;
  const checked = siteVersion.checked;
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  frontend.matchEnded({ reason: 'protocol', matchId: MATCH_1 });
  assert.equal(siteVersion.updated, updated);
  assert.equal(siteVersion.checked, checked + 1);
});

// The page's lost connection after the engine's own end: the match goes on, the lobby offers the way back, no results
// page waits. After SURRENDER the link that the server closed is the end of the match: the results page waits on.
test('a lost connection after the end cancels the wait for the ending, unless the player surrendered', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  frontend.receive(ToLobbyMatchEnded, new Uint8Array([0]));
  frontend.matchEnded({ reason: 'connectionLost', matchId: MATCH_1 });
  assert.deepEqual(awaited, [{ matchId: MATCH_1, surrendered: false }, { matchId: MATCH_1, cancelled: true }]);
  assert.equal(frontend.get().rejoinWhenReady, true);
  fakeLobby.resetAwait();
  frontend.rejoined();
  frontend.matchStarting(ticket(MATCH_2));
  frontend.engineMatchStarted({ matchId: MATCH_2 });
  frontend.surrender();
  frontend.receive(ToLobbyMatchEnded, new Uint8Array([0]));
  frontend.matchEnded({ reason: 'connectionLost', matchId: MATCH_2 });
  assert.deepEqual(awaited, [{ matchId: MATCH_2, surrendered: true }]);
  assert.equal(frontend.get().rejoinWhenReady, false);
});

test('a lost connection brings the player back, unless they surrendered', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.matchEnded({ reason: 'connectionLost', matchId: MATCH_1 });
  assert.equal(frontend.get().rejoinWhenReady, true);
  frontend.rejoined();
  frontend.matchStarting(ticket(MATCH_2));
  frontend.surrender();
  frontend.matchEnded({ reason: 'connectionLost', matchId: MATCH_2 });
  assert.equal(frontend.get().rejoinWhenReady, false);
});

// A page of before an update of the site loads again only after the start of its match (App): the start lasts from the
// ticket taken until the engine says that the match started, ended or failed.
test('the start of a match lasts until the engine starts, ends or fails it', () => {
  assert.equal(frontend.get().launching, false);
  frontend.matchStarting(ticket(MATCH_1));
  assert.equal(frontend.get().launching, true);
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  assert.equal(frontend.get().launching, false);
  frontend.matchStarting(ticket(MATCH_2));
  // The end of the match before touches nothing of the start of the next.
  frontend.matchEnded({ reason: 'normal', matchId: MATCH_1 });
  assert.equal(frontend.get().launching, true);
  frontend.matchEnded({ reason: 'connectionLost', matchId: MATCH_2 });
  assert.equal(frontend.get().launching, false);
  frontend.matchStarting(ticket(MATCH_1));
  frontend.launchFailed();
  assert.equal(frontend.get().launching, false);
});

// chat-line: Enter in the running match is a line over the game, which keeps the keys until it sends.
test('Enter in the match opens the line over the game, without covering it', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.ChatEveryone]));
  assert.equal(frontend.get().page, 'chat');
  assert.equal(frontend.get().chatOverGame, true);
  assert.deepEqual(overlays(), [], 'the game is not covered');
});

test('Enter on the line sends it to everyone, closes it and gives the game the keys', async () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.ChatEveryone]));
  await frontend.sendLine('  gg  ', true);
  assert.deepEqual(chats, [{ channel: 'match:aaaaaaaa000000000000000000000001', text: 'gg' }]);
  assert.equal(frontend.get().page, null);
  assert.deepEqual(overlays(), [0]);
  assert.equal(engine.focused, 1);
});

test('the allies\' line goes to the team; a spectator\'s always to everyone', async () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.ChatAllies]));
  await frontend.sendLine('push left', true);
  frontend.matchStarting(ticket(MATCH_2, true));
  frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.ChatAllies]));
  assert.equal(frontend.get().toAllies, false, 'a spectator has no allies');
  frontend.setToAllies(true);
  await frontend.sendLine('nice', true);
  assert.deepEqual(chats.map((c) => c.channel), ['team:aaaaaaaa000000000000000000000001', 'match:aaaaaaaa000000000000000000000002']);
});

test('an empty line or one without a match sends nothing', async () => {
  await frontend.sendLine('hello', true);
  frontend.matchStarting(ticket(MATCH_1));
  await frontend.sendLine('   ', false);
  assert.deepEqual(chats, []);
});

test('the lines of the match go to the game, the allies\' and the spectators\' marked, and stay for the chat page', () => {
  frontend.matchStarting(ticket(MATCH_1));
  const colors: Record<string, string> = { ally: '#ff0000' };
  frontend.chat({ channel: 'team:aaaaaaaa000000000000000000000001', from: 'ally', text: 'hi', sentAt: '' } as never, (n) => colors[n] ?? null);
  frontend.chat({ channel: 'match:aaaaaaaa000000000000000000000001', from: 'watcher', text: 'wow', sentAt: '' } as never, (n) => colors[n] ?? null);
  frontend.chat({ channel: 'global', from: 'someone', text: 'elsewhere', sentAt: '' } as never, () => null);
  assert.deepEqual(frontend.get().lines.map((l) => l.audience), ['allies', 'spectators']);
  const toGame = sent.filter((m) => m.kind === ToGameChat);
  assert.deepEqual(toGame.map((m) => m.payload[0]), [1, 2]);
  assert.equal(new TextDecoder().decode(new Uint8Array(toGame[0].payload.slice(1))), 'ally\nhi');
});

test('a line written in the game\'s own chat line (the native client) goes to the chat of the match', async () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.receive(ToLobbyChat, new Uint8Array([1, ...encode(' to the team ')]));
  await new Promise((resolve) => setImmediate(resolve));
  assert.deepEqual(chats, [{ channel: 'team:aaaaaaaa000000000000000000000001', text: 'to the team' }]);
});

// settings-live, the page half: the whole dictionary goes to the game as key=value lines, and the game's answer is kept.
test('the settings go to the game as key=value lines, and what the game says it uses is kept', () => {
  frontend.applySettings({ TextureFilter: 4, AnisotropyLevel: 16, ShowTrees: 0, Retaliation: 0, Gamma: 50.4 });
  const message = sent.find((m) => m.kind === ToGameSettings);
  assert.equal(new TextDecoder().decode(new Uint8Array(message?.payload ?? [])), 'TextureFilter=4\nAnisotropyLevel=16\nShowTrees=0\nRetaliation=0\nGamma=50\n');
  frontend.receive(ToLobbySettings, encode('TextureFilter=4\nRetaliation=0\nbroken\nGamma=x\n'));
  assert.deepEqual(frontend.get().settings, { TextureFilter: 4, Retaliation: 0 });
  frontend.forgetGameSettings();
  assert.deepEqual(frontend.get().settings, {});
});

test('the settings page over the match leaves the game audible (overlay 2), the menu silent (1)', () => {
  frontend.matchStarting(ticket(MATCH_1));
  frontend.receive(ToLobbyShowPage, new Uint8Array([GamePage.Settings]));
  frontend.close();
  esc(frontend);
  assert.deepEqual(overlays(), [2, 0, 1]);
});

// The native client's engine draws the chat line and the strips over its match in the CSS pixels of the page.
test('the pixel ratio of the page goes to the game in hundredths, little end first, within 0.5 and 4', () => {
  const window = globalThis as unknown as { window?: { devicePixelRatio?: number } };
  const before = window.window;
  try {
    for (const [ratio, bytes] of [[1, [100, 0]], [1.25, [125, 0]], [3, [44, 1]], [8, [144, 1]], [0.2, [50, 0]]] as const) {
      window.window = { devicePixelRatio: ratio };
      sent.length = 0;
      frontend.sendPixelRatio();
      assert.deepEqual(sent, [{ kind: 13, payload: bytes }], String(ratio));
    }
  } finally {
    window.window = before;
  }
});

// The pause of a match of one human against bots: the game adds solo=1 to its waiting lines, and the page shows it
// without the countdown of its day. Games before it send none, nor do the pauses of two or more.
test('A solo pause comes with solo=1, others without', () => {
  const ToLobbyWaiting = 12;
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  frontend.receive(ToLobbyWaiting, encode('vote=1\npaused=0\t86399\t0\t1\t0\tPlayer\nsolo=1\n'));
  assert.equal(frontend.get().waiting?.solo, true);
  assert.equal(frontend.get().waiting?.paused?.secondsLeft, 86399);
  assert.equal(frontend.get().waiting?.paused?.name, 'Player');
  assert.deepEqual(frontend.get().waiting?.players, []);
  frontend.receive(ToLobbyWaiting, encode('vote=1\npaused=0\t59\t0\t2\t0\tPlayer\n'));
  assert.equal(frontend.get().waiting?.solo, false);
  assert.equal(frontend.get().waiting?.paused?.secondsLeft, 59);
});

// TheSuperHackers @feature tedovichka 21/12/2026 SAVE GAME of the menu asks the game server for a save: the vote 4 (VOTE_SAVE of
// the engine), about no player.
test('a save goes to the game as the vote of a save', () => {
  frontend.vote('save');
  frontend.vote('pause');
  const votes = sent.filter((m) => m.kind === ToGameVote).map((m) => [...m.payload]);
  assert.deepEqual(votes, [[4, 255], [2, 255]]);
});

// Save and exit: the vote 5 (VOTE_SAVE_EXIT of the engine), about no player; the game sends the request as a saveexit= line,
// alone or with a pause, and the match goes on while it lasts.
test('save and exit goes to the game as its vote, and its request comes as saveexit=', () => {
  const ToLobbyWaiting = 12;
  frontend.vote('saveExit');
  const votes = sent.filter((m) => m.kind === ToGameVote).map((m) => [...m.payload]);
  assert.deepEqual(votes.at(-1), [5, 255]);
  frontend.matchStarting(ticket(MATCH_1));
  frontend.engineMatchStarted({ matchId: MATCH_1 });
  frontend.receive(ToLobbyWaiting, encode('vote=1\nsaveexit=1\t29\t1\t2\t0\tGuest\n'));
  const waiting = frontend.get().waiting;
  assert.equal(waiting?.saveExit?.name, 'Guest');
  assert.equal(waiting?.saveExit?.votes, 1);
  assert.equal(waiting?.saveExit?.needed, 2);
  assert.equal(waiting?.saveExit?.mine, false);
  assert.equal(waiting?.request, null);
  assert.equal(isPaused(waiting ?? null), false);
  frontend.receive(ToLobbyWaiting, encode('vote=1\n'));
  assert.equal(frontend.get().waiting, null);
});
