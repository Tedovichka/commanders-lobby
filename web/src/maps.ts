// The custom maps of the lobby for the game in the browser: their files come from the lobby, are
// checked by their SHA-256, kept for the page, and go to the engine under Maps/<folder>/.
import { isCustom, type MapInfo } from './contracts';
import { engine } from './engine';
import { lobby, LobbyError } from './lobby';
import { MapArt } from './mapArt';
import { f, t } from './text';

const plainName = (name: string) =>
  name.length > 0 && name.length <= 255 && name !== '.' && !name.includes('..') && !/[/\\:*?"<>|\u0000-\u001f]/.test(name);

async function sha256(data: ArrayBuffer): Promise<string> {
  const digest = new Uint8Array(await crypto.subtle.digest('SHA-256', data));
  return Array.from(digest, (b) => b.toString(16).padStart(2, '0')).join('');
}

class CustomMaps {
  /** The files of each map that the page has, by the id of the map. */
  private readonly files = new Map<string, Map<string, ArrayBuffer>>();
  private readonly downloads = new Map<string, Promise<void>>();
  /** The maps that the engine has from this page, and which loading of the engine page got them. */
  private readonly given = new Set<string>();
  private givenTo = 0;

  has(map: MapInfo): boolean {
    const kept = this.files.get(map.id);
    return !isCustom(map) || (!!kept && (map.files ?? []).every((file) => kept.has(file.name)));
  }

  /** One file of a map, downloaded on the way when the page does not have it. */
  async file(map: MapInfo, name: string): Promise<ArrayBuffer | null> {
    const kept = this.files.get(map.id)?.get(name);
    if (kept)
      return kept;
    const info = map.files?.find((file) => file.name === name);
    if (!info || !plainName(name))
      return null;
    const data = await lobby.downloadMapFile(map.id, name, () => {});
    if ((await sha256(data)) !== info.sha256.toLowerCase())
      return null;
    const files = this.files.get(map.id) ?? new Map<string, ArrayBuffer>();
    files.set(name, data);
    this.files.set(map.id, files);
    return data;
  }

  /** All the files of a map, with the share of its bytes so far. */
  ensure(map: MapInfo, progress: (share: number) => void): Promise<void> {
    if (this.has(map))
      return Promise.resolve();
    let download = this.downloads.get(map.id);
    if (!download) {
      download = this.download(map, progress).finally(() => this.downloads.delete(map.id));
      this.downloads.set(map.id, download);
    }
    return download;
  }

  private async download(map: MapInfo, progress: (share: number) => void) {
    const files = map.files ?? [];
    if (!plainName(map.folder) || files.some((file) => !plainName(file.name)))
      throw new LobbyError('map_name', t('Error.MapName'));
    const total = files.reduce((sum, file) => sum + file.size, 0) || 1;
    let done = 0;
    const kept = this.files.get(map.id) ?? new Map<string, ArrayBuffer>();
    for (const file of files) {
      if (kept.has(file.name)) {
        done += file.size;
        continue;
      }
      let data: ArrayBuffer;
      try {
        data = await lobby.downloadMapFile(map.id, file.name, (bytes) => progress((done + bytes) / total));
      } catch (error) {
        if (error instanceof LobbyError)
          throw error;
        throw new LobbyError('map_download', f('Error.MapDownload', error instanceof Error ? error.message : String(error)));
      }
      if (data.byteLength !== file.size || (await sha256(data)) !== file.sha256.toLowerCase())
        throw new LobbyError('map_corrupt', t('Error.MapCorrupt'));
      kept.set(file.name, data);
      done += file.size;
      progress(done / total);
    }
    this.files.set(map.id, kept);
    await this.giveEngine();
  }

  /** The maps of the page that the engine does not have yet, once it is up. */
  async giveEngine() {
    if (!engine.ready)
      return;
    // An engine page loaded again, as for another renderer, has none of them: the lobby may not have seen it go.
    if (this.givenTo !== engine.generation) {
      this.given.clear();
      this.givenTo = engine.generation;
    }
    const out: { path: string; data: ArrayBuffer }[] = [];
    const ids: string[] = [];
    for (const [id, files] of this.files) {
      const map = lobby.findMap(id);
      if (!map || this.given.has(id) || !this.has(map))
        continue;
      for (const [name, data] of files)
        out.push({ path: `${map.folder}/${name}`, data: data.slice(0) });
      ids.push(id);
    }
    if (out.length === 0)
      return;
    await engine.addMaps(out);
    for (const id of ids)
      this.given.add(id);
  }

  /** The engine started again: it has the maps it kept, but the page gives them once more. */
  engineRestarted() {
    this.given.clear();
  }

  /**
   * The files of the map of a match in the engine, right before the match: what the engine does not list is downloaded
   * if need be and given again, whatever made it miss them (a match on a map the engine lacks shows an empty world), and
   * the page reports it. An error when they still are not there, rather than a match on no map.
   */
  async makeSureEngineHas(mapId: string) {
    const map = lobby.findMap(mapId);
    if (!map || !isCustom(map))
      return;
    const before = await this.lackingInEngine(map);
    if (before.length === 0)
      return;
    const there = await this.putInEngine(map);
    const after = there ? [] : await this.lackingInEngine(map);
    engine.report('maps', `Before the match on ${map.id} the engine lacked ${before.join(', ')}; the page had the files: ${this.has(map)}; `
      + (there ? 'given again, now there' : `given again, still lacking ${after.join(', ')}`));
    if (!there)
      throw new LobbyError('map_engine', f('Error.MapNotInGame', map.name));
  }

  /**
   * What of a custom map the engine lacks: the files it does not list, as paths under its Maps, and, with an engine that
   * can say, the map itself when a match would not find it (a map whose files are there but which the engine looks for
   * elsewhere showed an empty world).
   */
  private async lackingInEngine(map: MapInfo): Promise<string[]> {
    const listed = new Set((await engine.listMaps()).map((path) => path.toLowerCase()));
    const files = (map.files ?? []).map((file) => `${map.folder}/${file.name}`).filter((path) => !listed.has(path.toLowerCase()));
    if (files.length === 0 && (await engine.hasMap(map.folder)) === false)
      return [`${map.folder} (its files are there, but a match would not find the map)`];
    return files;
  }

  /**
   * A custom map in the engine: downloaded if need be, given, and given again when the engine does not list its files.
   * Whether the engine lists all of them then; false while the engine is not up.
   */
  async putInEngine(map: MapInfo, progress: (share: number) => void = () => {}): Promise<boolean> {
    await this.ensure(map, progress);
    if (!engine.ready)
      return false;
    await this.giveEngine();
    if ((await this.lackingInEngine(map)).length === 0)
      return true;
    this.given.delete(map.id);
    await this.giveEngine();
    return (await this.lackingInEngine(map)).length === 0;
  }
}

export const customMaps = new CustomMaps();

export const mapArt = new MapArt({
  readGameFile: (path) => engine.readGameFile(path),
  customFile: (map, name) => customMaps.file(map, name),
});
