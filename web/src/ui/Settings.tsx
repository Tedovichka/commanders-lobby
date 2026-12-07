import { GameFilesSetting } from './KeepGame';
import { useCallback, useEffect, useRef, useState, useSyncExternalStore, type CSSProperties, type KeyboardEvent } from 'react';
import { AccountSettings, DEFAULTS, type Platform } from '../accountSettings';
import originalBar from '../assets/controlbar/original.webp';
import proBar from '../assets/controlbar/pro.webp';
import { BROWSER_KEYS, clientSettings, CUSTOM_HOTKEYS, hasWebGpu, LOBBY_KEYS, toGame, webGpuByDefault } from '../clientSettings';
import { CONTROL_BAR_SIZES } from '../controlBar';
import { fullscreenOf } from '../clientRule';
import { BENCHMARKS } from '../benchmark';
import { BENCHMARK_DETAIL, engine, engineHotkeyScheme, nativeShell } from '../engine';
import { frontend } from '../frontend';
import { gameIcon, gameOf, gameSync, inBrowser, runsHere } from '../games';
import { useEngine, useLobby } from '../hooks';
import { lobby } from '../lobby';
import { english, f, LANGUAGES, languageStore, setLanguage, t } from '../text';
import { getMod } from './ModGet';
import { GamePicker } from './GamePicker';
import { Segmented } from './Segmented';
import { HotkeyEditor } from './HotkeyEditor';
import { GamepadLayout } from './GamepadLayout';

// SettingsView and SettingsViewModel of the desktop client: the settings of the game, by the keys of its
// Options.ini, in sections on the left and two columns on the right. Every change goes to the game at
// once as the whole dictionary, which the game applies like its options menu and saves. The height of
// the camera, the frame limit and the smooth motion the lobby keeps itself (clientSettings), and the
// running game takes them too. The window of the desktop game is not here: in the browser the game
// takes the size of the window.

/** A choice of a setting: the value the game or the lobby keeps, and how it reads. */
interface Choice {
  value: number;
  name: string;
}

interface SettingBase {
  /** The key in the messages to the game. */
  key: string;
  label: string;
  note?: string;
  /** A detail of the picture: only the custom detail level lets the player change it, as in the game. */
  detail?: boolean;
  /** Another setting at this value lets the player change it: the size of Control Bar Pro needs that bar. */
  requires?: { key: string; value: number };
}

interface SliderSetting extends SettingBase { kind: 'slider'; min: number; max: number; step: number; fallback: number }
interface ToggleSetting extends SettingBase { kind: 'toggle'; fallback: number }
interface ChoiceSetting extends SettingBase {
  kind: 'choice';
  choices: () => Choice[];
  fallback: number;
  /** A picture for each value: the choice shows them, each over its name (PictureChoice). */
  pictures?: Record<number, string>;
  /** A line under the note that names the authors, with a link to the source. */
  credit?: { text: string; url: string };
}
type Setting = SliderSetting | ToggleSetting | ChoiceSetting;
/** The report of a problem has no key: the desktop sends it to the lobby, not to the game. Full screen is
 * the browser's own, kept by no key either. */
type Item = Setting | { kind: 'report' } | { kind: 'fullscreen' } | { kind: 'gamefiles' } | { kind: 'benchmark' } | { kind: 'language' };

interface Section {
  title: string;
  left: Item[];
  right: Item[];
  /** Across the page: the editor of the player's own hotkeys, or the layout of the pad under the two columns. */
  wide?: 'hotkeys' | 'gamepad';
}

const CUSTOM_DETAIL = 4;

/** The page in the native client (its shell's commandersNative) or in a browser: each keeps its own picture. */
const PLATFORM: Platform = nativeShell ? 'native' : 'browser';

/** A slider sends many values while it moves: the game gets the last one, as with the timer of the desktop. */
const APPLY_DELAY = 150;

const slider = (key: string, label: string, min: number, max: number, step: number, fallback: number): SliderSetting =>
  ({ kind: 'slider', key, label, min, max, step, fallback });
const toggle = (key: string, label: string, fallback: number, note?: string): ToggleSetting => ({ kind: 'toggle', key, label, fallback, note });
const choice = (key: string, label: string, choices: () => Choice[], fallback: number, note?: string): ChoiceSetting =>
  ({ kind: 'choice', key, label, choices, fallback, note });
