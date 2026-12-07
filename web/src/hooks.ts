import { useEffect, useState, useSyncExternalStore } from 'react';
import { engine } from './engine';
import { gameSync } from './games';
import { lobby } from './lobby';
import { PHONE_QUERY } from './screen';
import { siteVersion } from './siteVersion';

export const useLobby = () => useSyncExternalStore(lobby.subscribe, lobby.get);
export const useEngine = () => useSyncExternalStore(engine.subscribe, engine.get);
/** Why the game that the room or match wants could not be had; null while nothing failed. */
export const useGameFailure = () => useSyncExternalStore(gameSync.subscribe, gameSync.getFailure);
/** The match chosen to WATCH while its game comes; null while none. */
export const useWatch = () => useSyncExternalStore(gameSync.subscribe, gameSync.getWatch);
/** The site was updated while this page was open. */
export const useSiteUpdated = () => useSyncExternalStore(siteVersion.subscribe, siteVersion.isUpdated);

const phoneScreen = typeof window !== 'undefined' && window.matchMedia ? window.matchMedia(PHONE_QUERY) : null;
const watchPhone = (changed: () => void) => {
  phoneScreen?.addEventListener('change', changed);
  return () => phoneScreen?.removeEventListener('change', changed);
};
/** The window is a phone's (screen.ts PHONE_QUERY), as it turns: a choice too wide for a phone takes another form there. */
export const usePhone = () => useSyncExternalStore(watchPhone, () => phoneScreen?.matches === true);

/** Draws again once a second, for the texts that count time. */
export function useSecondTick() {
  const [, setTick] = useState(0);
  useEffect(() => {
    const timer = window.setInterval(() => setTick((n) => n + 1), 1000);
    return () => window.clearInterval(timer);
  }, []);
}
