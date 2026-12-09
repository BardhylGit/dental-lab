import type { TFunction } from 'i18next';
import type { Currency } from '../customers/customersApi';

/** Decimal places per currency (D007): ALL 0, EUR 2. */
export const currencyScale: Readonly<Record<Currency, number>> = { ALL: 0, EUR: 2 };

/**
 * Largest whole part accepted in the UI: 12 digits keep every amount exact as a JSON number (the
 * backend's numeric(18,2) allows more, but larger values would lose precision in the browser).
 */
const maxWholeDigits = 12;

export type AmountInput = { readonly ok: true; readonly value: number | null } | { readonly ok: false; readonly reason: 'format' | 'scale' | 'negative' | 'tooLarge' };

/**
 * Reads a price typed by the user. Empty means "no price" (null), never zero; "0" is a real price.
 * Accepts "." or "," as decimal separator and no grouping. Values outside the currency scale are
 * rejected, never rounded.
 */
export function parseAmount(text: string, currency: Currency): AmountInput {
  const trimmed = text.trim();
  if (trimmed.length === 0) {
    return { ok: true, value: null };
  }

  if (trimmed.startsWith('-')) {
    return { ok: false, reason: 'negative' };
  }

  const match = /^(\d+)(?:[.,](\d+))?$/.exec(trimmed);
  if (match === null) {
    return { ok: false, reason: 'format' };
  }

  const whole = match[1]!.replace(/^0+(?=\d)/, '');
  const fraction = (match[2] ?? '').replace(/0+$/, '');
  if (fraction.length > currencyScale[currency]) {
    return { ok: false, reason: 'scale' };
  }

  if (whole.length > maxWholeDigits) {
    return { ok: false, reason: 'tooLarge' };
  }

  return { ok: true, value: Number(fraction.length === 0 ? whole : `${whole}.${fraction}`) };
}

/** The form rule of one price field: a valid amount of the currency, or empty (no price) unless required. */
export function amountRule(currency: Currency, t: TFunction, required = false) {
  return (value: string): true | string => {
    if (required && value.trim().length === 0) {
      return t('catalog.validation.amountRequired');
    }

    const parsed = parseAmount(value, currency);
    if (parsed.ok) {
      return true;
    }

    switch (parsed.reason) {
      case 'negative':
        return t('catalog.validation.amountNegative');
      case 'scale':
        return t(currency === 'ALL' ? 'catalog.validation.amountScaleALL' : 'catalog.validation.amountScaleEUR');
      case 'tooLarge':
        return t('catalog.validation.amountTooLarge');
      default:
        return t('catalog.validation.amountFormat');
    }
  };
}

/** The amount of a field the rule has already accepted (null for empty). */
export function amountOf(text: string, currency: Currency): number | null {
  const parsed = parseAmount(text, currency);
  return parsed.ok ? parsed.value : null;
}

/** A stored amount as editable text (no grouping, "." as separator); empty for a missing price. */
export function amountText(value: number | null | undefined, currency: Currency): string {
  return value === null || value === undefined ? '' : value.toFixed(currencyScale[currency]);
}

const formatters: Readonly<Record<Currency, Intl.NumberFormat>> = {
  ALL: new Intl.NumberFormat('sq-AL', { minimumFractionDigits: 0, maximumFractionDigits: 0 }),
  EUR: new Intl.NumberFormat('sq-AL', { minimumFractionDigits: 2, maximumFractionDigits: 2 }),
};

/** A backend amount for display, at the currency's scale with its code ("12 000 ALL", "125,50 EUR"). */
export function formatAmount(value: number, currency: Currency): string {
  return `${formatters[currency].format(value)} ${currency}`;
}
