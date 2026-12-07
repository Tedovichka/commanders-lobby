import { useEffect, useMemo, useRef, useState, useSyncExternalStore, type KeyboardEvent, type ReactNode } from 'react';
import { CUSTOM_HOTKEYS } from '../clientSettings';
import { customHotkeys, type CustomHotkeys } from '../customHotkeys';
import { f, t } from '../text';
import { Segmented } from './Segmented';

// The section Hotkeys of the settings page, a section of its own: the choice of
// the scheme over the keys of the control bar of every command set, each faction's and each general's, as the game lays
// the bar out (14 buttons, the odd ones on top). The keys of the scheme chosen show; a key of the player's own for a
// button makes the scheme the custom one (customHotkeys.ts) over the one that was chosen, and the same key twice in a set
// shows in red. A generals.csf of the player's, from another install of the game, gives its keys at once. The data
// comes from the Community Patch (tools/hotkeys/make-hotkey-data.py) and loads when the section opens.

interface HotkeyData {
  sets: CommandSet[];
  /** The English text of each label, by the label in lower case. */
  labels: Record<string, string>;
  /** The keys of Leikeze Grid (1) and Legionnaire (2), '' for none, by label in lower case. */
  schemes: Record<string, Record<string, string>>;
}

interface CommandSet {
  id: string;
  faction: string;
  general: string;
  name: string;
  slots: [number, string][];
}

const FACTIONS = ['USA', 'China', 'GLA'];
const GENERALS: Record<string, string[]> = { USA: ['Air Force', 'Laser', 'Superweapon'], China: ['Tank', 'Infantry', 'Nuke'], GLA: ['Demolition', 'Stealth', 'Toxin'] };
const PREFIXES = ['airf_', 'boss_', 'chem_', 'demo_', 'infa_', 'lazr_', 'nuke_', 'slth_', 'supw_', 'tank_'];
const BASES = () => [{ value: 0, name: t('Settings.HotkeysStandard') }, { value: 1, name: 'Leikeze Grid' }, { value: 2, name: 'Legionnaire' }];

// The engine's rules (GameClient/HotkeySchemes.cpp): the mark of a key in a text, and the text without it.
function markOf(text: string): number {
  for (let i = 0; i + 1 < text.length; i++)
    if (text[i] === '&' && text[i + 1] !== ' ' && text[i + 1] !== '&')
      return i;
  return -1;
}
const keyOfText = (text: string) => { const mark = markOf(text); return mark < 0 ? '' : text[mark + 1].toUpperCase(); };
/** The name of a button: its text without the key, as the engine takes it away ("Attack Move: &A" is "Attack Move"). */
function nameOf(text: string): string {
  let name = text;
  const mark = markOf(name);
  if (mark >= 0) {
    let end = name.length;
    while (end > 0 && name[end - 1] === ' ')
      end--;
    if (mark + 2 === end && mark >= 1 && name[mark - 1] === ' ')
      name = name.slice(0, mark - 1).replace(/:$/, '');
    else if (mark + 3 === end && mark >= 2 && name[mark - 2] === ' ' && '(['.includes(name[mark - 1]) && ')]'.includes(name[mark + 2]))
      name = name.slice(0, mark - 2).replace(/:$/, '');
    else
      name = name.slice(0, mark) + name.slice(mark + 1);
  }
  return name.replace(/\\n|\n/g, ' ').trim();
}

/** The key of a label in a scheme, as the engine finds it (hotkeySchemeKey); undefined when the scheme leaves it. */
function schemeKey(keys: Record<string, string>, label: string): string | undefined {
  if (!label.startsWith('controlbar:'))
    return undefined;
  if (label in keys)
    return keys[label];
  const button = label.slice('controlbar:'.length);
  for (const prefix of PREFIXES) {
    const plain = 'controlbar:' + button.slice(prefix.length);
    if (button.startsWith(prefix) && plain in keys)
      return keys[plain];
  }
  return undefined;
}

let dataLoad: Promise<HotkeyData> | null = null;
const loadData = () => (dataLoad ??= import('../assets/hotkeys.json').then((m) => m.default as unknown as HotkeyData));

