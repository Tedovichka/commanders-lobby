// The pictures of the maps and their starts, as MapArt of the desktop client makes them: the maps of
// the game from MapsZH.big of the folder that the player gave the engine (its mapcache.ini and the
// .tga of each map), the custom maps from their files of the lobby, the maps of a mod from its archives.
import { isCustom, type MapInfo } from './contracts';

export interface Point { x: number; y: number }

export interface MapPicture {
  /** An object URL of the picture, or null when the map has none. */
  image: string | null;
  width: number;
  height: number;
  /** The starts, supplies and tech buildings as shares of the picture, from its top left. */
  starts: Point[];
  supplies: Point[];
  techs: Point[];
}

interface Layout { width: number; height: number; starts: Point[]; supplies: Point[]; techs: Point[] }

/** Where the files of a map come from: the folder of the game, the lobby for a custom map. */
export interface MapSource {
  readGameFile(path: string): Promise<Blob | null>;
  customFile(map: MapInfo, name: string): Promise<ArrayBuffer | null>;
}

/**
 * An archive that the pictures read parts of, as a Blob (a file of the game folder) or the site's copy of a mod's archive
 * (siteArchive): slice then arrayBuffer, as of a Blob.
 */
export interface ArchiveFile {
  slice(start: number, end: number): { arrayBuffer(): Promise<ArrayBuffer> };
}

interface Official {
  archive: ArchiveFile;
  files: Map<string, { offset: number; size: number }>;
  layouts: Map<string, { folder: string; layout: Layout }>;
}

export class MapArt {
  private readonly pictures = new Map<string, Promise<MapPicture | null>>();
  private official: Promise<Official | null> | null = null;
  /**
   * The archives of the mods for the maps of their own (MapInfo.games), by game: those kept in the game folder, or the
   * site's in the native client. Read once a map of the mod needs them.
   */
  private readonly mods = new Map<string, { archives: ArchiveFile[]; read: Promise<Official[]> | null }>();
  private readonly source: MapSource;

  constructor(source: MapSource) {
    this.source = source;
  }

  get(map: MapInfo): Promise<MapPicture | null> {
    let picture = this.pictures.get(map.id);
    if (!picture) {
      picture = (isCustom(map) ? this.loadCustom(map) : this.loadOfficial(map)).catch(() => null);
      this.pictures.set(map.id, picture);
      // A picture that could not be made yet, as before the game folder is given, is tried again later.
      void picture.then((p) => {
        if (!p)
          this.pictures.delete(map.id);
      });
    }
    return picture;
  }

  private readonly thumbs = new Map<string, Promise<string | null>>();

  /**
   * The picture of a map for a list of maps, as an object URL; null when it has none. A custom map gives its .tga
   * alone, some 64 KB, and not its .map file of many megabytes that the starts on a full picture need; a full picture
   * made before is the same.
   */
  thumbnail(map: MapInfo): Promise<string | null> {
    let thumb = this.thumbs.get(map.id);
    if (!thumb) {
      thumb = (isCustom(map) ? this.customThumbnail(map) : this.get(map).then((p) => p?.image ?? null)).catch(() => null);
      this.thumbs.set(map.id, thumb);
      void thumb.then((url) => {
        if (!url)
          this.thumbs.delete(map.id);
      });
    }
    return thumb;
  }

  private async customThumbnail(map: MapInfo): Promise<string | null> {
    const made = this.pictures.get(map.id);
    if (made)
      return (await made)?.image ?? null;
    const tgaFile = map.files?.find((f) => f.name.toLowerCase().endsWith('.tga'));
    const tga = tgaFile ? await this.source.customFile(map, tgaFile.name) : null;
    return tga ? imageOf(new Uint8Array(tga)) : null;
  }

  /** Forgets what failed for lack of the game folder, once the engine has it. */
  gameFolderChanged() {
    this.official = null;
  }

