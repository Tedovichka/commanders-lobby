import type { KeyboardEvent } from 'react';

export interface SegmentedOption<T> {
  value: T;
  label: string;
  title?: string;
  disabled?: boolean;
}

/**
 * A choice of a few, all of them in view: one press takes one, in place of a select of as few. A group
 * of radio buttons: the arrows take the next or the one before, past those that cannot be taken.
 */
export function Segmented<T extends string | number>({ label, value, options, onChange, disabled = false, compact = false }: {
  label: string;
  value: T;
  options: SegmentedOption<T>[];
  onChange: (value: T) => void;
  disabled?: boolean;
  /** Smaller, for a row of a table. */
  compact?: boolean;
}) {
  const onKey = (event: KeyboardEvent<HTMLDivElement>) => {
    if (!['ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown'].includes(event.key))
      return;
    event.preventDefault();
    const rtl = document.documentElement.dir === 'rtl';
    const forward = event.key === 'ArrowDown' || (event.key === 'ArrowRight' && !rtl) || (event.key === 'ArrowLeft' && rtl);
    const step = forward ? 1 : -1;
    const at = options.findIndex((o) => o.value === value);
    for (let i = 1; i <= options.length; ++i) {
      const next = options[(at + step * i + options.length * 2) % options.length];
      if (!next.disabled) {
        onChange(next.value);
        // The focus goes with the choice, as in a group of radio buttons.
        const buttons = event.currentTarget.querySelectorAll<HTMLButtonElement>('button');
        buttons[options.indexOf(next)]?.focus();
        return;
      }
    }
  };
  return (
    <div role="radiogroup" aria-label={label} className={'segmented' + (compact ? ' compact' : '')} onKeyDown={onKey}>
      {options.map((option) => {
        const on = option.value === value;
        return (
          <button type="button" key={String(option.value)} role="radio" aria-checked={on} tabIndex={on ? 0 : -1} data-value={String(option.value)}
            className={on ? 'on' : undefined} disabled={disabled || option.disabled} title={option.title}
            onClick={() => !on && onChange(option.value)}>
            {option.label}
          </button>
        );
      })}
    </div>
  );
}
