import { Button, Flex, Typography } from 'antd';
import { useTranslation } from 'react-i18next';

/**
 * The 32 permanent teeth in FDI notation, as the dentist faces the patient: the patient's right side
 * (quadrants 1 and 4) on the viewer's left, the left side (quadrants 2 and 3) on the viewer's right.
 */
export const upperJaw: readonly (readonly number[])[] = [
  [18, 17, 16, 15, 14, 13, 12, 11],
  [21, 22, 23, 24, 25, 26, 27, 28],
];

export const lowerJaw: readonly (readonly number[])[] = [
  [48, 47, 46, 45, 44, 43, 42, 41],
  [31, 32, 33, 34, 35, 36, 37, 38],
];

const toothSize = 30;

/**
 * Selects any number of permanent teeth (no primary teeth, no anatomy). Each tooth is a toggle button
 * (`aria-pressed`) labelled with its FDI number, so it works with the keyboard (Tab, Space, Enter)
 * and screen readers. The selection is informational: it never sets arch or quantity rules.
 */
export function FdiSelector({ value, onChange, disabled = false, label }: { value: readonly number[]; onChange: (teeth: number[]) => void; disabled?: boolean; label: string }) {
  const { t } = useTranslation();
  const selected = new Set(value);

  const toggle = (tooth: number) => {
    const next = new Set(selected);
    if (next.has(tooth)) {
      next.delete(tooth);
    } else {
      next.add(tooth);
    }

    onChange([...next].sort((a, b) => a - b));
  };

  const row = (jaw: readonly (readonly number[])[], jawLabel: string) => (
    <Flex align="center" gap={4} wrap={false} role="group" aria-label={jawLabel}>
      {jaw.map((quadrant, index) => (
        <Flex key={quadrant[0]} gap={2} wrap={false} style={index === 0 ? { borderRight: '2px solid #8c8c8c', paddingRight: 4 } : undefined}>
          {quadrant.map((tooth) => {
            const isSelected = selected.has(tooth);
            return (
              <Button
                key={tooth}
                size="small"
                type={isSelected ? 'primary' : 'default'}
                aria-pressed={isSelected}
                aria-label={t('orders.fdi.tooth', { tooth })}
                disabled={disabled}
                onClick={() => toggle(tooth)}
                style={{ width: toothSize, minWidth: toothSize, paddingInline: 0, fontVariantNumeric: 'tabular-nums' }}
              >
                {tooth}
              </Button>
            );
          })}
        </Flex>
      ))}
    </Flex>
  );

  return (
    <div role="group" aria-label={label}>
      <div style={{ overflowX: 'auto', paddingBottom: 4 }}>
        <div style={{ display: 'inline-block' }}>
          <Flex justify="space-between">
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {t('orders.fdi.patientRight')}
            </Typography.Text>
            <Typography.Text type="secondary" style={{ fontSize: 12 }}>
              {t('orders.fdi.patientLeft')}
            </Typography.Text>
          </Flex>
          <Flex vertical gap={4}>
            {row(upperJaw, t('orders.fdi.upper'))}
            {row(lowerJaw, t('orders.fdi.lower'))}
          </Flex>
        </div>
      </div>
      <Flex align="center" gap={8} wrap>
        <Typography.Text type="secondary" style={{ fontSize: 12 }}>
          {value.length === 0 ? t('orders.fdi.none') : t('orders.fdi.selected', { teeth: value.join(', ') })}
        </Typography.Text>
        {value.length > 0 && !disabled && (
          <Button size="small" type="link" onClick={() => onChange([])}>
            {t('orders.fdi.clear')}
          </Button>
        )}
      </Flex>
    </div>
  );
}
