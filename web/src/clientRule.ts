// What this client does with mods and with the full screen, by what it is: a browser, or the native client of a shell
// (whose window may have a folder picker of its own, as WebView2's, which is not used). No imports here, for node --test
// (tests/client-rule.test.ts).

/** native: the shell of the native client gets and keeps the mods; yes: File System Access; brave: once its setting is on; no. */
export type ModSupport = 'native' | 'yes' | 'brave' | 'no';

export function modSupportOf(client: { native: boolean; picker: boolean; brave: boolean }): ModSupport {
  return client.native ? 'native' : client.picker ? 'yes' : client.brave ? 'brave' : 'no';
}

/**
 * Why a game cannot be had here, as a mod's card and a room say it: an older shell runs the Community Patch alone; a
 * browser without File System Access gets no mods; Brave until its setting is on. A game with an engine of its own
 * (ownEngine) is for the browsers alone. Null where it can be had: never a browser's name under the native client, but
 * for a game that only browsers have.
 */
export type ModNote = 'old-shell' | 'browser-only' | 'brave' | 'no-mods' | null;

export function modNoteOf(support: ModSupport, runsHere: boolean, ownEngine = false): ModNote {
  if (support === 'native')
    return runsHere ? null : ownEngine ? 'browser-only' : 'old-shell';
  return support === 'yes' ? null : support === 'brave' ? 'brave' : 'no-mods';
}

/**
 * The full screen of the settings: the shell's window where its bridge has setFullscreen; none under a shell without it
 * (WebKitGTK of the Linux app aborts on the page's own request); the browser's otherwise.
 */
export function fullscreenOf(client: { native: boolean; shellFullscreen: boolean }): 'shell' | 'browser' | 'hidden' {
  if (client.native)
    return client.shellFullscreen ? 'shell' : 'hidden';
  return 'browser';
}
