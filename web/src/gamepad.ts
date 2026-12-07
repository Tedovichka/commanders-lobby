// The gamepad on the lobby's side. The engine plays the match with it (engine GameClient/Gamepad.h, the engine page reads
// the pad itself). The lobby names the pad on the settings page, and the pad steps over the buttons of its pages, those
// of the lobby (App.tsx) and those over the match (MatchOverlay.tsx): the cross or the left stick moves the focus to the
// nearest button that way, A or LT presses, B, RT or Menu goes back as Esc does, LB and RB go over the tabs, the right
// stick scrolls.

import { useEffect, useRef, useState, type RefObject } from 'react';

/** The buttons of the standard layout of the Gamepad API (w3.org/TR/gamepad). */
export const PadButton = { A: 0, B: 1, X: 2, Y: 3, LB: 4, RB: 5, LT: 6, RT: 7, View: 8, Menu: 9, L3: 10, R3: 11, Up: 12, Down: 13, Left: 14, Right: 15 } as const;

/**
 * The pad the player used last: the one whose state changed latest (Gamepad.timestamp), one of the standard layout first
 * among equals. A virtual pad that never moves can stay connected beside the real one: on a Linux desktop with Steam the "Microsoft
 * X-Box 360 pad" of Steam (28de:11ff) came before a GameSir, and the first pad of the standard layout was
 * that silent one.
 */
export function activePad(): Gamepad | null {
  if (typeof navigator === 'undefined' || !navigator.getGamepads)
    return null;
  let best: Gamepad | null = null;
  for (const pad of Array.from(navigator.getGamepads())) {
    if (!pad || !pad.connected)
      continue;
    if (!best || pad.timestamp > best.timestamp
      || (pad.timestamp === best.timestamp && pad.mapping === 'standard' && best.mapping !== 'standard'))
      best = pad;
  }
  return best;
}

/**
 * A pad the browser has no layout for (Gamepad.mapping '') hands over its buttons and axes in the order of its own report.
 * The GameSir G7 Pro as a HID pad (3537:1022) has on Linux 15 buttons, A B C X Y Z LB RB LT RT Select Start Home L3 R3, and
 * the axes X Y Z Rz Gas Brake and a hat: read as the standard layout, its RT was Menu and its LT View. The
 * layouts that such pads come in, by their numbers of buttons and axes, as the engine page has them (web/page/main.js
 * PAD_LAYOUTS): a standard place for each button (-1: none), the axes of the sticks, those of the triggers (at rest at -1)
 * and those of the hat of the cross.
 */
const PAD_LAYOUTS = [
  // Linux, a HID pad of the layout of Android: buttons BTN_A to BTN_THUMBR, sticks on X Y and Z Rz, triggers Gas (RT) and Brake (LT).
  { buttons: 15, axes: 8, map: [0, 1, -1, 2, 3, -1, 4, 5, 6, 7, 8, 9, 16, 10, 11], sticks: [0, 1, 2, 3], triggers: [5, 4], hat: [6, 7] },
  // Linux, an Xbox 360 pad of the xpad driver that the browser does not know: A B X Y LB RB Back Start Guide L3 R3.
  { buttons: 11, axes: 8, map: [0, 1, 2, 3, 4, 5, 8, 9, 16, 10, 11], sticks: [0, 1, 3, 4], triggers: [2, 5], hat: [6, 7] },
];

/** The pad in the standard layout: a bit of each PadButton down, the left stick, and the right one (rx, ry). */
export function readPad(pad: Gamepad): { buttons: number; x: number; y: number; rx: number; ry: number } {
  const layout = pad.mapping === 'standard' ? undefined : PAD_LAYOUTS.find((l) => pad.buttons.length === l.buttons && pad.axes.length === l.axes);
  const axis = (i: number) => pad.axes[i] || 0;
  let buttons = 0;
  pad.buttons.forEach((button, i) => {
    const place = layout ? layout.map[i] : i;
    if (button && place >= 0 && place < 16 && (button.pressed || button.value > 0.5))
      buttons |= 1 << place;
  });
  if (layout) {
    // A trigger at rest is at -1; one that never moved may be at 0, half its way, which is not down.
    layout.triggers.forEach((i, t) => {
      if (axis(i) > 0.5)
        buttons |= 1 << (PadButton.LT + t);
    });
    const [hatX, hatY] = layout.hat;
    if (axis(hatY) < -0.5) buttons |= 1 << PadButton.Up;
    if (axis(hatY) > 0.5) buttons |= 1 << PadButton.Down;
    if (axis(hatX) < -0.5) buttons |= 1 << PadButton.Left;
    if (axis(hatX) > 0.5) buttons |= 1 << PadButton.Right;
  }
  // A pad of an unknown layout may have a trigger, at rest at an end, where the right stick would be: it does not scroll.
  const [stickX, stickY, rightX, rightY] = layout ? layout.sticks : [0, 1, 2, 3];
  const right = !!layout || pad.mapping === 'standard';
  return { buttons, x: axis(stickX), y: axis(stickY), rx: right ? axis(rightX) : 0, ry: right ? axis(rightY) : 0 };
}