  /** The archives of a mod: its maps, its MapCache.ini and their pictures come from them. */
  useModArchives(game: string, archives: ArchiveFile[]) {
    if (this.mods.has(game))
      return;
    this.mods.set(game, { archives, read: null });
    // The pictures of its maps made before, from nothing or from Zero Hour's maps of the same names, are made again.
    this.pictures.clear();
    this.thumbs.clear();
  }

  /** The archives of a mod as read, once; none could be read (the site out of reach): tried again for the next map. */
  private modArchives(game: string): Promise<Official[]> | undefined {
    const mod = this.mods.get(game);
    if (!mod)
      return undefined;
    if (!mod.read) {
      const read = Promise.all(mod.archives.map((archive) => readOfficial(archive).catch(() => null)))
        .then((list) => list.filter((o): o is Official => o !== null));
      mod.read = read;
      void read.then((list) => {
        if (list.length === 0 && mod.read === read)
          mod.read = null;
      });
    }
    return mod.read;
  }

  // ------------------------------------------------------------------------------------------
  // The maps of the game

  private async loadOfficial(map: MapInfo, vanilla = false): Promise<MapPicture | null> {
    // A map of a mod: from its archives where they are kept, else as Zero Hour's map of the same name, if any.
    const mod = map.games?.length && !vanilla ? this.modArchives(map.games[0]) : undefined;
    const archives = mod ? await mod : [await this.loadArchive()].filter((o): o is Official => o !== null);
    const layouts = new Map(archives.flatMap((o) => [...o.layouts]));
    // Its folder: by its id; for a map of a mod (<game>-<folder>), which shows its title, by the rest of its id before its
    // name, since a title may be the folder of another map; else by its name.
    const game = map.games?.find((g) => map.id.startsWith(g + '-'));
    const found = [map.id, ...(game ? [map.id.slice(game.length + 1)] : []), map.name].map((name) => layouts.get(key(name))).find((f) => f);
    if (!found)
      return mod ? this.loadOfficial(map, true) : null;
    const path = `maps\\${found.folder}\\${found.folder}.tga`.toLowerCase();
    const holder = archives.find((o) => o.files.has(path));
    const entry = holder?.files.get(path);
    const tga = holder && entry ? new Uint8Array(await holder.archive.slice(entry.offset, entry.offset + entry.size).arrayBuffer()) : null;
    return picture(found.layout, tga);
  }

  private loadArchive(): Promise<Official | null> {
    if (!this.official) {
      this.official = (async () => {
        const archive = await this.source.readGameFile('MapsZH.big');
        return archive ? readOfficial(archive) : null;
      })().catch(() => null);
      void this.official.then((o) => {
        if (!o)
          this.official = null;
      });
    }
    return this.official;
  }

  // ------------------------------------------------------------------------------------------
  // Custom maps

  private async loadCustom(map: MapInfo): Promise<MapPicture | null> {
    const mapFile = map.files?.find((f) => f.name.toLowerCase().endsWith('.map'));
    if (!mapFile)
      return null;
    const data = await this.source.customFile(map, mapFile.name);
    if (!data)
      return null;
    const layout = readMapFile(new Uint8Array(data));
    if (!layout)
      return null;
    const tgaFile = map.files?.find((f) => f.name.toLowerCase().endsWith('.tga'));
    const tga = tgaFile ? await this.source.customFile(map, tgaFile.name) : null;
    return picture(layout, tga ? new Uint8Array(tga) : null);
  }
}

// --------------------------------------------------------------------------------------------
// Reading

/**
 * The site's copy of an archive, read in parts with HTTP ranges: its index, MapCache.ini and the pictures that are needed,
 * not its hundreds of megabytes. A part that comes as anything but a range (206), as the whole file, is not read.
 */
