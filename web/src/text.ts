// The texts of the lobby: English in strings.ts, the other languages in i18n/<code>.json by the same keys, where a
// key a language lacks shows in English. The language is the one chosen in the settings or on the site, which share
// it (localStorage "commanders.language"), else the first of the browser's that there is, else English.
import { strings } from './strings';
import { Army, BotDifficulty, type GameInfo, type RoomSettings, UNLIMITED_CASH, VISION_ALL, VISION_NORMAL } from './contracts';

export interface Language { code: string; name: string; flag: string; rtl?: boolean }

/** The languages, each by its own name and the flag of the site's /flags that the site's picker shows it with. */
export const LANGUAGES: Language[] = [
  { code: 'en', name: 'English', flag: 'gb' },
  { code: 'uk', name: 'Українська', flag: 'ua' },
  { code: 'ru', name: 'Русский', flag: 'ru' },
  { code: 'es', name: 'Español', flag: 'es' },
  { code: 'pt-BR', name: 'Português (Brasil)', flag: 'br' },
  { code: 'de', name: 'Deutsch', flag: 'de' },
  { code: 'fr', name: 'Français', flag: 'fr' },
  { code: 'pl', name: 'Polski', flag: 'pl' },
  { code: 'tr', name: 'Türkçe', flag: 'tr' },
  { code: 'ar', name: 'العربية', flag: 'arab', rtl: true },
  { code: 'zh-Hans', name: '简体中文', flag: 'cn' },
];

type Table = Record<string, string>;
// Each language a chunk of its own, loaded when it is chosen.
const LOADERS: Record<string, () => Promise<{ default: Table }>> = {
  ru: () => import('./i18n/ru.json'),
  uk: () => import('./i18n/uk.json'),
  es: () => import('./i18n/es.json'),
  'pt-BR': () => import('./i18n/pt-BR.json'),
  de: () => import('./i18n/de.json'),
  fr: () => import('./i18n/fr.json'),
  pl: () => import('./i18n/pl.json'),
  tr: () => import('./i18n/tr.json'),
  ar: () => import('./i18n/ar.json'),
  'zh-Hans': () => import('./i18n/zh-Hans.json'),
};

const LANGUAGE_KEY = 'commanders.language';
let language = 'en';
let table: Table = {};
const listeners = new Set<() => void>();

/** The language shown, for useSyncExternalStore: the pages draw again when it changes. */
export const languageStore = {
  get: (): string => language,
  subscribe(listener: () => void): () => void {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },
};

/** The language kept by the settings or the site, else the first of the browser's that there is, else English. */
export function chooseLanguage(): string {
  let kept: string | null = null;
  try {
    kept = window.localStorage.getItem(LANGUAGE_KEY);
  } catch {
    // no storage: the browser's language
  }
  if (kept && LANGUAGES.some((l) => l.code === kept))
    return kept;
  const wanted = navigator.languages?.length ? navigator.languages : [navigator.language || 'en'];
  for (const w of wanted.map((x) => x.toLowerCase())) {
    if (w.startsWith('zh'))
      return 'zh-Hans';
    if (w === 'pt' || w.startsWith('pt-'))
      return 'pt-BR';
    const found = LANGUAGES.find((l) => w === l.code.toLowerCase() || w.startsWith(l.code.toLowerCase() + '-'));
    if (found)
      return found.code;
  }
  return 'en';
}

/** Shows the lobby in a language, once its texts are loaded; keep: the choice of the player, kept for the next visit. */
export async function setLanguage(code: string, keep = true): Promise<void> {
  const known = LANGUAGES.find((l) => l.code === code) ?? LANGUAGES[0];
  const next = known.code === 'en' ? {} : (await LOADERS[known.code]()).default;
  language = known.code;
  table = next;
  document.documentElement.lang = known.code;
  document.documentElement.dir = known.rtl ? 'rtl' : 'ltr';
  if (keep) {
    try {
      window.localStorage.setItem(LANGUAGE_KEY, known.code);
    } catch {
      // not kept: this visit only
    }
  }
  listeners.forEach((listener) => listener());
}

/** The locale of numbers and names: Arabic with the digits of the game, 0 to 9. */
export function locale(): string {
  return language === 'ar' ? 'ar-u-nu-latn' : language;
}

/** A number with one decimal, by the decimal sign of the language shown (1.5, 1,5), without groups of digits. */
export function decimal(value: number): string {
  return value.toLocaleString(locale(), { minimumFractionDigits: 1, maximumFractionDigits: 1, useGrouping: false });
}

export function t(key: string): string {
  return table[key] ?? strings[key] ?? key;
}