/** A generals.csf: the first text of each label, by the label in lower case. */
function readCsf(buffer: ArrayBuffer): Map<string, string> {
  const u8 = new Uint8Array(buffer);
  const view = new DataView(buffer);
  const tag = (p: number) => String.fromCharCode(u8[p], u8[p + 1], u8[p + 2], u8[p + 3]);
  if (u8.length < 24 || tag(0) !== ' FSC')
    throw new Error('not a csf');
  const texts = new Map<string, string>();
  let p = 24;
  for (let i = view.getUint32(8, true); i > 0; i--) {
    if (tag(p) !== ' LBL')
      throw new Error('broken csf');
    const count = view.getUint32(p + 4, true);
    const length = view.getUint32(p + 8, true);
    p += 12;
    let label = '';
    for (let j = 0; j < length; j++)
      label += String.fromCharCode(u8[p + j]);
    p += length;
    for (let j = 0; j < count; j++) {
      const strings = tag(p);
      const size = view.getUint32(p + 4, true);
      p += 8;
      if (j === 0) {
        let text = '';
        for (let k = 0; k < size; k++)
          text += String.fromCharCode((~u8[p + 2 * k] & 255) | ((~u8[p + 2 * k + 1] & 255) << 8));
        texts.set(label.toLowerCase(), text);
      }
      p += size * 2;
      if (strings === 'WRTS')
        p += 4 + view.getUint32(p, true);
    }
  }
  return texts;
}