const detail = <T extends Setting>(item: T): T => ({ ...item, detail: true });
const named = (...choices: [number, string][]) => () => choices.map(([value, key]) => ({ value, name: t(key) }));
/** The detail of a benchmark's result, which it keeps in English, in the language shown. */
const detailText = (detail: string) => {
  const key = Object.values(BENCHMARK_DETAIL).find((k) => english(k) === detail);
  return key ? t(key) : detail;
};
/** The hotkey schemes (clientSettings.ts HOTKEY_SCHEMES): the game's own keys, then the schemes by their names. */
const hotkeySchemes = () => [{ value: 0, name: t('Settings.HotkeysStandard') }, { value: 1, name: 'Leikeze Grid' }, { value: 2, name: 'Legionnaire' },
  { value: CUSTOM_HOTKEYS, name: t('Settings.HotkeysCustom') }];
/** The presets of Control Bar Pro by the screen each is made for, Auto first (controlBar.ts). */
const controlBarSizes = () => CONTROL_BAR_SIZES.map((size) => ({ value: size, name: size === 0 ? t('Settings.ControlBarSizeAuto') : size === 2160 ? '4K' : `${size}p` }));
// A size and the quality of the textures have words of their own: in Russian, Polish and others they take another gender.
const hudText = named([0, 'Settings.Off'], [8, 'Settings.Small'], [10, 'Settings.SizeMedium'], [12, 'Settings.Large'], [16, 'Settings.Huge']);

/** The notes of the browser, not of the desktop client. */
const AFTER_RELOAD = 'Settings.AfterReload';

