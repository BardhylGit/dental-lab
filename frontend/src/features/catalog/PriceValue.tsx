import { Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import type { Currency } from '../customers/customersApi';
import { formatAmount } from './money';

/**
 * One backend amount: the value at the currency's scale, "no price" for a missing one (null), and
 * "hidden" when the response carried no prices at all (undefined). A missing or hidden price is
 * never shown as zero; an explicit zero is shown as a price.
 */
export function PriceValue({ value, currency, missingText }: { value: number | null | undefined; currency: Currency; missingText?: string }) {
  const { t } = useTranslation();
  if (value === undefined) {
    return <Typography.Text type="secondary">{t('catalog.prices.hidden')}</Typography.Text>;
  }

  if (value === null) {
    return <Typography.Text type="secondary">{missingText ?? t('catalog.prices.missing')}</Typography.Text>;
  }

  return <span>{formatAmount(value, currency)}</span>;
}
