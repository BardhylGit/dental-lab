/**
 * Material quantities in the UI (D006, T28/T29). The backend is the authority: it stores
 * `numeric(18,3)`, checks every quantity against the material's `quantityDecimals` (0–3) and never
 * rounds. The UI only reads what the user typed, exactly (text, no float arithmetic, no rounding), and
 * formats quantities the backend returned.
 */

/** Most decimals any unit allows. */
export const maxQuantityDecimals = 3;

/**
 * Largest whole part accepted in the UI: 12 digits plus 3 decimals keep every quantity exact as a JSON
 * number (the backend allows more, but larger values would lose precision in the browser).
 */
const maxWholeDigits = 12;

export type QuantityProblem = 'required' | 'format' | 'positive' | 'whole' | 'scale' | 'tooLarge';

export type QuantityInput = { readonly ok: true; readonly value: number } | { readonly ok: false; readonly reason: QuantityProblem };

/**
 * Reads a positive quantity typed by the user for a unit with `decimals` decimals ("." or "," as the
 * separator, no grouping, no sign: the direction of a movement is chosen separately). Too many decimals
 * are rejected, never rounded; trailing zeros are ignored ("2,50" with 1 decimal is 2.5). Zero is
 * refused unless `allowZero` (a material's minimum may be 0; a movement never is).
 */
export function parseQuantity(text: string, decimals: number, allowZero = false): QuantityInput {
  const trimmed = text.trim();
  if (trimmed.length === 0) {
    return { ok: false, reason: 'required' };
  }

  const match = /^(\d+)(?:[.,](\d+))?$/u.exec(trimmed);
  if (match === null) {
    return { ok: false, reason: trimmed.startsWith('-') ? 'positive' : 'format' };
  }

  const whole = match[1]!.replace(/^0+(?=\d)/u, '');
  const fraction = (match[2] ?? '').replace(/0+$/u, '');
  if (fraction.length > Math.min(decimals, maxQuantityDecimals)) {
    return { ok: false, reason: decimals === 0 ? 'whole' : 'scale' };
  }

  if (whole.length > maxWholeDigits) {
    return { ok: false, reason: 'tooLarge' };
  }

  if (!allowZero && /^0*$/u.test(whole) && fraction.length === 0) {
    return { ok: false, reason: 'positive' };
  }

  return { ok: true, value: Number(fraction.length === 0 ? whole : `${whole}.${fraction}`) };
}

const formatters = new Map<number, Intl.NumberFormat>();

/** A backend quantity as editable text (no grouping, "." as separator, at the unit's decimals); empty for null. */
export function quantityText(value: number | null | undefined, decimals: number): string {
  return value === null || value === undefined ? '' : value.toFixed(Math.max(0, Math.min(decimals, maxQuantityDecimals)));
}

/** A backend quantity at the unit's decimals, Albanian grouping and separator ("1 250,5"). */
export function formatQuantity(value: number, decimals: number): string {
  const scale = Math.max(0, Math.min(decimals, maxQuantityDecimals));
  let formatter = formatters.get(scale);
  if (formatter === undefined) {
    formatter = new Intl.NumberFormat('sq-AL', { minimumFractionDigits: scale, maximumFractionDigits: scale });
    formatters.set(scale, formatter);
  }

  return formatter.format(value);
}

/** A quantity with its unit ("2,5 kg"); a signed ledger quantity keeps its sign. */
export function quantityWithUnit(value: number, decimals: number, unit: string): string {
  return `${formatQuantity(value, decimals)} ${unit}`;
}

/**
 * Whether a batch has expired on the business date `today` (yyyy-mm-dd, Europe/Tirane): the day after
 * its expiry date. A batch is still usable on its expiry date. Expired batches are only marked; the
 * backend accepts movements for them (D017, T28).
 */
export function isExpired(expiryDate: string | null, today: string): boolean {
  return expiryDate !== null && expiryDate < today;
}