/** A text with {0}, {1}… as Loc.F of the desktop client; a format after a colon ({0:0}) rounds a number. */
export function f(key: string, ...values: (string | number)[]): string {
  return fill(t(key), values);
}

/** A text of the English table with its values, for what goes to the server and the other players in English. */
export function english(key: string, ...values: (string | number)[]): string {
  return fill(strings[key] ?? key, values);
}

function fill(text: string, values: (string | number)[]): string {
  return text.replace(/\{(\d+)(?::[^}]*)?\}/g, (all, index: string) => {
    const value = values[Number(index)];
    if (value === undefined)
      return all;
    return typeof value === 'number' && all.includes(':') ? String(Math.round(value)) : String(value);
  });
}

// What the check of a browser finds, which goes to the other players in English (checks.ts) and shows in the
// language of each.
const CHECKS = ['Room.CheckNotUp', 'Room.CheckOtherData', 'Room.CheckNoDraw', 'Room.CheckBlocked', 'Room.CheckNoReason', 'Room.CheckNoAnswer'];

/** The problems of a browser's check, in English joined by "; ", in the language shown; what is not of them as it is. */
export function problemText(text: string): string {
  return outerParts(text).map((part) => {
    for (const key of CHECKS) {
      const values = valuesIn(strings[key], part);
      if (values)
        return fill(t(key), values.map(problemText));
    }
    return part;
  }).join('; ');
}

/** The parts of a text between "; ", outside brackets: the problems of the engine in a check's brackets stay in it. */
function outerParts(text: string): string[] {
  const parts: string[] = [];
  let depth = 0;
  let start = 0;
  for (let i = 0; i < text.length; i++) {
    if (text[i] === '(')
      depth++;
    else if (text[i] === ')')
      depth = Math.max(0, depth - 1);
    else if (depth === 0 && text.startsWith('; ', i)) {
      parts.push(text.slice(start, i));
      start = i + 2;
      i++;
    }
  }
  parts.push(text.slice(start));
  return parts;
}

/**
 * A counted text: its forms by "|". English gives one and many ("{0} room|{0} rooms"); a language with more forms names
 * each by its plural category, as Intl.PluralRules gives them ("one:{0} room|few:{0} rooms|many:{0} rooms|other:…").
 */
export function count(key: string, n: number): string {
  const forms = t(key).split('|');
  let form = n === 1 ? forms[0] : forms[forms.length - 1];
  if (forms.every((x) => /^(zero|one|two|few|many|other):/.test(x))) {
    const byCategory = new Map(forms.map((x) => [x.slice(0, x.indexOf(':')), x.slice(x.indexOf(':') + 1)] as const));
    form = byCategory.get(new Intl.PluralRules(locale()).select(n)) ?? byCategory.get('other') ?? form.slice(form.indexOf(':') + 1);
  }
  return form.replace('{0}', String(n));
}

export const armies: Army[] = Object.values(Army);

/** The armies of a game to choose from, Random first: its own, or those of Zero Hour for a game the page does not know. */
export function armiesOf(game: GameInfo | null): Army[] {
  return game?.armies.length ? [Army.Random, ...game.armies.map((a) => a.template as Army)] : armies;
}

/** The key of a template of an army of Zero Hour in Army (Usa, ChinaTank…), or null for another. */
function armyKey(army: Army): keyof typeof Army | null {
  return (Object.keys(Army) as (keyof typeof Army)[]).find((key) => Army[key] === army) ?? null;
}

/** Whether an army of a game is Zero Hour's as the lobby names it in English (its ZeroHourArmies), not a mod's own. */
function zeroHourArmy(army: { template: number; name: string }): boolean {
  const key = armyKey(army.template as Army);
  return key !== null && army.name === strings['Army.' + key];
}

/** Whether the armies of a game are Zero Hour's (the Community Patch, 1.04), and not those of a mod of its own. */
export function hasZeroHourArmies(game: GameInfo | null | undefined): boolean {
  return !game?.armies.length || game.armies.every(zeroHourArmy);
}

/**
 * The name of an army in the language shown: Zero Hour's from the table, which the lobby's English names of them are,
 * and a mod's as the mod names it.
 */
export function armyName(army: Army, game?: GameInfo | null): string {
  if (army === Army.Random)
    return t('Common.Random');
  const own = game?.armies.find((a) => a.template === army);
  if (own && !zeroHourArmy(own))
    return own.name;
  const key = armyKey(army);
  return key ? t('Army.' + key) : own?.name ?? String(army);
}