export function siteArchive(url: string, size: number): ArchiveFile {
  return {
    slice: (start, end) => ({
      arrayBuffer: async () => {
        const last = Math.min(end, size) - 1;
        if (last < start)
          return new ArrayBuffer(0);
        const abort = new AbortController();
        const response = await fetch(url, { headers: { Range: `bytes=${start}-${last}` }, signal: abort.signal });
        if (response.status !== 206) {
          abort.abort();
          throw new Error(`${url}: ${response.status} for bytes ${start}-${last}`);
        }
        return response.arrayBuffer();
      },
    }),
  };
}

/** The maps of an archive: its files, and the layouts of its MapCache.ini by the name of their folder. */
async function readOfficial(archive: ArchiveFile): Promise<Official> {
  const files = await readArchiveIndex(archive);
  const layouts = new Map<string, { folder: string; layout: Layout }>();
  const cache = files.get('maps\\mapcache.ini');
  if (cache) {
    const text = latin1(new Uint8Array(await archive.slice(cache.offset, cache.offset + cache.size).arrayBuffer()));
    for (const [path, layout] of readMapCache(text)) {
      const parts = path.split('\\');
      if (parts.length >= 3)
        layouts.set(key(parts[1]), { folder: parts[1], layout });
    }
  }
  return { archive, files, layouts };
}

const key = (name: string) => name.replace(/[^\p{L}\p{N}]/gu, '').toLowerCase();

function latin1(bytes: Uint8Array): string {
  let text = '';
  for (let i = 0; i < bytes.length; i += 0x8000)
    text += String.fromCharCode(...bytes.subarray(i, i + 0x8000));
  return text;
}

async function readArchiveIndex(archive: ArchiveFile): Promise<Map<string, { offset: number; size: number }>> {
  const header = new DataView(await archive.slice(0, 16).arrayBuffer());
  if (header.byteLength < 16 || header.getUint8(0) !== 0x42 || header.getUint8(1) !== 0x49 || header.getUint8(2) !== 0x47)
    throw new Error('not a BIG archive');
  const count = header.getInt32(8, false);
  const firstFile = header.getInt32(12, false);
  const index = new Uint8Array(await archive.slice(16, Math.max(16, firstFile)).arrayBuffer());
  const view = new DataView(index.buffer);
  const files = new Map<string, { offset: number; size: number }>();
  let at = 0;
  for (let i = 0; i < count && at + 8 < index.length; ++i) {
    const offset = view.getUint32(at, false);
    const size = view.getInt32(at + 4, false);
    const end = index.indexOf(0, at + 8);
    if (end < 0)
      break;
    files.set(latin1(index.subarray(at + 8, end)).toLowerCase(), { offset, size });
    at = end + 1;
  }
  return files;
}

function decodeCacheName(name: string): string {
  let text = '';
  for (let i = 0; i < name.length; ++i) {
    const code = name[i] === '_' && i + 2 < name.length ? parseInt(name.slice(i + 1, i + 3), 16) : NaN;
    if (!Number.isNaN(code) && /^[0-9a-fA-F]{2}$/.test(name.slice(i + 1, i + 3))) {
      text += String.fromCharCode(code);
      i += 2;
    } else {
      text += name[i];
    }
  }
  return text;
}