const sections: Section[] = [
  {
    title: 'Settings.Sound',
    left: [
      slider('MusicVolume', 'Settings.Music', 0, 100, 1, 50),
      slider('SFXVolume', 'Settings.Effects', 0, 100, 1, 70),
      slider('VoiceVolume', 'Settings.Voices', 0, 100, 1, 70),
    ],
    right: [slider('MoneyTransactionVolume', 'Settings.MoneySound', 0, 100, 1, 50)],
  },
  {
    title: 'Settings.Picture',
    // The detail level first: the details after it follow it, also in the dictionary to the game.
    left: [
      choice('StaticGameLOD', 'Settings.Detail',
        named([0, 'Settings.Low'], [1, 'Settings.Medium'], [2, 'Settings.High'], [3, 'Settings.VeryHigh'], [CUSTOM_DETAIL, 'Settings.Custom']), DEFAULTS[PLATFORM].StaticGameLOD, 'Settings.DetailNote'),
      slider('Gamma', 'Settings.Brightness', 0, 100, 1, 50),
      // The browser's own: what the engine page draws with, WebGPU by default where the browser has it and it starts
      // (clientSettings.ts). The lobby keeps it and loads the game again with it. The native client has none: its
      // engine draws with a device of its own, whatever this would say.
      ...(nativeShell ? [] : [
        choice('Renderer', 'Settings.Renderer', () => hasWebGpu ? [{ value: 0, name: 'WebGL 2' }, { value: 1, name: 'WebGPU' }] : [{ value: 0, name: 'WebGL 2' }],
          webGpuByDefault ? 1 : 0, hasWebGpu ? 'Settings.RendererNote' : 'Settings.NoWebGpu'),
      ]),
      detail(choice('TextureReduction', 'Settings.Textures', named([0, 'Settings.TextureHigh'], [1, 'Settings.TextureMedium'], [2, 'Settings.TextureLow']), 0)),
      detail(slider('MaxParticleCount', 'Settings.Particles', 100, 5000, 100, 3000)),
      // No anti-aliasing: the WebGL device of the game has no multisampling. The filtering is taken when the
      // engine starts, which in the browser is when the page loads again.
      choice('TextureFilter', 'Settings.TextureFilter',
        named([1, 'Settings.FilterPoint'], [2, 'Settings.FilterBilinear'], [3, 'Settings.FilterTrilinear'], [4, 'Settings.FilterAnisotropic']), 2, AFTER_RELOAD),
      choice('AnisotropyLevel', 'Settings.Anisotropy', named([2, 'Settings.X2'], [4, 'Settings.X4'], [8, 'Settings.X8'], [16, 'Settings.X16']), 2, AFTER_RELOAD),
    ],
    right: [
      detail(toggle('UseShadowVolumes', 'Settings.Shadows3D', 1)),
      detail(toggle('UseShadowDecals', 'Settings.Shadows2D', 1)),
      detail(toggle('UseCloudMap', 'Settings.CloudShadows', 1)),
      detail(toggle('UseLightMap', 'Settings.GroundLighting', 1)),
      detail(toggle('ShowSoftWaterEdge', 'Settings.SmoothWater', 1)),
      detail(toggle('ExtraAnimations', 'Settings.ExtraAnimations', 1)),
      detail(toggle('HeatEffects', 'Settings.HeatEffects', 1)),
      detail(toggle('BuildingOcclusion', 'Settings.BehindBuildings', 1)),
      // The trees and the other props draw or not at once (engine b59ef253 and 74996585): the props are the server's,
      // hidden only from the drawing.
      detail(toggle('ShowTrees', 'Settings.Trees', 1)),
      detail(toggle('DynamicLOD', 'Settings.DynamicLod', 1)),
    ],
  },
  {
    title: 'Settings.Controls',
    left: [
      slider('ScrollFactor', 'Settings.ScrollSpeed', 1, 200, 1, 50),
      toggle('UseAlternateMouse', 'Settings.AlternateMouse', 0),
      toggle('UseRightMouseScrollWithAlternateMouse', 'Settings.RightScroll', 0),
      toggle('UseDoubleClickAttackMove', 'Settings.DoubleClickAttackMove', 0),
      toggle('Retaliation', 'Settings.Retaliation', 1),
    ],
    right: [
      toggle('DrawScrollAnchor', 'Settings.DrawAnchor', 1),
      toggle('MoveScrollAnchor', 'Settings.MoveAnchor', 0),
      toggle('ScreenEdgeScrollEnabledInWindowedApp', 'Settings.EdgeScrollWindow', 0),
      toggle('ScreenEdgeScrollEnabledInFullscreenApp', 'Settings.EdgeScrollFull', 1),
      // No capture of the cursor: a page cannot lock the pointer for the game.
    ],
  },
  {
    title: 'Settings.Interface',
    left: [
      { kind: 'language' },
      choice('RenderFpsFontSize', 'Settings.FpsCounter', hudText, 8),
      choice('SystemTimeFontSize', 'Settings.Clock', hudText, 8),
      choice('GameTimeFontSize', 'Settings.GameTime', hudText, 8),
    ],
    right: [
      choice('PlayerInfoListFontSize', 'Settings.PlayerList', hudText, 8, 'Settings.PlayerListNote'),
      choice('SuperweaponTimers', 'Settings.SuperweaponTimers', named([0, 'Settings.SuperweaponNearest'], [1, 'Settings.SuperweaponTiles']), 0,
        'Settings.SuperweaponTimersNote'),
      toggle('ShowMoneyPerMinute', 'Settings.MoneyPerMinute', 0),
      toggle('LanguageFilter', 'Settings.LanguageFilter', 1),
    ],
  },
  {
    // Control Bar Pro of TheSuperHackers (GeneralsControlBar, MIT), the lobby's own: the engine starts again with the patch
    // and its archives (controlBar.ts, App.tsx). Its pictures are of the add-on's screenshots, the same moment of a match.
    title: 'Settings.ControlBar',
    left: [{
      ...choice('ControlBar', 'Settings.ControlBarLook', named([0, 'Settings.ControlBarOriginal'], [1, 'Settings.ControlBarPro']), 0, 'Settings.ControlBarNote'),
      pictures: { 0: originalBar, 1: proBar },
      credit: { text: 'Settings.ControlBarCredit', url: 'https://github.com/TheSuperHackers/GeneralsControlBar' },
    }],
    right: [
      { ...choice('ControlBarSize', 'Settings.ControlBarSize', controlBarSizes, 0, 'Settings.ControlBarSizeNote'), requires: { key: 'ControlBar', value: 1 } },
    ],
  },
  {
    // The keys of the buttons of the control bar, a section of their own: the game's own, a scheme of
    // GenPatcher's or the player's own over one of them, which the engine marks in the player's texts
    // at once (HotkeySchemes.h); the lobby keeps the choice, and a mod runs with its own keys. The page is the editor of
    // the keys (HotkeyEditor.tsx) across the panel, the choice of the scheme over it.
    title: 'Settings.HotkeysTitle',
    left: [choice('HotkeyScheme', 'Settings.HotkeyScheme', hotkeySchemes, 0)],
    right: [],
    wide: 'hotkeys',
  },
  {
    // The pad, which plays the match in the browser and in the native client (engine GameClient/Gamepad.h): the game keeps
    // its settings (Options.ini) and takes them at once. Its layout goes under them.
    title: 'Settings.GamepadTitle',
    left: [
      toggle('GamepadOn', 'Settings.GamepadOn', 1),
      slider('GamepadCursorSpeed', 'Settings.GamepadCursorSpeed', 1, 10, 1, 5),
      slider('GamepadCameraSpeed', 'Settings.GamepadCameraSpeed', 1, 10, 1, 5),
    ],
    right: [
      slider('GamepadDeadZone', 'Settings.GamepadDeadZone', 5, 30, 1, 15),
      toggle('GamepadInvertCamera', 'Settings.GamepadInvertCamera', 0),
      toggle('GamepadSwapAB', 'Settings.GamepadSwapAB', 0),
    ],
    wide: 'gamepad',
  },
  {
    title: 'Settings.WindowAndCamera',
    // The resolution, full screen and opening the game window again of the left column are not in the
    // browser, so the camera and the motion move to it from the right, rather than leave half the page empty.
    left: [
      choice('CameraHeight', 'Settings.Camera',
        () => [100, 150, 200, 250, 300].map((p) => ({ value: p, name: p === 100 ? t('Settings.CameraOriginal') : f('Settings.CameraPercent', p) })), 300, 'Settings.CameraNote'),
      choice('MatchFps', 'Settings.MatchFps',
        () => [60, 120, 144, 165, 240, 0].map((fps) => ({ value: fps, name: fps === 0 ? t('Settings.NoLimit') : String(fps) })), 0, 'Settings.MatchFpsNote'),
      toggle('SmoothMotion', 'Settings.SmoothMotion', 1, 'Settings.SmoothMotionNote'),
    ],
    right: [{ kind: 'fullscreen' }],
  },
  { title: 'Settings.GameFiles', left: [{ kind: 'gamefiles' }], right: [] },
  { title: 'Settings.Benchmark', left: [{ kind: 'benchmark' }], right: [] },
  { title: 'Settings.Report', left: [{ kind: 'report' }], right: [] },
];

