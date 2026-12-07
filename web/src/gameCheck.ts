// The check of the folder of the game that the player picks, before the engine gets it: the archives of
// Zero Hour 1.04 (gameFiles.json, made by tools/game-manifest.py) must all be there. Those that the game
// server depends on must be the same as its own, size and hash: the INI data, whose checksum the server
// checks and whose templates name the objects it sends, and the maps, the ground the client draws them on.
// The others only draw or sound the game (textures, models, terrain, shaders, sounds, the windows of the
// interface, and gensec, the copy protection of the discs, which the engine does not read): releases and
// tools of the community change them, and whatever copy is there is used as it is. Other archives
// in the folders of the games, as mods are, could change the data of the game and stay out. So does
// everything else of the folder but the loose data of each game under Data/: the program and its libraries,
// d3d8.dll of GenTool and other tools, loose INI files and maps (the maps of a match come from the lobby), and
// the movies of Data/Movies, 320 MB that the engine in the browser does not play (it has no Bink): kept in the
// browser, they made the game larger than the 2 GB that some browsers give a site. The hash of an
// archive is the SHA-256 of the SHA-256 of each 16 MiB of it, as the browser hashes them natively; a hash
// once found is kept for the same file, size and date.
import manifest from './gameFiles.json';
import { f, t } from './text';

const PIECE = 16 * 1024 * 1024;
const LANGUAGES = ['arabic', 'brazilian', 'chinese', 'french', 'german', 'italian', 'korean', 'polish', 'russian', 'spanish', 'english'];

interface Reference { size: number; hash: string; optional?: boolean }
type References = Record<string, Reference>;

/** The archives that must be the same as those of the game servers. */
const SAME_AS_SERVERS = new Set(['ini.big', 'inizh.big', 'patchini.big', 'maps.big', 'mapszh.big']);
/** The archives that the engine does not read: the copy protection of the discs. */
const NOT_NEEDED = new Set(['gensec.big', 'genseczh.big']);
/**
 * The archives that the copy of the game in the browser leaves out: the music, 185 MB of the 2.2 GB, so that the copy
 * fits the 2 GB that browsers like Brave give a site. A game that starts from the copy plays without music; from the
 * folder it has it.
 */
export const NOT_KEPT = ['music.big', 'musiczh.big'];

export const expectedDataChecksum: string = manifest.dataChecksum;

/** A file of the folder that the player picked, with its path in it, without the name of the folder. */
export interface FolderEntry { path: string; file: File }

/** The entries of a folder that an input of a folder gave: their paths start with the name of the folder. */
export const inputEntries = (files: File[]): FolderEntry[] =>
  files.map((file) => ({ file, path: file.webkitRelativePath.split('/').slice(1).join('/') }));

export interface CheckProgress { file: string; index: number; count: number; bytes: number; totalBytes: number }

export interface CheckResult {
  /** Why the folder cannot be used, one line for each archive or reason. Empty when it can. */
  problems: string[];
  /** Archives in the folders of the games that are not of the game: they stay out. */
  leftOut: string[];
  /** Archives of a language without a reference, used without their hash checked. */
  unchecked: string[];
  /** The files that the engine gets. */
  files: FolderEntry[];
}

const baseName = (path: string) => path.slice(path.lastIndexOf('/') + 1);
const dirOf = (path: string) => path.slice(0, path.lastIndexOf('/') + 1);
const megabytes = (bytes: number) => f('Common.Megabytes', (bytes / 1048576).toFixed(1));
const exactBytes = (bytes: number) => f('GameCheck.Bytes', bytes.toString().replace(/\B(?=(\d{3})+(?!\d))/g, '\u00A0'));
/** Two sizes that the reader tells apart: in megabytes, or in bytes when those are the same. */
const sizes = (found: number, wanted: number) =>
  megabytes(found) !== megabytes(wanted) ? f('GameCheck.InsteadOf', megabytes(found), megabytes(wanted)) : f('GameCheck.InsteadOf', exactBytes(found), exactBytes(wanted));
/** What the reader is told of an archive, or a line, of a game: those of the base game say so. */
const ofGame = (text: string, zh: boolean) => (zh ? text : f('GameCheck.BaseGame', text));

function cachedHash(file: File, path: string): string | null {
  try {
    return localStorage.getItem(`commanders.hash:${path}|${file.size}|${file.lastModified}`);
  } catch {
    return null;
  }
}

function keepHash(file: File, path: string, hash: string) {
  try {
    localStorage.setItem(`commanders.hash:${path}|${file.size}|${file.lastModified}`, hash);
  } catch {
    // No storage: the next visit hashes again.
  }
}

