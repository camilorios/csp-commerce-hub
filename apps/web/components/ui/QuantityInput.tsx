"use client";

import { useTranslations } from "next-intl";
import { useId, useState } from "react";

export type QuantityError = { key: "required" | "wholeNumbers" } | { key: "min"; min: number } | { key: "max"; max: number };

/** Error (a message of the `quantity` namespace) for a typed quantity, or null for a whole number within [min, max]. */
export function quantityError(text: string, min: number, max: number): QuantityError | null {
  if (text.trim() === "") return { key: "required" };
  if (!/^\d+$/.test(text.trim())) return { key: "wholeNumbers" };
  const n = Number(text);
  if (n < min) return { key: "min", min };
  if (n > max) return { key: "max", max };
  return null;
}

/**
 * Quantity field that lets the user type freely (Diagnóstico P0-03): the raw text is kept while editing and only
 * validated, never forced to the range on each keystroke. Valid values are reported through onChange; invalid text
 * reports null and shows an inline, announced error. Empty text on blur goes back to the last valid value.
 */
export function QuantityInput({ value, onChange, min = 1, max = 10_000, label, disabled }: {
  value: number;
  onChange: (value: number | null) => void;
  min?: number;
  max?: number;
  label: string;
  disabled?: boolean;
}) {
  const [text, setText] = useState(String(value));
  const [lastValue, setLastValue] = useState(value);
  const errorId = useId();
  const t = useTranslations("quantity");
  const common = useTranslations("common");

  // Follow external changes (e.g. after saving) without clobbering what the user is typing.
  if (value !== lastValue) {
    setLastValue(value);
    if (quantityError(text, min, max) === null) setText(String(value));
  }

  const error = quantityError(text, min, max);

  function update(next: string) {
    setText(next);
    onChange(quantityError(next, min, max) === null ? Number(next) : null);
  }

  function step(delta: number) {
    const current = error === null ? Number(text) : value;
    update(String(Math.min(max, Math.max(min, current + delta))));
  }

  function commit() {
    if (text.trim() === "") update(String(value));
  }

  return (
    <div className="quantity-input">
      <div className={`stepper ${error ? "invalid" : ""}`} role="group" aria-label={label}>
        <button type="button" aria-label={common("less")} disabled={disabled || (error === null && Number(text) <= min)} onClick={() => step(-1)}>−</button>
        <input
          inputMode="numeric"
          aria-label={label}
          value={text}
          disabled={disabled}
          aria-invalid={error !== null}
          aria-describedby={error ? errorId : undefined}
          onChange={(e) => update(e.target.value)}
          onBlur={commit}
          onKeyDown={(e) => { if (e.key === "Enter") commit(); }}
        />
        <button type="button" aria-label={common("more")} disabled={disabled || (error === null && Number(text) >= max)} onClick={() => step(1)}>+</button>
      </div>
      {error && <p id={errorId} className="field-error" role="alert">{t(error.key, error)}</p>}
    </div>
  );
}