const isSetting = (item: Item): item is Setting => item.kind !== 'report' && item.kind !== 'fullscreen' && item.kind !== 'gamefiles' && item.kind !== 'benchmark'
  && item.kind !== 'language';

/** Every setting in the order of the page: the dictionary to the game keeps it, the detail level before the details. */
const allSettings: Setting[] = sections.flatMap((section) => [...section.left, ...section.right].filter(isSetting));

/** The keys of the picture section, which the browser and the native client each keep for themselves in the account. */
const PICTURE = new Set(sections.filter((section) => section.title === 'Settings.Picture')
  .flatMap((section) => [...section.left, ...section.right].filter(isSetting).map((item) => item.key)));

/** The choice of the value, or the closest one for a value the list does not have. */
function nearest(choices: Choice[], value: number): number {
  let best = choices[0];
  for (const option of choices) {
    if (option.value === value)
      return value;
    if (Math.abs(option.value - value) < Math.abs(best.value - value))
      best = option;
  }
  return best.value;
}

/** The value as the control holds it: a toggle is 1 or 0, a slider stays in its range, a choice is one of its list. */
function normal(item: Setting, value: number): number {
  switch (item.kind) {
    case 'toggle':
      return value !== 0 ? 1 : 0;
    case 'slider':
      return Math.min(item.max, Math.max(item.min, Math.round(value)));
    case 'choice':
      return nearest(item.choices(), value);
  }
}

/** What the lobby keeps, by the keys the game knows them by. */
const lobbyKept = () => clientSettings.pageValues();

function keepInLobby(values: Record<string, number>) {
  clientSettings.keepPageValues(values);
}

/** The dictionary of the page as it goes to the game: the hotkey scheme as the game the engine runs takes it. */
function forGame(values: Record<string, number>): Record<string, number> {
  const game = toGame(values);
  if (game.HotkeyScheme !== undefined)
    game.HotkeyScheme = engineHotkeyScheme(game.HotkeyScheme);
  return game;
}

/** The page opens on what the game uses, and on what the lobby keeps for its own settings. */
function initialValues(settings: Record<string, number>): Record<string, number> {
  const kept = lobbyKept();
  const values: Record<string, number> = {};
  for (const item of allSettings)
    values[item.key] = normal(item, kept[item.key] ?? settings[item.key] ?? item.fallback);
  return values;
}

/** The settings in the player's account (accountSettings.ts), through the lobby, saved on the window's clock. */
const account = new AccountSettings({
  login: () => lobby.get().me?.login ?? '',
  getSettings: () => lobby.getSettings(),
  saveSettings: (settings) => lobby.saveSettings(settings),
  setTimeout: (work, ms) => window.setTimeout(work, ms),
  clearTimeout: (timer) => window.clearTimeout(timer),
}, PICTURE, PLATFORM, BROWSER_KEYS);

const itemOf = new Map(allSettings.map((item) => [item.key, item]));

/** The values of the page into the player's account, a moment after the last change. */
function saveToAccount(values: Record<string, number>) {
  account.save(values);
}

/**
 * Once the game of a signed-in player is up: the settings of their account go to the game and the lobby, where they
 * differ from what this browser has (fromGame, what the game sent). An account without any gets this browser's, and a
 * platform without a picture of its own gets the defaults of the platform (accountSettings.ts DEFAULTS: the camera at
 * 300%, Medium in the browser, Very High in the native client), which then go to the account. False when the account
 * could not be asked, to try again.
 */
export async function syncAccountSettings(login: string, fromGame: Record<string, number>): Promise<boolean> {
  const here = initialValues(fromGame);
  const values = await account.sync(login, here, (key, value) => {
    const item = itemOf.get(key);
    return item ? normal(item, value) : value;
  });
  if (!values)
    return false;
  if (allSettings.every((item) => values[item.key] === here[item.key]))
    return true;
  keepInLobby(values);
  frontend.applySettings(forGame(values));
  return true;
}