/** The names of the buttons as the pad has them: a PlayStation pad has its own, every other one Xbox's. */
export type PadStyle = 'xbox' | 'playstation';

export function padStyle(pad: Gamepad | null): PadStyle {
  return pad && /054c|playstation|dualshock|dualsense/i.test(pad.id) ? 'playstation' : 'xbox';
}

/** The name of a pad without what the browser adds to it: "Xbox Wireless Controller (STANDARD GAMEPAD Vendor: ...)". */
export function padName(pad: Gamepad): string {
  const name = pad.id.replace(/\s*\((?:STANDARD GAMEPAD|Vendor:)[^)]*\)\s*/gi, ' ').replace(/^[0-9a-f]{4}-[0-9a-f]{4}-/i, '').trim();
  return name || pad.id;
}

/** The pad that is connected now, and again whenever one connects or goes away. */
export function useGamepad(): Gamepad | null {
  const [pad, setPad] = useState<Gamepad | null>(() => activePad());
  useEffect(() => {
    const update = () => setPad(activePad());
    window.addEventListener('gamepadconnected', update);
    window.addEventListener('gamepaddisconnected', update);
    // A browser names a pad only once a button of it was pressed on the page.
    const timer = window.setInterval(update, 1000);
    return () => {
      window.removeEventListener('gamepadconnected', update);
      window.removeEventListener('gamepaddisconnected', update);
      window.clearInterval(timer);
    };
  }, []);
  return pad;
}

const FOCUSABLE = 'button:not([disabled]), [role=button]:not([aria-disabled=true]), a[href], input:not([disabled]):not([type=hidden]), select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';
/**
 * What opens over a page and has the pad while it is open, the last one in the page first: the lists of the pickers
 * (Pickers.tsx, GamePicker.tsx), the windows over the page (.overlay, the dialogs), the screen of the start of a match.
 */
const LAYERS = '.picker-panel, .game-picker-panel, .overlay, [role="dialog"], [aria-modal="true"], .loading';
/** The fields that take what is typed: the pad gives them the focus, and the keyboard the words. */
const TYPED = /^(text|search|password|email|number|url|tel)$/;
const bit = (button: number) => 1 << button;

/** The pad moved the focus last: its ring shows, and a page that lost the focus gives it to its first button. */
let padUsed = false;
/**
 * Where the ring of the pad is: the focused button, or a field to type in that B took the focus out of, which keeps the
 * ring without a caret.
 */
let ringed: HTMLElement | null = null;

function dropRing() {
  padUsed = false;
  ringed = null;
  for (const element of document.querySelectorAll('.pad-focus'))
    element.classList.remove('pad-focus');
}

// A mouse that moves or clicks, or a key, takes the page back from the pad: the ring goes. Not the events that the pad
// itself sends (Esc to a list, a click beside it), which the page did not get from a person.
if (typeof window !== 'undefined') {
  window.addEventListener('mousemove', (event) => { if (padUsed && event.isTrusted && (event.movementX || event.movementY)) dropRing(); });
  window.addEventListener('mousedown', (event) => { if (padUsed && event.isTrusted) dropRing(); });
  window.addEventListener('keydown', (event) => { if (padUsed && event.isTrusted) dropRing(); });
}

function shown(element: Element): element is HTMLElement {
  if (!(element instanceof HTMLElement) || !element.getClientRects().length || element.closest('[inert], [aria-hidden="true"]'))
    return false;
  const style = getComputedStyle(element);
  return style.visibility !== 'hidden' && style.opacity !== '0';
}

/** The buttons and fields inside the scope that the pad can go to, in the order of the page. */
function focusables(scope: HTMLElement): HTMLElement[] {
  return Array.from(scope.querySelectorAll(FOCUSABLE)).filter(shown);
}

/** Where the pad goes: the last layer open over the page, else the root. A layer with nothing to go to keeps the pad. */
function scopeOf(root: HTMLElement): HTMLElement {
  const layers = Array.from(document.querySelectorAll(LAYERS)).filter(shown);
  return layers.length ? layers[layers.length - 1] : root;
}

