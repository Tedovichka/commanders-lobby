import { padName, padStyle, useGamepad, type PadStyle } from '../gamepad';
import { t } from '../text';

// The layout of the pad under its settings (Settings.tsx): what each button does in a match, as the engine has it
// (GameClient/Gamepad.cpp), with the names of the buttons of the pad that is connected.

const NAMES: Record<PadStyle, Record<string, string>> = {
  xbox: { A: 'A', B: 'B', X: 'X', Y: 'Y', LB: 'LB', RB: 'RB', LT: 'LT', RT: 'RT', View: 'View', Menu: 'Menu', L3: 'L3', R3: 'R3' },
  playstation: { A: '✕', B: '○', X: '□', Y: '△', LB: 'L1', RB: 'R1', LT: 'L2', RT: 'R2', View: 'Create', Menu: 'Options', L3: 'L3', R3: 'R3' },
};

/**
 * The rows of the layout: the buttons held together, by their places on an Xbox pad, another button that does the same
 * (or), and the words of what they do. The triggers are the buttons of the mouse, as A and B.
 */
const ROWS: { keys: string[]; or?: string; text: string }[] = [
  { keys: ['LS'], text: 'Gamepad.Cursor' },
  { keys: ['RS'], text: 'Gamepad.Camera' },
  { keys: ['LB', 'RS'], text: 'Gamepad.ZoomTurn' },
  { keys: ['A'], or: 'LT', text: 'Gamepad.Select' },
  { keys: ['B'], or: 'RT', text: 'Gamepad.Cancel' },
  { keys: ['X'], text: 'Gamepad.AttackMove' },
  { keys: ['Y'], text: 'Gamepad.SameUnits' },
  { keys: ['RB', 'A'], text: 'Gamepad.AddToSelection' },
  { keys: ['LB', 'A'], text: 'Gamepad.ForceAttack' },
  { keys: ['LB', 'B'], text: 'Gamepad.Stop' },
  { keys: ['LB', 'X'], text: 'Gamepad.AllArmy' },
  { keys: ['LB', 'Y'], text: 'Gamepad.IdleWorker' },
  { keys: ['Cross'], text: 'Gamepad.Teams' },
  { keys: ['LB', 'Cross'], text: 'Gamepad.Teams58' },
  { keys: ['RB', 'Cross'], text: 'Gamepad.AddTeam' },
  { keys: ['RB'], text: 'Gamepad.Buttons' },
  { keys: ['View'], text: 'Gamepad.Radar' },
  { keys: ['L3'], text: 'Gamepad.Base' },
  { keys: ['R3'], text: 'Gamepad.LastEvent' },
  { keys: ['LB', 'R3'], text: 'Gamepad.CameraReset' },
  { keys: ['Menu'], text: 'Gamepad.Menu' },
];

export function GamepadLayout({ swapAB }: { swapAB: boolean }) {
  const pad = useGamepad();
  const names = NAMES[padStyle(pad)];
  const name = (key: string) => {
    if (key === 'LS')
      return t('Gamepad.LeftStick');
    if (key === 'RS')
      return t('Gamepad.RightStick');
    if (key === 'Cross')
      return t('Gamepad.Cross');
    // With A and B swapped (a Nintendo pad), the button on the right clicks.
    const place = swapAB && key === 'A' ? 'B' : swapAB && key === 'B' ? 'A' : key;
    return names[place] ?? key;
  };
  return (
    <div className="stack pad-layout" style={{ gap: 12 }}>
      <span className={pad ? '' : 'faint'}>{pad ? padName(pad) : t('Gamepad.PressAButton')}</span>
      <div className="pad-rows">
        {ROWS.map((row) => (
          <div key={row.text + row.keys.join()} className="pad-row">
            <span className="pad-keys">
              {row.keys.map((key, i) => <span key={i}>{i > 0 && <span className="faint"> + </span>}<kbd>{name(key)}</kbd></span>)}
              {row.or && <span><span className="faint"> / </span><kbd>{name(row.or)}</kbd></span>}
            </span>
            <span>{t(row.text)}</span>
          </div>
        ))}
      </div>
    </div>
  );
}