/** SettingsView over the match: opened from its menu, the way back goes to the game. */
export function Settings({ settings, onApply, onBack }: {
  settings: Record<string, number>;
  onApply: (settings: Record<string, number>) => void;
  onBack: () => void;
}) {
  const game = useEngine();
  const [section, setSection] = useState(0);
  const [values, setValues] = useState(() => initialValues(settings));
  // The values and the callback of the moment, for the timer that sends them and for the page closing.
  const current = useRef(values);
  const apply = useRef(onApply);
  apply.current = onApply;
  const timer = useRef(0);
  const loaded = useRef(settings);

  /** Sends the whole dictionary, if anything changed since the last time. */
  const flush = useCallback(() => {
    if (!timer.current)
      return;
    window.clearTimeout(timer.current);
    timer.current = 0;
    apply.current(forGame(current.current));
    saveToAccount(current.current);
  }, []);

  // Esc closes the page from MatchOverlay, without the button: what changed last still goes to the game.
  useEffect(() => flush, [flush]);

  // The renderer that the lobby keeps may change without the page: WebGPU that did not start in this browser leaves
  // WebGL 2 (engine.ts keepRenderer). The page shows what draws, without keeping it as a choice or sending anything.
  const keptRenderer = useSyncExternalStore(clientSettings.subscribe, () => clientSettings.pageValues().Renderer);
  useEffect(() => {
    if (current.current.Renderer === undefined || current.current.Renderer === keptRenderer)
      return;
    const next = { ...current.current, Renderer: keptRenderer };
    current.current = next;
    setValues(next);
  }, [keptRenderer]);

  // The game sent what it uses now, after a change: a detail level sets the details. The page shows it
  // without sending it back, and without saving it in the lobby, as Load on the desktop.
  useEffect(() => {
    if (settings === loaded.current)
      return;
    loaded.current = settings;
    let next: Record<string, number> | null = null;
    for (const item of allSettings) {
      const value = settings[item.key];
      if (value !== undefined && value !== (next ?? current.current)[item.key])
        next = { ...(next ?? current.current), [item.key]: normal(item, value) };
    }
    if (next) {
      current.current = next;
      setValues(next);
    }
  }, [settings]);

  const change = (item: Setting, value: number) => {
    const next = { ...current.current, [item.key]: normal(item, value) };
    current.current = next;
    setValues(next);
    if (LOBBY_KEYS.has(item.key))
      keepInLobby(next);
    window.clearTimeout(timer.current);
    timer.current = window.setTimeout(flush, APPLY_DELAY);
  };

  const back = () => {
    flush();
    onBack();
  };

  const shown = sections[section];
  const custom = values.StaticGameLOD === CUSTOM_DETAIL;

  return (
    <div className="settings">
      <div className="stack" style={{ gap: 6 }}>
        <span className="label" style={{ fontSize: 16 }}>{t('Settings.Title')}</span>
        <span className="muted">{t('Settings.Subtitle')}</span>
        {game.nativeUserData && (
          <span className="faint" style={{ fontSize: 14 }}>
            {game.nativeUserDataInGame ? t('Settings.KeptInGameFolder') : t('Settings.KeptOutsideGameFolder')}
            <code>{game.nativeUserData}</code>
          </span>
        )}
      </div>

      <div className="settings-body">
        <nav className="card settings-sections" data-pad-tabs>
          {sections.map((s, i) => (
            <button key={s.title} className={'settings-section' + (i === section ? ' active' : '')} onClick={() => setSection(i)}>{t(s.title)}</button>
          ))}
        </nav>
        <section className="card settings-panel">
          {/* Another section starts at its top */}
          {shown.wide === 'hotkeys' ? (
            <div key={section} className="settings-scroll hk-page">
              <HotkeyEditor scheme={values.HotkeyScheme}
                schemeChoice={shown.left.filter(isSetting).map((item) => (
                  <SettingRow key={item.key} item={item} value={values[item.key]} onChange={(value) => change(item, value)} enabled />
                ))}
                onCustom={() => {
                  const item = itemOf.get('HotkeyScheme');
                  if (item)
                    change(item, CUSTOM_HOTKEYS);
                }} />
            </div>
          ) : (
          <div key={section} className="settings-scroll">
            <div className="settings-columns">
              {[shown.left, shown.right].map((column, c) => (
                <div key={c} className="stack" style={{ gap: 22, minWidth: 0 }}>
                  {column.map((item) => isSetting(item)
                    ? <SettingRow key={item.key} item={item} value={values[item.key]} onChange={(value) => change(item, value)}
                      enabled={(!item.detail || custom) && (!item.requires || values[item.requires.key] === item.requires.value)} />
                    : item.kind === 'language' ? <LanguageSetting key="language" />
                    : item.kind === 'fullscreen' ? <FullScreen key="fullscreen" /> : item.kind === 'gamefiles' ? <GameFilesSetting key="gamefiles" />
                      : item.kind === 'benchmark' ? <BenchmarkSetting key="benchmark" /> : <ReportProblem key="report" />)}
                </div>
              ))}
            </div>
            {shown.wide === 'gamepad' && <GamepadLayout swapAB={values.GamepadSwapAB === 1} />}
          </div>
          )}
        </section>
      </div>

      <div className="row" style={{ gap: 24 }}>
        <span className="faint grow key-hint">{t('Hint.EscBack')}</span>
        <button className="btn primary" style={{ width: 320, height: 60 }} onClick={back}>{t('Common.BackToGame')}</button>
      </div>
    </div>
  );
}