function readMapCache(text: string): [string, Layout][] {
  const out: [string, Layout][] = [];
  let path: string | null = null;
  let low: Point = { x: 0, y: 0 };
  let high: Point = { x: 0, y: 0 };
  let starts = new Map<number, Point>();
  let supplies: Point[] = [];
  let techs: Point[] = [];
  for (const raw of text.split('\n')) {
    const line = raw.trim();
    if (line.startsWith('MapCache ')) {
      path = decodeCacheName(line.slice(9).trim()).toLowerCase();
      starts = new Map();
      supplies = [];
      techs = [];
      continue;
    }
    if (path === null)
      continue;
    if (line === 'END') {
      const ordered = [...starts.entries()].sort((a, b) => a[0] - b[0]).map((e) => e[1]);
      const layout = normalized(low, high, ordered, supplies, techs);
      if (layout)
        out.push([path, layout]);
      path = null;
      continue;
    }
    const equals = line.indexOf('=');
    if (equals < 0)
      continue;
    const name = line.slice(0, equals).trim();
    const coord = /X:(-?[0-9.]+)\s+Y:(-?[0-9.]+)/.exec(line.slice(equals));
    if (!coord)
      continue;
    const point = { x: parseFloat(coord[1]), y: parseFloat(coord[2]) };
    if (name === 'extentMin')
      low = point;
    else if (name === 'extentMax')
      high = point;
    else if (name === 'supplyPosition')
      supplies.push(point);
    else if (name === 'techPosition')
      techs.push(point);
    else {
      const start = /^Player_(\d+)_Start$/.exec(name);
      if (start)
        starts.set(Number(start[1]), point);
    }
  }
  return out;
}

function normalized(low: Point, high: Point, starts: Point[], supplies: Point[], techs: Point[]): Layout | null {
  const width = high.x - low.x;
  const height = high.y - low.y;
  if (width <= 0 || height <= 0)
    return null;
  // A start beyond the edge of the playing field, as the bases of the computer on maps of Art of
  // Defense have, shows at the edge of the picture.
  const edge = 0.04;
  const clamp = (v: number) => Math.min(1 - edge, Math.max(edge, v));
  const share = (p: Point) => ({ x: clamp((p.x - low.x) / width), y: clamp(1 - (p.y - low.y) / height) });
  return { width, height, starts: starts.map(share), supplies: supplies.map(share), techs: techs.map(share) };
}

// The objects that the skirmish menu marks on the picture: KindOf SUPPLY_SOURCE_ON_PREVIEW and TECH_BUILDING.
const SUPPLY_OBJECTS = new Set(['supplydock', 'supplypile', 'supplypilesmall', 'supplywarehouse', 'toxinrepository']);

class ChunkReader {
  position = 0;
  private readonly view: DataView;
  private readonly data: Uint8Array;

  constructor(data: Uint8Array) {
    this.data = data;
    this.view = new DataView(data.buffer, data.byteOffset, data.byteLength);
  }

  get left() {
    return this.data.length - this.position;
  }

  chunk(names: Map<number, string>): [string, number, number] {
    const id = this.int();
    const version = this.ushort();
    const size = this.int();
    if (size < 0 || size > this.left)
      throw new Error('a chunk past the end');
    return [names.get(id) ?? '', version, size];
  }

  byte() {
    return this.data[this.position++];
  }

  ushort() {
    const value = this.view.getUint16(this.position, true);
    this.position += 2;
    return value;
  }

  int() {
    const value = this.view.getInt32(this.position, true);
    this.position += 4;
    return value;
  }

  float() {
    const value = this.view.getFloat32(this.position, true);
    this.position += 4;
    return value;
  }

  ascii(length: number) {
    const value = latin1(this.data.subarray(this.position, this.position + length));
    this.position += length;
    return value;
  }
}

