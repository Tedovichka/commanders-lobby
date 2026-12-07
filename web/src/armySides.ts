// The armies of a game in the columns of their sides, for the choice of an army (ui/Pickers, ArmyPicker): Zero Hour's
// in USA, China and GLA by their keys, a mod's by the first word of the names it gives them. The tests load it as it is
// (web/tests, node --test).
import { Army, type GameInfo } from './contracts';
import { armiesOf, armyName, hasZeroHourArmies, t } from './text';

export interface ArmyColumn {
  /** usa, china or gla, or the first word of a mod's names in small letters ("russia"). */
  key: string;
  /** The name of the side over its column. */
  label: string;
  /** The color of the side: blue, red and green for USA, China and GLA, as their campaigns have them; others of the
   *  game's colors for a mod's own. */
  color: string;
  /** The armies of the side, each with its name in the column: without the side ("Tank", "Rocket General"). */
  armies: { army: Army; name: string }[];
}

/** The sides of Zero Hour, in the order of their columns, with their keys of the table and their colors. */
const KNOWN: { key: string; text: string; color: string }[] = [
  { key: 'usa', text: 'Army.Usa', color: '#4368FE' },
  { key: 'china', text: 'Army.China', color: '#FF0000' },
  // Green, the color of the GLA in its campaign (yellow before, the first color of the players).
  { key: 'gla', text: 'Army.Gla', color: '#3ED12E' },
];

/** The colors of a mod's other sides, in turn: the game's colors but blue, red and green. */
const OTHER_COLORS = ['#FFA019', '#DDE20D', '#32D7E6', '#9600C8', '#FF96FF'];

/** The first word of a mod's name of an army without a colon after it, and the rest: "America: Alliance" is America, Alliance. */
function split(name: string): { word: string; rest: string } {
  const match = /^([^\s:]+):?\s+(\S.*)$/.exec(name.trim());
  return match ? { word: match[1], rest: match[2] } : { word: name.trim(), rest: name.trim() };
}

/**
 * The armies of a game but Random in the columns of their sides. Zero Hour's are in USA, China and GLA by their keys;
 * a mod's by the first word of the names it gives them ("China Tank General", "Russia Rocket General"): a word that two
 * armies or more begin with is a side, and so are USA, China and GLA once there is a side. USA, China and GLA come
 * first, then the mod's other sides as it lists them; the armies of no side are the rest, as the game lists them.
 */
export function armySides(game: GameInfo | null): { columns: ArmyColumn[]; rest: Army[] } {
  const zeroHour = hasZeroHourArmies(game);
  const armies = armiesOf(game).filter((army) => army !== Army.Random);
  const found = new Map<string, { label: string; armies: { army: Army; name: string }[] }>();
  const sideOf = new Map<Army, string>();
  for (const army of armies) {
    const name = armyName(army, game);
    let key: string;
    let label: string;
    let inSide: string;
    if (zeroHour) {
      const enumKey = ((Object.keys(Army) as (keyof typeof Army)[]).find((k) => Army[k] === army) ?? '').toLowerCase();
      key = KNOWN.find((side) => enumKey.startsWith(side.key))?.key ?? '';
      label = '';
      inSide = name.split(' · ').pop() ?? name;
    } else {
      const { word, rest } = split(name);
      key = word.toLowerCase();
      label = word;
      inSide = rest;
    }
    if (key.length === 0)
      continue;
    sideOf.set(army, key);
    const side = found.get(key) ?? { label, armies: [] };
    side.armies.push({ army, name: inSide });
    found.set(key, side);
  }
  const big = [...found.values()].some((side) => side.armies.length >= 2);
  const isColumn = (key: string) => big && ((found.get(key)?.armies.length ?? 0) >= 2 || KNOWN.some((side) => side.key === key));
  const keys = [...KNOWN.map((side) => side.key).filter((key) => found.has(key)), ...[...found.keys()].filter((key) => !KNOWN.some((side) => side.key === key))]
    .filter(isColumn);
  let other = 0;
  const columns = keys.map((key): ArmyColumn => {
    const known = KNOWN.find((side) => side.key === key);
    const side = found.get(key)!;
    return {
      key,
      label: known ? t(known.text) : side.label,
      color: known ? known.color : OTHER_COLORS[other++ % OTHER_COLORS.length],
      armies: side.armies,
    };
  });
  const inColumns = new Set(keys);
  return { columns, rest: armies.filter((army) => !inColumns.has(sideOf.get(army) ?? '')) };
}