/** The language of the lobby and the site, which share it; the game itself keeps its own. */
function LanguageSetting() {
  const language = useSyncExternalStore(languageStore.subscribe, languageStore.get);
  return (
    <div className="stack" style={{ gap: 6 }}>
      <span>{t('Settings.LanguageLabel')}</span>
      <div className="language-grid" role="radiogroup" aria-label={t('Settings.LanguageLabel')}>
        {LANGUAGES.map((l) => (
          <button type="button" key={l.code} role="radio" aria-checked={l.code === language} className={'language-option' + (l.code === language ? ' on' : '')}
            onClick={() => void setLanguage(l.code).catch(() => lobby.showNotice(t('Settings.LanguageFailed')))}>
            <img className="flag" src={`/flags/${l.flag}.svg`} alt="" width={24} height={18} />
            <span lang={l.code} dir={l.rtl ? 'rtl' : 'ltr'}>{l.name}</span>
          </button>
        ))}
      </div>
      <span className="settings-note">{t('Settings.LanguageNote')}</span>
    </div>
  );
}

function SettingRow({ item, value, enabled, onChange }: { item: Setting; value: number; enabled: boolean; onChange: (value: number) => void }) {
  const note = item.note ? <span className="settings-note">{t(item.note)}</span> : null;
  switch (item.kind) {
    case 'slider': {
      // The filled part of the track ends under the middle of the thumb, which travels its width less.
      const fill = { '--fill': (value - item.min) / (item.max - item.min) } as CSSProperties;
      return (
        <div className="stack" style={{ gap: 2 }}>
          <div className="row" style={{ justifyContent: 'space-between', gap: 12 }}>
            <span>{t(item.label)}</span>
            <span className="muted">{value}</span>
          </div>
          <input type="range" className="slider" style={fill} min={item.min} max={item.max} step={item.step} value={value} disabled={!enabled}
            aria-label={t(item.label)} onChange={(e) => onChange(Number(e.target.value))} />
          {note}
        </div>
      );
    }
    case 'toggle':
      return (
        <div className="stack" style={{ gap: 2 }}>
          <label className={'check' + (value ? ' on' : '') + (enabled ? '' : ' disabled')}>
            <input type="checkbox" checked={value !== 0} disabled={!enabled} onChange={(e) => onChange(e.target.checked ? 1 : 0)} />{t(item.label)}
          </label>
          {note && <div style={{ marginInlineStart: 28 }}>{note}</div>}
        </div>
      );
    case 'choice':
      return (
        <div className="stack" style={{ gap: 6 }}>
          <span>{t(item.label)}</span>
          {item.pictures
            ? <PictureChoice label={t(item.label)} value={value} disabled={!enabled} onChange={onChange} options={item.choices()} pictures={item.pictures} />
            : <Segmented label={t(item.label)} value={value} disabled={!enabled} onChange={onChange}
              options={item.choices().map((option) => ({ value: option.value, label: option.name }))} />}
          {note}
          {item.credit && (
            <span className="settings-note"><a href={item.credit.url} target="_blank" rel="noreferrer">{t(item.credit.text)}</a></span>
          )}
        </div>
      );
  }
}

/**
 * A choice by pictures, each over its name, as a group of radio buttons: the arrows take the next or the one before. The
 * control bar shows so, by the bottom of the same moment of a match with each bar.
 */
