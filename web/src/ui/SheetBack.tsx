import { t } from '../text';

/** The way back from a card that covers its list on a phone; nowhere else (styles.css .sheet-back). */
export function SheetBack({ onClose }: { onClose: () => void }) {
  return (
    <button type="button" className="btn secondary icon sheet-back" aria-label={t('Common.Close')} title={t('Common.Close')} data-pad-back onClick={onClose}>
      <svg width="20" height="20" viewBox="0 0 20 20" fill="none" stroke="var(--text)" strokeWidth="2" strokeLinecap="round" strokeLinejoin="round" aria-hidden="true">
        <path d="M12.5,4 L6.5,10 L12.5,16" />
      </svg>
    </button>
  );
}