function typed(element: Element | null): element is HTMLInputElement | HTMLTextAreaElement {
  return element instanceof HTMLTextAreaElement || (element instanceof HTMLInputElement && TYPED.test(element.type));
}

/** The ring on the element, where the focus is already. */
function setRing(element: HTMLElement) {
  for (const old of document.querySelectorAll('.pad-focus'))
    old.classList.remove('pad-focus');
  ringed = element;
  element.classList.add('pad-focus');
  element.scrollIntoView({ block: 'nearest', inline: 'nearest' });
}

function setFocus(element: HTMLElement) {
  element.focus({ preventScroll: true });
  setRing(element);
}

/** The button a page or a layer starts on: its chosen one, then its main one, then its first. */
function defaultOf(scope: HTMLElement): HTMLElement | null {
  const list = focusables(scope);
  return list.find((element) => element.matches('[data-pad-default]'))
    ?? list.find((element) => element.matches('[aria-selected="true"], [aria-checked="true"][role="radio"]') && scope.matches(LAYERS))
    ?? list.find((element) => element.matches('.btn.primary'))
    ?? list[0] ?? null;
}

/**
 * The nearest button or field that way (dx, dy one of -1, 0, 1) from the focused one, by their boxes on the screen: the
 * one past the edge of the focused box that way with the smallest gap, where a box aside counts its offset aside three
 * times. Nothing that way: the focus stays.
 */
function nearest(scope: HTMLElement, from: HTMLElement, dx: number, dy: number): HTMLElement | null {
  const a = from.getBoundingClientRect();
  const middle = (low: number, high: number) => (low + high) / 2;
  let best: HTMLElement | null = null;
  let bestScore = Infinity;
  for (const element of focusables(scope)) {
    if (element === from || element.contains(from) || from.contains(element))
      continue;
    const b = element.getBoundingClientRect();
    let along: number;
    let aside: number;
    if (dx !== 0) {
      const ahead = dx > 0 ? b.right > a.right + 1 && middle(b.left, b.right) > middle(a.left, a.right) + 1
        : b.left < a.left - 1 && middle(b.left, b.right) < middle(a.left, a.right) - 1;
      if (!ahead)
        continue;
      along = Math.max(0, dx > 0 ? b.left - a.right : a.left - b.right);
      aside = Math.max(0, b.top - a.bottom, a.top - b.bottom);
    } else {
      const ahead = dy > 0 ? b.bottom > a.bottom + 1 && middle(b.top, b.bottom) > middle(a.top, a.bottom) + 1
        : b.top < a.top - 1 && middle(b.top, b.bottom) < middle(a.top, a.bottom) - 1;
      if (!ahead)
        continue;
      along = Math.max(0, dy > 0 ? b.top - a.bottom : a.top - b.bottom);
      aside = Math.max(0, b.left - a.right, a.left - b.right);
    }
    // Between two as near, the one whose middle is nearer the focused one's.
    const centre = Math.hypot(middle(b.left, b.right) - middle(a.left, a.right), middle(b.top, b.bottom) - middle(a.top, a.bottom));
    const score = along + 3 * aside + centre / 1000;
    if (score < bestScore) {
      best = element;
      bestScore = score;
    }
  }
  return best;
}

const valueSetter = (element: HTMLInputElement | HTMLSelectElement) =>
  Object.getOwnPropertyDescriptor(Object.getPrototypeOf(element), 'value')?.set;

/** A value of a field set as a person sets it, so that React hears it (its onChange). */
function setValue(element: HTMLInputElement | HTMLSelectElement, value: string) {
  valueSetter(element)?.call(element, value);
  element.dispatchEvent(new Event('input', { bubbles: true }));
  element.dispatchEvent(new Event('change', { bubbles: true }));
}

/** A slider by a step, a list of a select by an option (wrap: from the last to the first). FALSE: neither. */
function adjust(element: HTMLElement, by: number, wrap = false): boolean {
  if (element instanceof HTMLInputElement && element.type === 'range') {
    const min = Number(element.min || 0);
    const max = Number(element.max || 100);
    const step = element.step && element.step !== 'any' ? Number(element.step) : (max - min) / 20;
    const value = Math.min(max, Math.max(min, Number(element.value) + by * step));
    if (String(value) !== element.value)
      setValue(element, String(value));
    return true;
  }
  if (element instanceof HTMLSelectElement) {
    const options = Array.from(element.options).filter((option) => !option.disabled);
    if (!options.length)
      return true;
    const at = options.findIndex((option) => option.selected);
    let next = at + by;
    next = wrap ? (next + options.length) % options.length : Math.min(options.length - 1, Math.max(0, next));
    if (next !== at)
      setValue(element, options[next].value);
    return true;
  }
  return false;
}