function PictureChoice({ label, value, options, pictures, disabled, onChange }: {
  label: string;
  value: number;
  options: Choice[];
  pictures: Record<number, string>;
  disabled: boolean;
  onChange: (value: number) => void;
}) {
  const onKey = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(event.key))
      return;
    event.preventDefault();
    const rtl = document.documentElement.dir === 'rtl';
    const forward = event.key === 'ArrowDown' || (event.key === 'ArrowRight' && !rtl) || (event.key === 'ArrowLeft' && rtl);
    const at = options.findIndex((option) => option.value === value);
    const next = (at + (forward ? 1 : -1) + options.length) % options.length;
    onChange(options[next].value);
    event.currentTarget.querySelectorAll<HTMLButtonElement>('button')[next]?.focus();
  };
  return (
    <div role="radiogroup" aria-label={label} className="picture-choice" onKeyDown={onKey}>
      {options.map((option) => {
        const on = option.value === value;
        return (
          <button type="button" key={option.value} role="radio" aria-checked={on} tabIndex={on ? 0 : -1} data-value={option.value} disabled={disabled}
            className={'picture-option' + (on ? ' on' : '')} onClick={() => !on && onChange(option.value)}>
            <img src={pictures[option.value]} alt="" width={420} height={70} />
            <span>{option.name}</span>
          </button>
        );
      })}
    </div>
  );
}

/** Full screen of the browser, as F11; the game takes the size of the screen with it. */
/**
 * The full screen: the browser's; in the native client the shell's window (setFullscreen), never the page's own request,
 * on which WebKitGTK of the Linux app aborts; none under a shell without that call (clientRule.ts).
 */
const FULLSCREEN = fullscreenOf({ native: !!nativeShell, shellFullscreen: typeof nativeShell?.setFullscreen === 'function' });

function FullScreen() {
  const [on, setOn] = useState(() => (FULLSCREEN === 'shell' ? nativeShell?.fullscreen === true : !!document.fullscreenElement));
  useEffect(() => {
    if (FULLSCREEN === 'shell') {
      const changed = (event: Event) => setOn(((event as CustomEvent).detail as { on?: boolean } | undefined)?.on ?? nativeShell?.fullscreen === true);
      nativeShell!.addEventListener('fullscreen', changed);
      return () => nativeShell!.removeEventListener('fullscreen', changed);
    }
    const changed = () => setOn(!!document.fullscreenElement);
    document.addEventListener('fullscreenchange', changed);
    return () => document.removeEventListener('fullscreenchange', changed);
  }, []);
  if (FULLSCREEN === 'hidden')
    return null;
  const toggle = (wanted: boolean) => {
    if (FULLSCREEN === 'shell')
      void nativeShell!.setFullscreen!(wanted).then((reached) => setOn(reached), () => {});
    else if (wanted)
      void document.documentElement.requestFullscreen?.().catch(() => {});
    else if (document.fullscreenElement)
      void document.exitFullscreen().catch(() => {});
  };
  return (
    <div className="stack" style={{ gap: 2 }}>
      <label className={'check' + (on ? ' on' : '')}>
        <input type="checkbox" checked={on} onChange={(e) => toggle(e.target.checked)} />{t('Settings.FullScreen')}
      </label>
      <div style={{ marginInlineStart: 28 }}><span className="settings-note">{t('Settings.FullScreenNote')}</span></div>
    </div>
  );
}