function readMapFile(source: Uint8Array): Layout | null {
  let data = source;
  if (data.length > 8 && data[0] === 0x45 && data[1] === 0x41 && data[2] === 0x52 && data[3] === 0)
    data = refPackDecompress(data.subarray(8), new DataView(data.buffer, data.byteOffset).getInt32(4, true));
  const reader = new ChunkReader(data);
  if (reader.ascii(4) !== 'CkMp')
    throw new Error('not a map file');
  const count = reader.int();
  const names = new Map<number, string>();
  for (let i = 0; i < count; ++i) {
    const name = reader.ascii(reader.byte());
    names.set(reader.int(), name);
  }
  let mapWidth = 0;
  let mapHeight = 0;
  const waypoints = new Map<string, Point>();
  const supplies: Point[] = [];
  const techs: Point[] = [];
  while (reader.left >= 10) {
    const [chunk, version, size] = reader.chunk(names);
    const end = reader.position + size;
    if (chunk === 'HeightMapData') {
      const width = reader.int();
      const height = reader.int();
      const border = version >= 3 ? reader.int() : 0;
      mapWidth = width - 2 * border;
      mapHeight = height - 2 * border;
    } else if (chunk === 'ObjectsList') {
      while (reader.position < end) {
        const [inner, objectVersion, objectSize] = reader.chunk(names);
        const objectEnd = reader.position + objectSize;
        if (inner === 'Object') {
          const position = { x: reader.float(), y: reader.float() };
          reader.float(); // z
          reader.float(); // angle
          reader.int(); // flags
          const template = reader.ascii(reader.ushort());
          let waypoint: string | null = null;
          let isWaypoint = false;
          if (objectVersion >= 2) {
            const entries = reader.ushort();
            for (let i = 0; i < entries; ++i) {
              const keyAndType = reader.int();
              const name = names.get(keyAndType >> 8) ?? '';
              switch (keyAndType & 0xff) {
                case 0: reader.byte(); break;
                case 1: reader.int(); isWaypoint ||= name === 'waypointID'; break;
                case 2: reader.float(); break;
                case 3: {
                  const value = reader.ascii(reader.ushort());
                  if (name === 'waypointName')
                    waypoint = value;
                  break;
                }
                case 4: reader.position += reader.ushort() * 2; break;
                default: throw new Error('a broken dictionary');
              }
            }
          }
          if (isWaypoint && waypoint !== null)
            waypoints.set(waypoint.toLowerCase(), position);
          else if (SUPPLY_OBJECTS.has(template.toLowerCase()))
            supplies.push(position);
          else if (template.toLowerCase().startsWith('tech'))
            techs.push(position);
        }
        reader.position = objectEnd;
      }
    }
    reader.position = end;
  }
  const starts: Point[] = [];
  for (let i = 1; waypoints.has(`player_${i}_start`); ++i)
    starts.push(waypoints.get(`player_${i}_start`)!);
  const gridWidth = 10; // MAP_XY_FACTOR of the game
  return normalized({ x: 0, y: 0 }, { x: mapWidth * gridWidth, y: mapHeight * gridWidth }, starts, supplies, techs);
}

function refPackDecompress(source: Uint8Array, size: number): Uint8Array {
  const output = new Uint8Array(size);
  let i = 0;
  let o = 0;
  const flags = source[i];
  i += 2; // flags and 0xFB
  i += flags & 0x80 ? 4 : 3; // the size again
  if (flags & 0x01)
    i += flags & 0x80 ? 4 : 3; // the compressed size
  while (i < source.length && o < size) {
    const b0 = source[i++];
    let literal: number;
    let length = 0;
    let distance = 0;
    if (b0 < 0x80) {
      const b1 = source[i++];
      literal = b0 & 3;
      length = ((b0 & 0x1c) >> 2) + 3;
      distance = ((b0 & 0x60) << 3) + b1 + 1;
    } else if (b0 < 0xc0) {
      const b1 = source[i++];
      const b2 = source[i++];
      literal = b1 >> 6;
      length = (b0 & 0x3f) + 4;
      distance = ((b1 & 0x3f) << 8) + b2 + 1;
    } else if (b0 < 0xe0) {
      const b1 = source[i++];
      const b2 = source[i++];
      const b3 = source[i++];
      literal = b0 & 3;
      length = ((b0 & 0x0c) << 6) + b3 + 5;
      distance = ((b0 & 0x10) << 12) + (b1 << 8) + b2 + 1;
    } else if (b0 < 0xfc) {
      literal = ((b0 & 0x1f) << 2) + 4;
    } else {
      literal = b0 & 3;
      output.set(source.subarray(i, i + literal), o);
      o += literal;
      break;
    }
    output.set(source.subarray(i, i + literal), o);
    i += literal;
    o += literal;
    for (let k = 0; k < length; ++k, ++o)
      output[o] = output[o - distance];
  }
  return output;
}

