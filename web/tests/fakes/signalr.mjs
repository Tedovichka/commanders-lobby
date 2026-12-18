// @microsoft/signalr for the tests of src/lobby.ts: the names it imports. A test gives the lobby a hub of its own
// (Lobby.hub) with the state and the invoke it needs; no connection is ever built.
export const HubConnectionState = {
  Disconnected: 'Disconnected',
  Connecting: 'Connecting',
  Connected: 'Connected',
  Disconnecting: 'Disconnecting',
  Reconnecting: 'Reconnecting',
};
export const LogLevel = { Trace: 0, Debug: 1, Information: 2, Warning: 3, Error: 4, Critical: 5, None: 6 };
export class HubConnection {}
export class HubConnectionBuilder {
  withUrl() {
    return this;
  }

  withAutomaticReconnect() {
    return this;
  }

  configureLogging() {
    return this;
  }

  build() {
    throw new Error('the tests build no hub connection');
  }
}
