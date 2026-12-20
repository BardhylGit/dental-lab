import { Select } from 'antd';
import { useEffect, useState, type CSSProperties } from 'react';
import { useTranslation } from 'react-i18next';
import { useStockQuery, type StockLine } from './inventoryApi';

function useDebounced(value: string, delay = 300): string {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}

/**
 * A material chosen from the stock list (Inventory.View), searched on the server one page at a time.
 * The stock line carries what a movement needs: unit, decimals, batch tracking, status and stock.
 * Inactive materials are listed (they may still give out what is left) and labelled.
 */
export function MaterialPicker({
  id,
  value,
  onChange,
  status,
  allowClear = false,
  placeholder,
  ariaLabel,
  style,
}: {
  id?: string;
  value: StockLine | undefined;
  onChange: (line: StockLine | undefined) => void;
  status?: 'error' | undefined;
  allowClear?: boolean;
  placeholder?: string;
  ariaLabel?: string;
  style?: CSSProperties;
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const search = useDebounced(typed);
  const stock = useStockQuery({ page: 1, pageSize: 20, search, categoryId: undefined, isActive: undefined, belowMinimum: undefined });
  const lines = stock.data?.items ?? [];
  const label = (line: StockLine) => `${line.material.code} · ${line.material.name}${line.isActive ? '' : ` (${t('inventory.inactive')})`}`;
  const options = lines.map((line) => ({ value: line.material.id, label: label(line) }));
  if (value !== undefined && !options.some((option) => option.value === value.material.id)) {
    options.unshift({ value: value.material.id, label: label(value) });
  }

  return (
    <Select<string>
      {...(id === undefined ? {} : { id })}
      {...(ariaLabel === undefined ? {} : { 'aria-label': ariaLabel })}
      value={value?.material.id}
      status={status}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      allowClear={allowClear}
      placeholder={placeholder}
      loading={stock.isFetching}
      style={style ?? { width: '100%' }}
      options={options}
      onChange={(materialId: string | undefined) => {
        if (materialId === undefined) {
          onChange(undefined);
          return;
        }

        onChange(lines.find((line) => line.material.id === materialId) ?? (value?.material.id === materialId ? value : undefined));
      }}
    />
  );
}