export function HotkeyEditor({ scheme, schemeChoice, onCustom }: {
  /** The scheme of the page (clientSettings.ts HOTKEY_SCHEMES). */
  scheme: number;
  /** The choice of the scheme, as the settings page draws its choices. */
  schemeChoice: ReactNode;
  /** Makes the scheme the custom one: the player gave a button a key of his own while another one was chosen. */
  onCustom: () => void;
}) {
  const hotkeys = useSyncExternalStore(customHotkeys.subscribe, customHotkeys.get);
  const [data, setData] = useState<HotkeyData | null>(null);
  const [faction, setFaction] = useState('USA');
  const [general, setGeneral] = useState('');
  const [query, setQuery] = useState('');
  const [setId, setSetId] = useState('AmericaDozerCommandSet');
  const [label, setLabel] = useState<string | null>(null);
  const [status, setStatus] = useState<{ text: string; bad?: boolean } | null>(null);
  const keyInput = useRef<HTMLInputElement>(null);
  const fileInput = useRef<HTMLInputElement>(null);

  useEffect(() => {
    let live = true;
    void loadData().then((d) => { if (live) setData(d); });
    return () => { live = false; };
  }, []);
  useEffect(() => {
    if (!status)
      return;
    const timer = window.setTimeout(() => setStatus(null), 5000);
    return () => window.clearTimeout(timer);
  }, [status]);
  // The key goes to the button chosen: the field of its key takes the focus.
  useEffect(() => {
    if (label)
      keyInput.current?.focus();
  }, [label]);

  const custom = scheme === CUSTOM_HOTKEYS;
  const base = custom ? hotkeys.base : scheme;
  const baseKey = (l: string, from = base) => {
    const own = keyOfText(data?.labels[l] ?? '');
    if (from === 0 || !data)
      return own;
    return schemeKey(data.schemes[from] ?? {}, l) ?? own;
  };
  const keyOf = (l: string) => custom && l in hotkeys.keys ? hotkeys.keys[l] : baseKey(l);
  const clashesOf = (slots: [number, string][]) => {
    const by = new Map<string, Set<string>>();
    for (const [, l] of slots) {
      const k = keyOf(l);
      if (k)
        by.set(k, (by.get(k) ?? new Set()).add(l));
    }
    const out = new Set<string>();
    for (const labels of by.values())
      if (labels.size > 1)
        labels.forEach((l) => out.add(l));
    return out;
  };

  const usedIn = useMemo(() => {
    const out = new Map<string, number>();
    for (const s of data?.sets ?? [])
      for (const [, l] of s.slots)
        out.set(l, (out.get(l) ?? 0) + 1);
    return out;
  }, [data]);

  /** The player's keys over the scheme they start from; another scheme than the custom one becomes it. */
  const save = (next: CustomHotkeys) => {
    customHotkeys.set(next);
    if (!custom)
      onCustom();
  };
  const setKey = (l: string, k: string) => {
    const keys = { ...hotkeys.keys };
    if (k === baseKey(l))
      delete keys[l];
    else
      keys[l] = k;
    save({ base, keys });
  };

  const loadCsf = async (file: File) => {
    if (!data)
      return;
    let texts: Map<string, string>;
    try {
      texts = readCsf(await file.arrayBuffer());
    } catch {
      setStatus({ text: f('Hotkeys.NotCsf', file.name), bad: true });
      return;
    }
    const keys = { ...hotkeys.keys };
    let taken = 0;
    for (const l of Object.keys(data.labels)) {
      const text = texts.get(l);
      const k = text === undefined ? '' : keyOfText(text);
      if (!/^[A-Z0-9]$/.test(k))
        continue;
      if (k !== keyOf(l))
        taken++;
      if (k === baseKey(l))
        delete keys[l];
      else
        keys[l] = k;
    }
    save({ base, keys });
    setStatus({ text: taken ? f('Hotkeys.Taken', taken, file.name) : f('Hotkeys.NothingNew', file.name) });
  };

  const onKey = (e: KeyboardEvent<HTMLInputElement>) => {
    if (!label)
      return;
    if (e.key === 'Escape') {
      e.stopPropagation();
      setLabel(null);
      return;
    }
    if (e.key === 'Backspace' || e.key === 'Delete') {
      e.preventDefault();
      setKey(label, '');
      return;
    }
    if (e.key === 'Tab' || e.ctrlKey || e.metaKey || e.altKey)
      return;
    // By the place of the key, whatever the layout: a Russian keyboard gives Q for the letter short I, as the game takes it.
    const m = /^(?:Key([A-Z])|Digit([0-9]))$/.exec(e.code || '');
    if (m) {
      e.preventDefault();
      setKey(label, m[1] ?? m[2]);
    }
  };
  const onInput = (value: string) => {
    const k = value.slice(-1).toUpperCase();
    if (keyInput.current)
      keyInput.current.value = '';
    if (label && /^[A-Z0-9]$/.test(k))
      setKey(label, k);
    else if (k)
      setStatus({ text: t('Hotkeys.OnlyKeys'), bad: true });
  };

  const head = (
    <div className="hk-head">
      <div className="hk-scheme">{schemeChoice}</div>
      <div className="hk-tools">
        {custom && (
          <label className="hk-base">
            <span className="muted">{t('Hotkeys.From')}</span>
            <select className="select hk-select" value={hotkeys.base} onChange={(e) => {
              const from = Number(e.target.value);
              const keys = { ...hotkeys.keys };
              for (const [l, k] of Object.entries(keys))
                if (k === baseKey(l, from))
                  delete keys[l];
              save({ base: from, keys });
            }}>
              {BASES().map((b) => <option key={b.value} value={b.value}>{b.name}</option>)}
            </select>
          </label>
        )}
        <button className="btn secondary hk-btn" disabled={!data} onClick={() => fileInput.current?.click()}>{t('Hotkeys.LoadCsf')}</button>
        <input ref={fileInput} type="file" accept=".csf" hidden onChange={(e) => {
          const file = e.target.files?.[0];
          e.target.value = '';
          if (file)
            void loadCsf(file);
        }} />
        {custom && Object.keys(hotkeys.keys).length > 0 && (
          <button className="btn secondary hk-btn" onClick={() => { save({ ...hotkeys, keys: {} }); setStatus({ text: t('Hotkeys.Cleared') }); }}>
            {t('Hotkeys.Reset')}
          </button>
        )}
      </div>
    </div>
  );

  if (!data)
    return <div className="hk">{head}</div>;

  const q = query.trim().toLowerCase();
  const shown = q
    ? data.sets.filter((s) => s.name.toLowerCase().includes(q) || s.slots.some(([, l]) => nameOf(data.labels[l]).toLowerCase().includes(q)))
    : data.sets.filter((s) => s.faction === faction && s.general === general);
  const badSets = data.sets.filter((s) => clashesOf(s.slots).size > 0);
  const set = data.sets.find((s) => s.id === setId) ?? data.sets[0];
  const clash = clashesOf(set.slots);
  const editing = label !== null && set.slots.some(([, l]) => l === label) ? label : null;
  const others = editing ? set.slots.filter(([, l]) => l !== editing && keyOf(l) && keyOf(l) === keyOf(editing)).map(([, l]) => nameOf(data.labels[l])) : [];
  const sameIn = editing ? usedIn.get(editing) ?? 0 : 0;

  const openSet = (s: CommandSet) => {
    setSetId(s.id);
    setLabel(null);
  };

  return (
    <div className="hk">
      {head}
      <div className="hk-body">
        <aside className="hk-sets">
          <input className="hk-search" type="search" value={query} placeholder={t('Hotkeys.Search')} aria-label={t('Hotkeys.Search')}
            onChange={(e) => setQuery(e.target.value)} />
          <Segmented label="" value={q ? '' : faction} compact
            options={FACTIONS.map((x) => ({ value: x, label: x }))}
            onChange={(x) => { setFaction(x); setGeneral(''); setQuery(''); }} />
          <div className="hk-generals" role="radiogroup">
            {['', ...GENERALS[faction]].map((g) => {
              const on = g === general && !q;
              return (
                <button key={g} type="button" role="radio" aria-checked={on} className={on ? 'on' : undefined}
                  onClick={() => { setGeneral(g); setQuery(''); }}>{g || faction}</button>
              );
            })}
          </div>
          <div className="hk-list">
            {shown.map((s) => {
              const bad = clashesOf(s.slots).size;
              return (
                <button key={s.id} type="button" className={s.id === set.id ? 'on' : undefined} onClick={() => openSet(s)}>
                  <span className="hk-list-name">{s.name}{q && <span className="faint"> · {s.general || s.faction}</span>}</span>
                  {bad > 0 && <span className="hk-bad">{bad}</span>}
                </button>
              );
            })}
          </div>
        </aside>

        <div className="hk-main">
          <div className="hk-title">
            <div className="hk-title-name">
              <span className="hk-set-name">{set.name}</span>
              <span className="faint">{set.general ? `${set.faction} · ${set.general}` : set.faction}</span>
            </div>
            {badSets.length > 0 && (
              <button type="button" className="hk-clashes" onClick={() => {
                const s = badSets.find((x) => x.id !== set.id) ?? badSets[0];
                setFaction(s.faction);
                setGeneral(s.general);
                setQuery('');
                openSet(s);
              }}>{f('Hotkeys.Clashes', badSets.length)}</button>
            )}
          </div>

          <div className="hk-bar">
            {Array.from({ length: 14 }, (_, i) => {
              const slot = set.slots.find(([s]) => s === i + 1);
              if (!slot)
                return <div key={i} className="hk-cell empty" />;
              const l = slot[1];
              const k = keyOf(l);
              return (
                <button key={i} type="button" className={'hk-cell' + (clash.has(l) ? ' clash' : '') + (l === editing ? ' on' : '')}
                  aria-pressed={l === editing} onClick={() => setLabel(l === editing ? null : l)}>
                  <span className={'hk-key' + (k ? '' : ' none') + (custom && l in hotkeys.keys ? ' own' : '')}>{k || '–'}</span>
                  <span className="hk-name">{nameOf(data.labels[l])}</span>
                </button>
              );
            })}
          </div>

          {editing && (
            <div className="hk-edit">
              <div className="hk-edit-name">
                <span>{nameOf(data.labels[editing])}</span>
                {sameIn > 1 && <span className="faint">{f('Hotkeys.SameButton', sameIn)}</span>}
              </div>
              <input ref={keyInput} className="hk-keyin" maxLength={2} autoComplete="off" spellCheck={false} placeholder="–"
                value={keyOf(editing)} onKeyDown={onKey} onChange={(e) => onInput(e.target.value)} aria-label={nameOf(data.labels[editing])} />
              <button className="btn secondary hk-btn" onClick={() => setKey(editing, '')}>{t('Hotkeys.NoKey')}</button>
              {custom && editing in hotkeys.keys && (
                <button className="btn secondary hk-btn" onClick={() => {
                  const keys = { ...hotkeys.keys };
                  delete keys[editing];
                  save({ ...hotkeys, keys });
                }}>{t('Hotkeys.Default')}</button>
              )}
              {others.length > 0 && <span className="hk-also">{f('Hotkeys.Also', keyOf(editing), others.join(', '))}</span>}
            </div>
          )}
          {status && <span className={'hk-status' + (status.bad ? ' bad' : '')} role="status">{status.text}</span>}
        </div>
      </div>
    </div>
  );
}
