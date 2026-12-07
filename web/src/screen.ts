// The screen of a phone or a tablet in a match: the full screen, the landscape the game is made for, and the words of the
// help of the keys of the fingers. The rules are plain functions (tests/screen.test.ts); the calls of the browser run only
// when the page makes them.
import { LANGUAGES, languageStore, t } from './text';

/** The pages are laid out for the window of the desktop client, 1600x900 and larger. */
export const DESIGN_WIDTH = 1600;
export const DESIGN_HEIGHT = 900;
/** A window as small as this or smaller is a phone's or an upright tablet's: compact, at its own size. */
export const COMPACT_WIDTH = 1100;
export const COMPACT_HEIGHT = 560;
const MIN_SCALE = 0.5;

/**
 * How the pages fit a window: a smaller window of a computer shows them whole and smaller, as the desktop client's
 * window would be drawn smaller, instead of cutting them, a larger one as they are; a phone's, or an upright
 * tablet's, takes them at their own size laid out for it (html.compact of styles.css), since at half the size they
 * are too small to read and to touch.
 */
export function pageLayout(width: number, height: number): { compact: boolean; scale: number } {
  if (width < COMPACT_WIDTH || height < COMPACT_HEIGHT)
    return { compact: true, scale: 1 };
  return { compact: false, scale: Math.max(MIN_SCALE, Math.min(1, width / DESIGN_WIDTH, height / DESIGN_HEIGHT)) };
}

/** A phone held upright is narrower than this; a tablet is not, held either way. */
export const PHONE_WIDTH = 700;
/** A phone held sideways is this high or lower; a tablet is higher, held either way. */
export const PHONE_HEIGHT = 500;
/** A phone's window, either way it is held, as a media query: styles.css lays the pages out for it with the same two. */
export const PHONE_QUERY = `(max-width: ${PHONE_WIDTH - 1}px), (max-height: ${PHONE_HEIGHT}px)`;

/**
 * A phone's window (the lobby did not fit an iPhone): narrower than 700 px held upright, 500 px high or
 * lower held sideways. Its pages take a layout of their own, with every control as large as a finger; a tablet's window is
 * wider and higher either way, and keeps the compact layout of pageLayout as it was.
 */
export function phoneLayout(width: number, height: number): boolean {
  return width < PHONE_WIDTH || height <= PHONE_HEIGHT;
}

/** What the page knows of the screen. */
export interface ScreenState {
  /** A phone or a tablet: its main pointer is a finger (touchScreen). */
  touch: boolean;
  /** The engine plays a match. */
  inMatch: boolean;
  /** Opened from the home screen as an app: the browser shows no bars to hide. */
  standalone: boolean;
  /** The browser has a full screen for a page: not Safari of the iPhone, which has it for videos only. */
  canFullscreen: boolean;
  /** The page is in the full screen now. */
  fullscreen: boolean;
  /** The screen is taller than wide. */
  portrait: boolean;
}

/**
 * The main pointer is a finger: a search that takes the focus as its window opens would open the keyboard of the
 * screen over half of it, so there the finger chooses whether to type.
 */
export function fingerFirst(): boolean {
  return typeof window !== 'undefined' && window.matchMedia?.('(pointer: coarse)').matches === true;
}

/** A phone or a tablet: a coarse main pointer, on a touch screen. A laptop with a touch screen and a mouse is not one. */
export function touchScreen(env: { coarsePointer: boolean; maxTouchPoints: number }): boolean {
  return env.coarsePointer && env.maxTouchPoints > 0;
}

/**
 * A match on a touch screen goes into the full screen of the browser, where there is one and the page is not in it: at the
 * player's next touch (a page may ask only within one), and again by the button over the match once the player left it.
 */
export function wantsFullscreen(s: ScreenState): boolean {
  return s.touch && s.inMatch && !s.standalone && s.canFullscreen && !s.fullscreen;
}

/** A match on a touch screen held upright is covered by the sign to turn the device: the game is made for landscape. */
export function wantsLandscape(s: ScreenState): boolean {
  return s.touch && s.inMatch && s.portrait;
}

type FullscreenDocument = Document & { webkitFullscreenEnabled?: boolean; webkitFullscreenElement?: Element | null };
type FullscreenRoot = HTMLElement & { webkitRequestFullscreen?: () => void };
type LockableOrientation = ScreenOrientation & { lock?: (orientation: string) => Promise<void> };