/** The pixels of a .tga of a map, RGBA from the top row. */
function decodeTga(tga: Uint8Array): ImageData | null {
  if (tga.length < 18)
    return null;
  const view = new DataView(tga.buffer, tga.byteOffset, tga.byteLength);
  const idLength = tga[0];
  const type = tga[2];
  const width = view.getUint16(12, true);
  const height = view.getUint16(14, true);
  const bits = tga[16];
  const topFirst = (tga[17] & 0x20) !== 0;
  if ((type !== 2 && type !== 10) || (bits !== 24 && bits !== 32) || width === 0 || height === 0 || width > 4096 || height > 4096)
    return null;
  const bytesPerPixel = bits / 8;
  const pixels = new Uint8ClampedArray(width * height * 4);
  let at = 18 + idLength + (tga[1] !== 0 ? view.getUint16(5, true) * ((tga[7] + 7) >> 3) : 0);
  const count = width * height;
  const put = (index: number, from: number) => {
    const x = index % width;
    const y = Math.floor(index / width);
    const row = topFirst ? y : height - 1 - y;
    const target = (row * width + x) * 4;
    pixels[target] = tga[from + 2];
    pixels[target + 1] = tga[from + 1];
    pixels[target + 2] = tga[from];
    pixels[target + 3] = 255;
  };
  let n = 0;
  if (type === 2) {
    if (at + count * bytesPerPixel > tga.length)
      return null;
    for (; n < count; ++n)
      put(n, at + n * bytesPerPixel);
  } else {
    while (n < count && at < tga.length) {
      const header = tga[at++];
      const run = (header & 0x7f) + 1;
      if (header & 0x80) {
        for (let k = 0; k < run && n < count; ++k)
          put(n++, at);
        at += bytesPerPixel;
      } else {
        for (let k = 0; k < run && n < count; ++k, at += bytesPerPixel)
          put(n++, at);
      }
    }
  }
  return new ImageData(pixels, width, height);
}

async function picture(layout: Layout, tga: Uint8Array | null): Promise<MapPicture> {
  return { image: tga ? await imageOf(tga) : null, ...layout };
}

/** A .tga of a map as an object URL of a PNG; null when it does not decode. */
async function imageOf(tga: Uint8Array): Promise<string | null> {
  const pixels = decodeTga(tga);
  if (!pixels)
    return null;
  const canvas = document.createElement('canvas');
  canvas.width = pixels.width;
  canvas.height = pixels.height;
  canvas.getContext('2d')?.putImageData(pixels, 0, 0);
  const blob = await new Promise<Blob | null>((resolve) => canvas.toBlob(resolve, 'image/png'));
  return blob ? URL.createObjectURL(blob) : null;
}

/** The places of the starts on a picture, MapLayout.Markers: those of the map, or a guess for eight per quarter. */
export function startSpots(count: number, picture: MapPicture | null): Point[] {
  const spots = [
    [0.10, 0.14], [0.86, 0.80], [0.86, 0.14], [0.10, 0.80],
    [0.48, 0.08], [0.48, 0.86], [0.06, 0.47], [0.90, 0.47],
  ];
  const out: Point[] = [];
  for (let i = 0; i < count; ++i) {
    let [x, y] = spots[i % spots.length];
    if (count > spots.length) {
      // Larger maps are made of maps for eight, side by side: eight starts in each quarter.
      const quarter = Math.floor(i / spots.length);
      x = ((quarter % 2) + x) / 2;
      y = ((Math.floor(quarter / 2) % 2) + y) / 2;
    }
    x += 0.04;
    y += 0.06;
    if (picture && i < picture.starts.length)
      ({ x, y } = picture.starts[i]);
    out.push({ x, y });
  }
  return out;
}
