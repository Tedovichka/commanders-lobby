import type { FolderEntry } from './gameCheck';

const END = 0x06054b50;
const END64 = 0x06064b50;
const END64_LOCATOR = 0x07064b50;
const CENTRAL = 0x02014b50;
const LOCAL = 0x04034b50;

/** Why an archive cannot be the game: the lobby says it in the player's language (Error.Zip<reason>). */
export class ZipError extends Error {
  readonly reason: 'NotZip' | 'Damaged' | 'Compressed';
  readonly file: string;

  constructor(reason: 'NotZip' | 'Damaged' | 'Compressed', file: string, message: string) {
    super(message);
    this.reason = reason;
    this.file = file;
  }
}

/**
 * The files of a zip archive of the game folder, for iPhone and iPad, which pick no folders. Its entries must be stored
 * (zip -0): each file is then a slice of the archive, and nothing is unpacked or copied.
 */
export async function zipEntries(zip: File): Promise<FolderEntry[]> {
  const read = async (at: number, length: number) => new DataView(await zip.slice(at, at + length).arrayBuffer());
  const tailAt = Math.max(0, zip.size - 22 - 0xffff);
  const tail = await read(tailAt, zip.size - tailAt);
  let end = -1;
  for (let i = tail.byteLength - 22; i >= 0 && end < 0; i--)
    if (tail.getUint32(i, true) === END)
      end = i;
  if (end < 0)
    throw new ZipError('NotZip', zip.name, `${zip.name} is not a zip archive.`);
  let count = tail.getUint16(end + 10, true);
  let dirSize = tail.getUint32(end + 12, true);
  let dirAt = tail.getUint32(end + 16, true);
  if (end >= 20 && tail.getUint32(end - 20, true) === END64_LOCATOR) {
    const end64 = await read(Number(tail.getBigUint64(end - 20 + 8, true)), 56);
    if (end64.getUint32(0, true) !== END64)
      throw new ZipError('Damaged', zip.name, `${zip.name} is damaged.`);
    count = Number(end64.getBigUint64(32, true));
    dirSize = Number(end64.getBigUint64(40, true));
    dirAt = Number(end64.getBigUint64(48, true));
  }
  const dir = await read(dirAt, dirSize);
  const decoder = new TextDecoder();
  const entries: FolderEntry[] = [];
  for (let at = 0, n = 0; n < count; n++) {
    if (dir.getUint32(at, true) !== CENTRAL)
      throw new ZipError('Damaged', zip.name, `${zip.name} is damaged.`);
    const method = dir.getUint16(at + 10, true);
    const time = dir.getUint16(at + 12, true);
    const date = dir.getUint16(at + 14, true);
    let size = dir.getUint32(at + 24, true);
    const nameLength = dir.getUint16(at + 28, true);
    const extraLength = dir.getUint16(at + 30, true);
    const commentLength = dir.getUint16(at + 32, true);
    let local = dir.getUint32(at + 42, true);
    const name = decoder.decode(new Uint8Array(dir.buffer, dir.byteOffset + at + 46, nameLength));
    // The ZIP64 field holds, in this order, the 64-bit values of the ones that are 0xffffffff.
    for (let e = at + 46 + nameLength; e + 4 <= at + 46 + nameLength + extraLength;) {
      const id = dir.getUint16(e, true);
      const length = dir.getUint16(e + 2, true);
      if (id === 1) {
        let f = e + 4;
        if (size === 0xffffffff) { size = Number(dir.getBigUint64(f, true)); f += 8; }
        if (dir.getUint32(at + 20, true) === 0xffffffff) f += 8;
        if (local === 0xffffffff) local = Number(dir.getBigUint64(f, true));
      }
      e += 4 + length;
    }
    at += 46 + nameLength + extraLength + commentLength;
    if (name.endsWith('/'))
      continue;
    if (method !== 0)
      throw new ZipError('Compressed', zip.name, `${zip.name} is compressed: the game needs a zip archive made without compression (zip -0).`);
    const header = await read(local, 30);
    if (header.getUint32(0, true) !== LOCAL)
      throw new ZipError('Damaged', zip.name, `${zip.name} is damaged.`);
    const start = local + 30 + header.getUint16(26, true) + header.getUint16(28, true);
    const lastModified = new Date(1980 + (date >> 9), ((date >> 5) & 15) - 1, date & 31, time >> 11, (time >> 5) & 63, (time & 31) * 2).getTime();
    entries.push({ path: name, file: new File([zip.slice(start, start + size)], name.slice(name.lastIndexOf('/') + 1), { lastModified }) });
  }
  return entries;
}