const hex = (bytes: ArrayBuffer) => Array.from(new Uint8Array(bytes), (b) => b.toString(16).padStart(2, '0')).join('');

async function pieceHash(file: File, progress: (bytes: number) => void): Promise<string> {
  const digests = new Uint8Array(Math.max(1, Math.ceil(file.size / PIECE)) * 32);
  let count = 0;
  for (let at = 0; at < file.size; at += PIECE) {
    const piece = await file.slice(at, Math.min(file.size, at + PIECE)).arrayBuffer();
    digests.set(new Uint8Array(await crypto.subtle.digest('SHA-256', piece)), count * 32);
    count += 1;
    progress(Math.min(file.size, at + PIECE));
  }
  return hex(await crypto.subtle.digest('SHA-256', digests.subarray(0, count * 32)));
}

/** The folder of each game as the engine page finds them: the shallowest INIZH.big, and INI.big beside W3D.big. */
function findRoots(paths: string[]): { zh: string | null; generals: string | null; language: string } {
  const lower = paths.map((p) => p.toLowerCase());
  const shallowest = (list: string[]) => list.sort((a, b) => a.split('/').length - b.split('/').length || a.length - b.length)[0];
  const zhIndex = shallowest(lower.filter((p) => baseName(p) === 'inizh.big'));
  const generalsIndex = shallowest(lower.filter((p) => baseName(p) === 'ini.big' && lower.includes(dirOf(p) + 'w3d.big')));
  const zh = zhIndex === undefined ? null : dirOf(zhIndex);
  const inZh = new Set(lower.filter((p) => zh !== null && dirOf(p) === zh).map(baseName));
  const language = LANGUAGES.find((l) => inZh.has(l + 'zh.big')) ?? 'english';
  return { zh, generals: generalsIndex === undefined ? null : dirOf(generalsIndex), language };
}

/** The archives of a language: those of English have references, those of the others only names. */
function languageArchive(name: string, language: string, zh: boolean): boolean {
  const n = name.toLowerCase();
  const l = language.toLowerCase();
  return zh
    ? [`${l}zh.big`, `audio${l}zh.big`, `speech${l}zh.big`, `w3d${l}zh.big`].includes(n)
    : [`${l}.big`, `audio${l}.big`, `speech${l}.big`].includes(n);
}

