// src/engine.ts for the tests: what the lobby sends to the game (frontendSend), and how often it gave the game the keys.
export const sent = [];
export const engine = {
  focused: 0,
  frontendSend(kind, payload) {
    sent.push({ kind, payload: Array.from(payload ?? []) });
  },
  focus() {
    engine.focused++;
  },
  onFrontend: null,
  onMatchEnded: null,
  onMatchStarted: null,
  onMatchFailed: null,
};
export const nativeShell = null;