/** The state of the screen as the browser tells it now. */
export function readScreen(inMatch: boolean): ScreenState {
  const doc = document as FullscreenDocument;
  const root = document.documentElement as FullscreenRoot;
  return {
    touch: touchScreen({ coarsePointer: window.matchMedia('(pointer: coarse)').matches, maxTouchPoints: navigator.maxTouchPoints || 0 }),
    inMatch,
    standalone: window.matchMedia('(display-mode: fullscreen), (display-mode: standalone)').matches
      || (navigator as Navigator & { standalone?: boolean }).standalone === true,
    canFullscreen: (doc.fullscreenEnabled || doc.webkitFullscreenEnabled === true)
      && (typeof root.requestFullscreen === 'function' || typeof root.webkitRequestFullscreen === 'function'),
    fullscreen: !!(doc.fullscreenElement || doc.webkitFullscreenElement),
    portrait: window.matchMedia('(orientation: portrait)').matches,
  };
}

/** Calls back when what readScreen tells may have changed: the full screen, the size or the turn of the screen. */
export function watchScreen(changed: () => void): () => void {
  const portrait = window.matchMedia('(orientation: portrait)');
  document.addEventListener('fullscreenchange', changed);
  document.addEventListener('webkitfullscreenchange', changed);
  window.addEventListener('resize', changed);
  portrait.addEventListener('change', changed);
  return () => {
    document.removeEventListener('fullscreenchange', changed);
    document.removeEventListener('webkitfullscreenchange', changed);
    window.removeEventListener('resize', changed);
    portrait.removeEventListener('change', changed);
  };
}

/**
 * The whole page in the full screen, the frame of the engine with the pages of the lobby over it, then the landscape
 * locked where the browser locks it (Chrome of Android, in the full screen; Safari locks none). Only within a touch of the
 * player: the request must come before anything awaits.
 */
export function enterFullscreen() {
  const root = document.documentElement as FullscreenRoot;
  const lockLandscape = () => {
    (screen.orientation as LockableOrientation | undefined)?.lock?.('landscape').catch(() => {});
  };
  if (typeof root.requestFullscreen === 'function') {
    root.requestFullscreen({ navigationUI: 'hide' }).then(lockLandscape, () => {});
  } else if (typeof root.webkitRequestFullscreen === 'function') {
    root.webkitRequestFullscreen();
    lockLandscape();
  }
}

/**
 * The next touch of the player, on the pages of the lobby or in the frame of the engine (of the same site), goes into the
 * full screen: a touch ends with pointerup and touchend, either of which lets a page ask for it. Returns the undoing.
 */
export function fullscreenAtNextTouch(frame: Window | null): () => void {
  const targets: EventTarget[] = [document];
  if (frame)
    targets.push(frame);
  const events = ['pointerup', 'touchend'];
  const done = () => {
    for (const target of targets) {
      for (const type of events)
        target.removeEventListener(type, touched, true);
    }
  };
  function touched(event: Event) {
    if (event.type === 'pointerup' && (event as PointerEvent).pointerType !== 'touch')
      return;
    done();
    enterFullscreen();
  }
  for (const target of targets) {
    for (const type of events)
      target.addEventListener(type, touched, true);
  }
  return done;
}

/**
 * The words of the help of the keys of the fingers, which the engine page draws over a match when its key with the question
 * mark is touched (commanders.setTouchHelp, by the names of TOUCH_HELP_TEXTS in its main.js): each the text
 * TouchHelp.<Name> of the lobby.
 */
export const TOUCH_HELP_WORDS = ['help', 'close', 'gestures', 'teams', 'teamsTap', 'teamsTwice', 'teamsHold', 'shift', 'shiftNote',
  'ctrl', 'ctrlNote', 'alt', 'altNote', 'stop', 'stopNote', 'heldNote', 'chat', 'bar', 'camera', 'home', 'event', 'menu', 'tap',
  'tapNote', 'double', 'doubleNote', 'drag', 'dragNote', 'hold', 'holdNote', 'twoTap', 'twoTapNote', 'twoDrag', 'twoDragNote',
  'pinch', 'pinchNote', 'radar', 'radarNote'] as const;

/** The key of the text of a word of the help: help is TouchHelp.Help, teamsTap TouchHelp.TeamsTap. */
export function touchHelpKey(word: string): string {
  return `TouchHelp.${word[0].toUpperCase()}${word.slice(1)}`;
}

/** The words of the help in the language shown, with dir rtl where it is written from the right. */
export function touchHelpTexts(): Record<string, string> {
  const texts: Record<string, string> = { dir: LANGUAGES.find((l) => l.code === languageStore.get())?.rtl ? 'rtl' : 'ltr' };
  for (const word of TOUCH_HELP_WORDS)
    texts[word] = t(touchHelpKey(word));
  return texts;
}
