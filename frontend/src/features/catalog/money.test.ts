import i18n from 'i18next';
import { describe, expect, it } from 'vitest';
import { amountOf, amountRule, amountText, formatAmount, parseAmount } from './money';

describe('parseAmount', () => {
  it('reads an empty field as a missing price (null), never as zero', () => {
    expect(parseAmount('', 'ALL')).toEqual({ ok: true, value: null });
    expect(parseAmount('   ', 'EUR')).toEqual({ ok: true, value: null });
  });

  it('keeps an explicit zero as a real price', () => {
    expect(parseAmount('0', 'ALL')).toEqual({ ok: true, value: 0 });
    expect(parseAmount('0,00', 'EUR')).toEqual({ ok: true, value: 0 });
  });

  it('accepts whole lek and up to two euro decimals with "." or ","', () => {
    expect(parseAmount('1500', 'ALL')).toEqual({ ok: true, value: 1500 });
    expect(parseAmount('1500.00', 'ALL')).toEqual({ ok: true, value: 1500 });
    expect(parseAmount('12,5', 'EUR')).toEqual({ ok: true, value: 12.5 });
    expect(parseAmount(' 99.99 ', 'EUR')).toEqual({ ok: true, value: 99.99 });
    expect(parseAmount('007', 'ALL')).toEqual({ ok: true, value: 7 });
  });

  it('rejects values outside the currency scale instead of rounding them', () => {
    expect(parseAmount('10.5', 'ALL')).toEqual({ ok: false, reason: 'scale' });
    expect(parseAmount('1.234', 'EUR')).toEqual({ ok: false, reason: 'scale' });
    expect(parseAmount('0.001', 'EUR')).toEqual({ ok: false, reason: 'scale' });
  });

  it('rejects negatives, grouping, other text and amounts too large to stay exact', () => {
    expect(parseAmount('-1', 'ALL')).toEqual({ ok: false, reason: 'negative' });
    expect(parseAmount('1.234,50', 'EUR')).toEqual({ ok: false, reason: 'format' });
    expect(parseAmount('1 500', 'ALL')).toEqual({ ok: false, reason: 'format' });
    expect(parseAmount('12e3', 'ALL')).toEqual({ ok: false, reason: 'format' });
    expect(parseAmount('abc', 'EUR')).toEqual({ ok: false, reason: 'format' });
    expect(parseAmount('1234567890123', 'ALL')).toEqual({ ok: false, reason: 'tooLarge' });
    expect(parseAmount('999999999999.99', 'EUR')).toEqual({ ok: true, value: 999999999999.99 });
  });
});

describe('amount helpers', () => {
  const t = i18n.t.bind(i18n);

  it('explains each rejected amount in Albanian', () => {
    expect(amountRule('ALL', t)('10.5')).toBe('Çmimi në ALL duhet të jetë numër i plotë, jo negativ.');
    expect(amountRule('EUR', t)('1.234')).toBe('Çmimi në EUR mund të ketë deri në 2 shifra dhjetore dhe nuk mund të jetë negativ.');
    expect(amountRule('EUR', t)('-3')).toBe('Çmimi nuk mund të jetë negativ.');
    expect(amountRule('ALL', t)('1.000,5')).toBe('Shkruani një shumë pa ndarës mijëshesh, p.sh. 1500 ose 12,50.');
    expect(amountRule('ALL', t)('')).toBe(true);
    expect(amountRule('ALL', t, true)('')).toBe('Shkruani çmimin (0 është çmim i vlefshëm).');
    expect(amountRule('ALL', t, true)('0')).toBe(true);
  });

  it('converts between stored amounts and editable text without losing zero or null', () => {
    expect(amountOf('', 'ALL')).toBeNull();
    expect(amountOf('0', 'ALL')).toBe(0);
    expect(amountText(null, 'EUR')).toBe('');
    expect(amountText(undefined, 'EUR')).toBe('');
    expect(amountText(0, 'ALL')).toBe('0');
    expect(amountText(12.5, 'EUR')).toBe('12.50');
  });

  it('formats at the currency scale with the currency code, never converting', () => {
    expect(formatAmount(0, 'ALL')).toBe('0 ALL');
    expect(formatAmount(12.5, 'EUR')).toMatch(/^12,50 EUR$/);
    expect(formatAmount(1500, 'ALL')).toMatch(/^1\s?500 ALL$/u);
  });
});