export async function checkGameFolder(picked: FolderEntry[], progress: (p: CheckProgress) => void): Promise<CheckResult> {
  const problems: string[] = [];
  const leftOut: string[] = [];
  const unchecked: string[] = [];
  const entries = picked;
  const roots = findRoots(entries.map((e) => e.path));
  if (roots.zh === null)
    problems.push(t('GameCheck.NoExpansion'));
  if (roots.generals === null)
    problems.push(t('GameCheck.NoBaseGame'));
  if (problems.length > 0)
    return { problems, leftOut, unchecked, files: [] };

  // The archives in the folder of each game: those of the game are checked, the others stay out.
  const toCheck: { entry: (typeof entries)[number]; reference: Reference | null; label: string }[] = [];
  const seen = new Set<string>();
  const english = roots.language === 'english';
  for (const [root, references, englishReferences, zh] of [
    [roots.zh!, manifest.zh as References, manifest.english.zh as References, true],
    [roots.generals!, manifest.generals as References, manifest.english.generals as References, false],
  ] as const) {
    const byName = new Map(Object.entries(references).map(([name, ref]) => [name.toLowerCase(), { name, ref }]));
    const byEnglish = new Map(Object.entries(englishReferences).map(([name, ref]) => [name.toLowerCase(), { name, ref }]));
    for (const entry of entries) {
      const path = entry.path.toLowerCase();
      if (dirOf(path) !== root || !path.endsWith('.big'))
        continue;
      const name = baseName(path);
      const label = ofGame(baseName(entry.path), zh);
      const known = byName.get(name) ?? (english ? byEnglish.get(name) : undefined);
      if (known) {
        toCheck.push({ entry, reference: known.ref, label });
        seen.add((zh ? 'zh:' : 'generals:') + name);
      } else if (languageArchive(name, roots.language, zh)) {
        toCheck.push({ entry, reference: null, label });
        unchecked.push(label);
      } else {
        leftOut.push(label);
      }
    }
    // What the game needs and the folder lacks.
    for (const [name, { ref }] of byName)
      if (!ref.optional && !NOT_NEEDED.has(name) && !seen.has((zh ? 'zh:' : 'generals:') + name))
        problems.push(f('GameCheck.Missing', ofGame(byName.get(name)!.name, zh)));
    if (english)
      for (const [name, { name: shown }] of byEnglish)
        if (!seen.has((zh ? 'zh:' : 'generals:') + name))
          problems.push(f('GameCheck.Missing', ofGame(shown, zh)));
  }

  // The hashes of the archives that must be the same as the servers', the largest last, with the bytes so far.
  const mustMatch = (path: string) => SAME_AS_SERVERS.has(baseName(path).toLowerCase());
  const totalBytes = toCheck.reduce((sum, c) => sum + (c.reference && mustMatch(c.entry.path) ? c.entry.file.size : 0), 0);
  let doneBytes = 0;
  let index = 0;
  for (const { entry, reference, label } of toCheck) {
    index += 1;
    if (!reference)
      continue;
    if (!mustMatch(entry.path))
      continue;
    if (entry.file.size !== reference.size) {
      problems.push(f('GameCheck.OtherVersion', label, sizes(entry.file.size, reference.size)));
      doneBytes += entry.file.size;
      continue;
    }
    let hash = cachedHash(entry.file, entry.path);
    if (!hash) {
      const before = doneBytes;
      hash = await pieceHash(entry.file, (bytes) => progress({ file: label, index, count: toCheck.length, bytes: before + bytes, totalBytes }));
      keepHash(entry.file, entry.path, hash);
    }
    doneBytes += entry.file.size;
    progress({ file: label, index, count: toCheck.length, bytes: doneBytes, totalBytes });
    if (hash !== reference.hash)
      problems.push(f('GameCheck.Changed', label));
  }

  // The engine gets the archives of the game, and of the loose data of each game the files the game reads, as the engine
  // itself takes them (FileSystem::isForeignLoose, isGameFile of the engine page's main.js): its cursors, its water and the
  // scripts it ships. Not a mod's INI, texts or windows left in the folder: once a Community Patch game in a browser on
  // Windows ended on Contra's ai_markers.ini. Nor the movies, which the engine in the browser does not play.
  const used = new Set(toCheck.map((c) => c.entry.file));
  const looseData = (path: string) => [roots.zh!, roots.generals!].some((root) => path.startsWith(root)
    && /^data\/(cursors|waterplane)\/|^data\/scripts\/(multiplayerscripts\.scb|skirmishscripts\.scb|scripts\.ini)$/.test(path.slice(root.length)));
  return { problems, leftOut, unchecked, files: entries.filter((e) => used.has(e.file) || looseData(e.path.toLowerCase())) };
}

/** A file of the game that the engine page keeps in the browser, with its hash as checkGameFolder makes it. */
export interface StoredFile { name: string; size: number; hash: string }

/**
 * The same check for the copy of the game that the engine page keeps in this browser (hasStoredData of the
 * page): none of the game may be missing, and those that the servers depend on must be theirs, size and hash.
 * It reads nothing: the page made the hashes when it kept the files.
 */
export function checkStoredFiles(files: StoredFile[], language: string): string[] {
  const problems: string[] = [];
  const english = language === 'english';
  for (const [prefix, references, englishReferences, zh] of [
    ['zh/', manifest.zh as References, manifest.english.zh as References, true],
    ['generals/', manifest.generals as References, manifest.english.generals as References, false],
  ] as const) {
    const kept = new Map(files.filter((f) => f.name.startsWith(prefix) && !f.name.slice(prefix.length).includes('/'))
      .map((f) => [f.name.slice(prefix.length).toLowerCase(), f]));
    const wanted: [string, Reference][] = [...Object.entries(references), ...(english ? Object.entries(englishReferences) : [])];
    for (const [name, reference] of wanted) {
      const file = kept.get(name.toLowerCase());
      const label = ofGame(name, zh);
      if (!file) {
        if (!reference.optional && !NOT_NEEDED.has(name.toLowerCase()) && !NOT_KEPT.includes(name.toLowerCase()))
          problems.push(f('GameCheck.MissingInCopy', label));
        continue;
      }
      if (SAME_AS_SERVERS.has(name.toLowerCase()) && (file.size !== reference.size || file.hash.toLowerCase() !== reference.hash.toLowerCase()))
        problems.push(f('GameCheck.CopyOtherVersion', label));
    }
    if (!english && ![...kept.keys()].some((name) => languageArchive(name, language, zh)))
      problems.push(ofGame(f('GameCheck.CopyNoLanguage', language), zh));
  }
  return problems;
}
