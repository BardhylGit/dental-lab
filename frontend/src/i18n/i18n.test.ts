import dayjs from 'dayjs';
import { describe, expect, it } from 'vitest';
import sq from './sq.json';
import sqAudit from './sq.audit.json';
import sqDashboard from './sq.dashboard.json';
import sqInventory from './sq.inventory.json';
import sqPayments from './sq.payments.json';
import i18n, { defaultLanguage } from './index';
import sqAL from 'antd/locale/sq_AL';

function leaves(value: unknown, path = ''): [string, unknown][] {
  return typeof value === 'object' && value !== null
    ? Object.entries(value).flatMap(([key, child]) => leaves(child, path === '' ? key : `${path}.${key}`))
    : [[path, value]];
}

describe('localization', () => {
  it('uses Albanian as the default and fallback language', () => {
    expect(defaultLanguage).toBe('sq');
    expect(i18n.language).toBe('sq');
    expect(i18n.options.fallbackLng).toEqual(['sq']);
  });

  it('has a non-empty Albanian string for every key', () => {
    for (const [key, value] of leaves(sq)) {
      expect(typeof value, key).toBe('string');
      expect((value as string).trim().length, key).toBeGreaterThan(0);
      expect(i18n.exists(key), key).toBe(true);
    }
  });

  it('keeps the payment strings in their own module file, registered by the payment code', async () => {
    expect(Object.keys(sq)).not.toContain('payments');
    await import('../features/payments/translations');
    for (const [key, value] of leaves(sqPayments)) {
      expect(typeof value, key).toBe('string');
      expect((value as string).trim().length, key).toBeGreaterThan(0);
      expect(i18n.exists(key), key).toBe(true);
    }
  });

  it('keeps the inventory strings in their own module file, registered by the inventory code', async () => {
    expect(Object.keys(sq)).not.toContain('inventory');
    await import('../features/inventory/translations');
    for (const [key, value] of leaves(sqInventory)) {
      expect(typeof value, key).toBe('string');
      expect((value as string).trim().length, key).toBeGreaterThan(0);
      expect(i18n.exists(key), key).toBe(true);
    }
  });

  it('keeps the audit strings in their own module file, registered by the audit code', async () => {
    expect(Object.keys(sq)).not.toContain('audit');
    await import('../features/audit/translations');
    for (const [key, value] of leaves(sqAudit)) {
      expect(typeof value, key).toBe('string');
      expect((value as string).trim().length, key).toBeGreaterThan(0);
      expect(i18n.exists(key), key).toBe(true);
    }
  });

  it('keeps the dashboard strings in their own module file, registered by the dashboard code', async () => {
    expect(Object.keys(sq)).not.toContain('dashboard');
    await import('../features/dashboard/translations');
    for (const [key, value] of leaves(sqDashboard)) {
      expect(typeof value, key).toBe('string');
      expect((value as string).trim().length, key).toBeGreaterThan(0);
      expect(i18n.exists(key), key).toBe(true);
    }
  });

  it('interpolates values', () => {
    expect(i18n.t('errors.reference', { id: 'abc' })).toBe('Kodi i referencës: abc');
  });

  it('localizes dates and Ant Design components in Albanian', () => {
    expect(dayjs('2026-01-15').format('MMMM')).toBe('Janar');
    expect(sqAL.locale).toBe('sq');
    expect(sqAL.Pagination?.items_per_page).toBeTruthy();
  });
});