/** A: what a click does, a field to type in takes the focus, a select goes to its next option. */
function activate(element: HTMLElement) {
  if (adjust(element, 1, true))
    return;
  if (typed(element)) {
    element.focus();
    return;
  }
  element.click();
}

/** Esc to the focused one, as a key would be. TRUE: something took it (preventDefault). */
function escape(target: Element): boolean {
  const event = new KeyboardEvent('keydown', { key: 'Escape', code: 'Escape', bubbles: true, cancelable: true });
  target.dispatchEvent(event);
  return event.defaultPrevented;
}

/** The way back that a page or a layer marks (data-pad-back), as its Cancel. */
function clickBack(scope: HTMLElement): boolean {
  const button = focusables(scope).find((element) => element.matches('[data-pad-back]'));
  button?.click();
  return !!button;
}

/** A layer closes: by Esc, as its lists and windows do; a list that Esc does not close, by a click beside it. */
function closeLayer(scope: HTMLElement, focused: HTMLElement | null) {
  if (escape(focused ?? scope))
    return;
  if (scope.matches('.picker-panel, .game-picker-panel')) {
    document.body.dispatchEvent(new MouseEvent('mousedown', { bubbles: true }));
    return;
  }
  clickBack(scope);
}

/** The box that scrolls what is focused, or the page. */
function scrollBox(from: HTMLElement): Element {
  for (let element: HTMLElement | null = from; element; element = element.parentElement) {
    const style = getComputedStyle(element);
    const scrolls = (overflow: string) => overflow === 'auto' || overflow === 'scroll';
    if ((scrolls(style.overflowY) && element.scrollHeight > element.clientHeight + 1) || (scrolls(style.overflowX) && element.scrollWidth > element.clientWidth + 1))
      return element;
  }
  return document.scrollingElement ?? document.documentElement;
}

/** LB and RB: the tab before or after the chosen one in the last group of tabs on the page (data-pad-tabs). */
function switchTab(scope: HTMLElement, by: number) {
  const groups = Array.from(scope.querySelectorAll('[data-pad-tabs]')).filter(shown);
  const group = groups[groups.length - 1] as HTMLElement | undefined;
  if (!group)
    return;
  const tabs = focusables(group);
  const at = tabs.findIndex((tab) => tab.matches('.active, [aria-current="page"], [aria-current="true"], [aria-selected="true"]'));
  const next = tabs[((at < 0 ? 0 : at + by) + tabs.length) % tabs.length];
  if (!next)
    return;
  next.click();
  setFocus(next);
}

const DIRECTIONS: [number, number, number][] = [[PadButton.Up, 0, -1], [PadButton.Down, 0, 1], [PadButton.Left, -1, 0], [PadButton.Right, 1, 0]];
const MOVES = DIRECTIONS.reduce((all, [button]) => all | bit(button), 0);
const SCROLL_DEAD_ZONE = 0.25;
const SCROLL_SPEED = 1600; // pixels a second with the right stick all the way over

/**
 * While active, the pad has the page inside the root, or the last layer open over it (a list, a window): the cross or
 * the left stick moves the focus to the nearest button that way (a slider and a select take left and right), A or LT
 * presses the focused one, the right stick scrolls, LB and RB go over the tabs (data-pad-tabs, with tabs). B, RT or Menu
 * closes the layer as Esc does, takes the focus out of a field to type in, or calls back. A button held when it starts
 * does nothing until it comes up: the Menu that opened the page does not close it. A page that lost the focus, as when a
 * press took the player to another page, gives it to its first button while the pad is in use, or back to the button
 * that opened a layer that closed.
 */
