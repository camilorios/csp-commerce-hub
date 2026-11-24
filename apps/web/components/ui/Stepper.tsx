"use client";

import { Check } from "lucide-react";
import { useTranslations } from "next-intl";
import styles from "./Stepper.module.css";

export type StepState = "done" | "current" | "pending";

export interface Step {
  key: string;
  label: string;
  state: StepState;
}

/** CSPHUB-UI-02: steps of a process; the current one has aria-current="step" and each state is also said in text. */
export function Stepper({ steps, label }: { steps: Step[]; label: string }) {
  const t = useTranslations("ui.stepper");
  return (
    <ol className={styles.stepper} aria-label={label}>
      {steps.map((s, i) => (
        <li key={s.key} className={`${styles.step} ${styles[s.state]}`} aria-current={s.state === "current" ? "step" : undefined}>
          <span className={styles.marker} aria-hidden="true">{s.state === "done" ? <Check size={14} /> : i + 1}</span>
          <span className={styles.text}>
            <span className={styles.label}>{s.label}</span>
            <span className={styles.state}>{t(s.state)}</span>
          </span>
        </li>
      ))}
    </ol>
  );
}

/** Marks every step before the first unfinished one as done, that one as current and the rest as pending. */
export function stepStates<K extends string>(keys: readonly K[], done: (key: K) => boolean): Record<K, StepState> {
  const out = {} as Record<K, StepState>;
  let found = false;
  for (const k of keys) {
    if (found) out[k] = "pending";
    else if (done(k)) out[k] = "done";
    else { out[k] = "current"; found = true; }
  }
  return out;
}
