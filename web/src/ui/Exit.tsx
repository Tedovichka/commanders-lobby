import { engine } from '../engine';
import { t } from '../text';

/**
 * The way out of the native client, which runs in the full screen with no close button of its own: beside the account in
 * the top bar, and in a corner of the pages before the lobby. A match has its own in its menu, which asks first. The
 * browser has its tab, and shows none.
 */
export function ExitButton({ corner = false }: { corner?: boolean }) {
  if (!engine.canQuit)
    return null;
  return (
    <button className={'btn secondary small' + (corner ? ' exit-corner' : '')} onClick={() => engine.quit()}>{t('Nav.Exit')}</button>
  );
}