export function usePadNavigation(active: boolean, root: RefObject<HTMLElement | null>, back: () => void, options: { tabs?: boolean } = {}) {
  const backRef = useRef(back);
  backRef.current = back;
  const tabs = !!options.tabs;
  useEffect(() => {
    if (!active)
      return;
    let frame = 0;
    let previous = -1;
    let repeatAt = 0;
    let last = performance.now();
    let keepAt = 0;
    let lastScope: HTMLElement | null = null;
    let pressedLast: HTMLElement | null = null;
    let pressedAt = 0;
    let opener: HTMLElement | null = null;
    const loop = () => {
      frame = requestAnimationFrame(loop);
      const now = performance.now();
      const seconds = Math.min(0.1, (now - last) / 1000);
      last = now;
      const pad = activePad();
      const element = root.current;
      if (!pad || !element)
        return;
      const read = readPad(pad);
      let buttons = read.buttons;
      // The triggers are the buttons of the mouse in the match: LT presses as A, RT goes back as B.
      if (buttons & bit(PadButton.LT)) buttons |= bit(PadButton.A);
      if (buttons & bit(PadButton.RT)) buttons |= bit(PadButton.B);
      // The left stick as the cross.
      if (read.y < -0.6) buttons |= bit(PadButton.Up);
      if (read.y > 0.6) buttons |= bit(PadButton.Down);
      if (read.x < -0.6) buttons |= bit(PadButton.Left);
      if (read.x > 0.6) buttons |= bit(PadButton.Right);
      if (previous < 0) {
        previous = buttons;
        return;
      }
      const pressed = buttons & ~previous;
      previous = buttons;

      const scope = scopeOf(element);
      // A layer that a press opened remembers the button that opened it.
      if (scope !== lastScope) {
        if (scope !== element && pressedLast && now - pressedAt < 1000)
          opener = pressedLast;
        lastScope = scope;
      }
      const inScope = (candidate: Element | null): candidate is HTMLElement =>
        candidate instanceof HTMLElement && candidate !== scope && candidate.isConnected && scope.contains(candidate) && shown(candidate);
      const current = document.activeElement;
      let focused = inScope(current) ? current : inScope(ringed) ? ringed : null;

      const amount = Math.hypot(read.rx, read.ry);
      if (amount > SCROLL_DEAD_ZONE) {
        padUsed = true;
        const speed = SCROLL_SPEED * ((amount - SCROLL_DEAD_ZONE) / (1 - SCROLL_DEAD_ZONE)) ** 2 / amount;
        scrollBox(focused ?? scope).scrollBy({ left: read.rx * speed * seconds, top: read.ry * speed * seconds });
      }
      if (pressed)
        padUsed = true;
      // The page moved the focus itself, as a list that closed gives it back to its button: the ring goes with it.
      if (padUsed && focused && !focused.classList.contains('pad-focus'))
        setRing(focused);
      // The focus went with the page that a press left, or with a layer that closed: the button that opened the layer,
      // else the page's first one.
      if (padUsed && !focused && now >= keepAt) {
        keepAt = now + 200;
        const next = opener && opener.isConnected && scope.contains(opener) && shown(opener) ? opener : defaultOf(scope);
        opener = null;
        if (next) {
          setFocus(next);
          focused = next;
        }
        if (pressed & (MOVES | bit(PadButton.A)))
          return;
      }

      const move = (dx: number, dy: number) => {
        if (!focused) {
          const start = defaultOf(scope);
          if (start)
            setFocus(start);
          return;
        }
        if (dx !== 0 && adjust(focused, dx))
          return;
        const next = nearest(scope, focused, dx, dy);
        if (next)
          setFocus(next);
      };
      const step = DIRECTIONS.find(([button]) => pressed & bit(button));
      const held = DIRECTIONS.find(([button]) => buttons & bit(button));
      if (step) {
        move(step[1], step[2]);
        repeatAt = now + 400;
      } else if (held && now >= repeatAt) {
        move(held[1], held[2]);
        repeatAt = now + 130;
      }

      if (pressed & bit(PadButton.A) && focused) {
        pressedLast = focused;
        pressedAt = now;
        activate(focused);
      }
      if (pressed & (bit(PadButton.B) | bit(PadButton.Menu))) {
        if (scope !== element) {
          // A layer with nothing to press, as the screen of a start, is not closed by the pad.
          if (focusables(scope).length)
            closeLayer(scope, focused);
        } else if (typed(focused) && document.activeElement === focused) {
          if (!escape(focused))
            focused.blur();
        } else
          backRef.current();
      }
      if (tabs && pressed & (bit(PadButton.LB) | bit(PadButton.RB)))
        switchTab(scope, pressed & bit(PadButton.LB) ? -1 : 1);
    };
    frame = requestAnimationFrame(loop);
    return () => cancelAnimationFrame(frame);
  }, [active, root, tabs]);
}

/**
 * The way back of the pages of the lobby, for B with no layer open: Esc, as a key gives it (the settings go back to the
 * games, Shell.tsx), else the Cancel that the page marks (data-pad-back).
 */
export function lobbyBack(root: HTMLElement | null) {
  if (!root)
    return;
  const focused = document.activeElement;
  if (escape(focused instanceof HTMLElement && root.contains(focused) ? focused : root))
    return;
  clickBack(root);
}
