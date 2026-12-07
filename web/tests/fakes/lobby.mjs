// src/lobby.ts for the tests: the chat lines the page sends, the endings its results page waits for, and the player signed in.
export const chats = [];
export const awaited = [];
let awaiting = null;
export const lobby = {
  me: { login: 'player' },
  get: () => ({ me: lobby.me, awaitingResult: awaiting }),
  run: async (work) => work(),
  sendChat: async (channel, text) => {
    chats.push({ channel, text });
    return true;
  },
  awaitResult: (ticket, surrendered) => {
    awaited.push({ matchId: ticket.matchId, surrendered });
    awaiting = { ticket, surrendered };
  },
  cancelAwaitResult: () => {
    if (awaiting)
      awaited.push({ matchId: awaiting.ticket.matchId, cancelled: true });
    awaiting = null;
  },
  resetAwait: () => {
    awaited.length = 0;
    awaiting = null;
  },
};
