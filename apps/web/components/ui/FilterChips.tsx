"use client";

import styles from "./FilterChips.module.css";

export interface FilterChip<K extends string = string> {
  key: K;
  label: string;
  count?: number;
  /** Optional `data-testid` of the chip's button. */
  testId?: string;
}

/**
 * CSPHUB-UI-02: mutually exclusive filter chips with their count ("Por renovar 3"). A group of toggle buttons with
 * aria-pressed; exactly one is pressed.
 */
export function FilterChips<K extends string>({ chips, value, onChange, label }: {
  chips: FilterChip<K>[]; value: K; onChange: (key: K) => void; label: string;
}) {
  return (
    <div role="group" aria-label={label} className={styles.chips}>
      {chips.map((c) => (
        <button key={c.key} type="button" className={styles.chip} aria-pressed={c.key === value} onClick={() => onChange(c.key)}
          data-testid={c.testId}>
          {c.label}
          {c.count != null && <>{" "}<span className={styles.count}>{c.count}</span></>}
        </button>
      ))}
    </div>
  );
}