/** The report of the desktop sends the logs of the client and the game; the browser has no way to send them yet. */
/** The benchmark: the recorded melee of about 4000 units that this client draws for two minutes, measured. */
function BenchmarkSetting() {
  const game = useEngine();
  // Again as the games of the lobby come (gameOf).
  useLobby();
  useSyncExternalStore(gameSync.subscribe, gameSync.getBench);
  const [detail, setDetail] = useState('');
  const [chosen, setChosen] = useState('');
  const [copied, setCopied] = useState(false);
  const run = game.benchmark;
  const preparing = !!gameSync.getBench();
  const running = !!run?.running || preparing;
  const progress = run?.progress ?? null;
  const result = run?.result ?? null;
  const error = run?.error ?? '';
  // The games with a recording of their own (BENCHMARKS) that this client plays: a game without one has no benchmark.
  const games = Object.keys(BENCHMARKS).map(gameOf).filter((g) => runsHere(g) && g.status !== 'soon' && (g.status !== 'download' || !!g.index));
  if (!engine.canBenchmark || games.length === 0)
    return <p className="muted">{t('Settings.NoBenchmark')}</p>;
  const gameId = [chosen, engine.game.id].find((id) => games.some((g) => g.id === id)) ?? games[0].id;
  const start = async () => {
    setCopied(false);
    const info = gameOf(gameId);
    gameSync.startBench(info.id, detail || undefined);
    // A mod comes first where this browser keeps it, within this click (the folder's permission); the shell of the native
    // client gets it as the engine switches to it.
    if (info.status === 'download' && !nativeShell && !inBrowser(info) && !(await getMod(info)))
      gameSync.cancelBench();
  };
  return (
    <div className="stack" style={{ gap: 14, maxWidth: 640 }}>
      <span className="muted">{t('Settings.BenchmarkNote')}</span>
      {games.length > 1 && (
        <div className="stack" style={{ gap: 6 }}>
          <span>{t('Settings.BenchmarkGame')}</span>
          <GamePicker label={t('Settings.BenchmarkGame')} value={gameId} onChange={(id) => !running && setChosen(id)} inline labelAbove
            games={games.map((g) => ({ id: g.id, name: g.name, swatch: g.colors.swatch, icon: gameIcon(g), words: [g.tag], note: '' }))} />
        </div>
      )}
      <div className="stack" style={{ gap: 6 }}>
        <span>{t('Settings.Detail')}</span>
        <Segmented label={t('Settings.Detail')} value={detail} disabled={running} onChange={setDetail}
          options={[{ value: '', label: t('Settings.BenchmarkOwnDetail') }, { value: 'low', label: t('Settings.Low') },
            { value: 'medium', label: t('Settings.Medium') }, { value: 'high', label: t('Settings.High') }, { value: 'veryhigh', label: t('Settings.BenchmarkVeryHigh') }]} />
      </div>
      <button className="btn primary" style={{ height: 48, alignSelf: 'flex-start' }} disabled={running || game.state !== 'ready'} onClick={() => void start()}>
        {running ? t('Settings.BenchmarkRunning') : t('Settings.BenchmarkRun')}
      </button>
      {running && progress && <span className="muted">{f('Settings.BenchmarkProgress', Math.round(progress.seconds), Math.round(progress.of), Math.round(progress.fps))}</span>}
      {result && (
        <div className="card stack" style={{ gap: 8, padding: 16 }}>
          <span className="h3">{f('Settings.BenchmarkFps', result.fps)}</span>
          <span className="muted">{f('Settings.BenchmarkSummary', result.low1, result.low01, detailText(result.detail), result.renderer, result.width, result.height)}</span>
          <span className="faint" style={{ overflowWrap: 'anywhere' }}>{result.text}</span>
          <button className="btn secondary small" style={{ alignSelf: 'flex-start' }} onClick={() => void engine.copyBenchmark().then(() => setCopied(true))}>
            {copied ? t('Settings.BenchmarkCopied') : t('Settings.BenchmarkCopy')}
          </button>
        </div>
      )}
      {error && <span className="settings-note" style={{ color: 'var(--bad)' }}>{f('Settings.BenchmarkFailed', error)}</span>}
      {!running && run?.stopped && <span className="settings-note">{t('Settings.BenchmarkStopped')}</span>}
    </div>
  );
}

/** Minutes and seconds, as 1:05. */
function clock(seconds: number) {
  return `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`;
}

/** Over the game while the benchmark plays: the time left, the frames a second now, and a way out. */
export function BenchmarkStrip() {
  const game = useEngine();
  const run = game.benchmark;
  if (!run?.running)
    return null;
  const progress = run.progress;
  const left = progress ? Math.max(0, Math.ceil(progress.of - progress.seconds)) : null;
  const text = run.stopped ? t('Settings.BenchmarkStopping')
    : left === null ? t('Settings.BenchmarkLoading')
      : left === 0 ? t('Settings.BenchmarkFinishing')
        : f('Settings.BenchmarkLeft', clock(left), Math.round(progress!.fps));
  return (
    <div className="pause-strip over-game bench-strip" role="status">
      <span>{text}</span>
      {engine.canStopBenchmark && !run.stopped && left !== 0 && (
        <button className="btn secondary small" onClick={() => engine.stopBenchmark()}>{t('Settings.BenchmarkStop')}</button>
      )}
    </div>
  );
}

/** A report of a problem: what the player says, with the log of the game in this tab. */
function ReportProblem() {
  const [text, setText] = useState('');
  const [state, setState] = useState<'idle' | 'sending' | 'sent' | 'failed'>('idle');
  async function send() {
    setState('sending');
    setState((await engine.reportProblem(text.trim())) ? 'sent' : 'failed');
  }
  return (
    <div className="stack" style={{ gap: 12, maxWidth: 640 }}>
      <span className="muted">{t('Settings.ReportNote')}</span>
      <textarea className="input" style={{ minHeight: 140, padding: 10, resize: 'vertical' }} maxLength={2000} value={text}
        onChange={(e) => { setText(e.target.value); setState('idle'); }} />
      <button className="btn primary" style={{ height: 48, alignSelf: 'flex-start' }} disabled={state === 'sending' || text.trim().length === 0}
        onClick={() => void send()}>{state === 'sending' ? t('Settings.ReportSending') : t('Settings.ReportSend')}</button>
      {state === 'sent' && <span className="good">{t('Settings.ReportSent')}</span>}
      {state === 'failed' && <span className="settings-note" style={{ color: 'var(--bad)' }}>{t('Settings.ReportFailed')}</span>}
    </div>
  );
}
