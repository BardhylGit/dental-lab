import { currencyScale } from '../catalog/money';
import type { Currency } from '../customers/customersApi';

/**
 * Exact arithmetic for the unsaved order preview only (T17): amounts become whole minor units
 * (BigInt), so no floating-point error accumulates. Unit prices already follow the currency scale,
 * so quantity × price needs no rounding (D007's away-from-zero rule never applies). Saved orders
 * always show the backend's stored line totals and total.
 */
export function toMinor(amount: number, currency: Currency): bigint {
  return BigInt(Math.round(amount * 10 ** currencyScale[currency]));
}

export function lineTotalMinor(quantity: number, unitPrice: number, currency: Currency): bigint {
  return BigInt(quantity) * toMinor(unitPrice, currency);
}

/** Back to a displayable amount; undefined when it can't be represented exactly. */
export function fromMinor(minor: bigint, currency: Currency): number | undefined {
  if (minor > BigInt(Number.MAX_SAFE_INTEGER)) {
    return undefined;
  }

  return Number(minor) / 10 ** currencyScale[currency];
}