export const colorHex = [
  '#DDE20D', '#FF0000', '#4368FE', '#3ED12E', '#FFA019', '#32D7E6', '#9600C8', '#FF96FF',
  '#F0F0F0', '#8C8C8C', '#8B5A2B', '#8B0000', '#23308C', '#1E7B1E', '#808000', '#008B8B',
  '#B4FF3C', '#FF00C8', '#B4A0FF', '#FFC896', '#FF6F61', '#98FFB4', '#C8F0FF', '#3C1E78',
  '#C8506E', '#C8AA6E', '#B48C1E', '#00A86B', '#8E4585', '#5A6E2D', '#4682B4', '#2D2D2D',
];

/**
 * The colors of a game's players by their place, which the slot's color is: a mod's own list with the engine's after it
 * (GameInfo.playerColors), else Zero Hour's. The game takes a player's color by its place in its own list, so a mod's room
 * shows the mod's.
 */
export function paletteOf(game?: GameInfo | null): string[] {
  return game?.playerColors?.length ? game.playerColors.map((c) => c.hex) : colorHex;
}

export function colorOf(color: number, game?: GameInfo | null): string {
  const palette = paletteOf(game);
  return color >= 0 && color < palette.length ? palette[color] : '#4A5563';
}

/** The name of a color: a mod's own as the mod names it, the others as Zero Hour's of the same place, in the language shown. */
export function colorName(color: number, game?: GameInfo | null): string {
  if (color < 0)
    return t('Common.Random');
  return game?.playerColors?.[color]?.name || t('Color.' + color);
}

export function botName(bot: BotDifficulty): string {
  return bot === BotDifficulty.Easy ? t('Bot.Easy') : bot === BotDifficulty.Medium ? t('Bot.Medium') : t('Bot.Hard');
}

/** GameText.Number: groups of three digits by a no-break space. */
export function number(value: number): string {
  return Math.round(value).toString().replace(/\B(?=(\d{3})+(?!\d))/g, ' ');
}

export function spectatorsText(settings: RoomSettings): string {
  return !settings.allowSpectators ? t('Common.SpectatorsOff') : settings.spectatorDelay ? t('Common.SpectatorsLate') : t('Common.SpectatorsLive');
}

export const cashOptions = [5000, 10000, 20000, 50000, 250000, UNLIMITED_CASH];

/** The starting cash as the settings show it, short to fit their buttons: 5K, 250K; money that never runs out is ∞. */
export function cashText(cash: number): string {
  if (cash === UNLIMITED_CASH)
    return '∞';
  return cash >= 1000 && cash % 1000 === 0 ? `${cash / 1000}K` : number(cash);
}

/** Starting cash in the order the settings show it, the unlimited last. */
export function cashOrder(a: number, b: number): number {
  return (a === UNLIMITED_CASH ? Infinity : a) - (b === UNLIMITED_CASH ? Infinity : b);
}

/** The choices of the fog of war of a room, as the settings show them. */
export function visionOptions(): { value: number; label: string }[] {
  return [
    { value: VISION_NORMAL, label: t('Room.VisionNormal') },
    { value: VISION_ALL, label: t('Room.VisionAll') },
  ];
}

export function visionText(vision: number | undefined): string {
  return vision === VISION_ALL ? t('Room.VisionAll') : t('Room.VisionNormal');
}

/**
 * The text of an error of the lobby by its code, in the language shown, or the message it came with. A text with values
 * ({0}…) takes them from the server's message, which is its English with the values in: a message that does not match
 * that English shows as it came.
 */
export function errorText(code: string, message: string): string {
  const key = 'Error.' + code;
  if (strings[key] === undefined)
    return message || code;
  if (!/\{\d+\}/.test(strings[key]))
    return t(key);
  for (const wording of Object.keys(strings).filter((k) => k === key || k.startsWith(key + '.'))) {
    const values = message ? valuesIn(strings[wording], message) : null;
    // The problems of a player who cannot play are those of the check of his browser, in English.
    if (values)
      return fill(t(wording), code === 'cannot_play' ? values.map(problemText) : values);
  }
  return message || code;
}

/** The values of a text made from a template with {0}…, by the number of each, or null when the text is not of it. */
export function valuesIn(template: string, text: string): string[] | null {
  const parts = template.split(/(\{\d+\})/);
  const pattern = parts.map((part) => (/^\{\d+\}$/.test(part) ? '(.+?)' : part.replace(/[.*+?^${}()|[\]\\]/g, '\\$&'))).join('');
  const match = new RegExp('^' + pattern + '$', 's').exec(text);
  if (!match)
    return null;
  const values: string[] = [];
  parts.filter((part) => /^\{\d+\}$/.test(part)).forEach((part, i) => { values[Number(part.slice(1, -1))] = match[i + 1]; });
  return values;
}
