import { Select } from 'antd';
import { useState, type CSSProperties } from 'react';
import { useTranslation } from 'react-i18next';
import { useSuppliersQuery } from './inventoryApi';
import { useDebounced } from './useDebounced';

export interface SupplierChoice {
  readonly id: string;
  readonly name: string;
}

/**
 * A supplier searched on the server by name, one page of 20 at a time (Materials.View), so every
 * supplier can be found however many there are. `activeOnly` offers only active suppliers (assigning
 * one to a material); the current choice stays shown even when it isn't on the page (e.g. inactive).
 * `emptyLabel` adds a first option standing for "no supplier" (value undefined).
 */
export function SupplierPicker({
  id,
  value,
  onChange,
  activeOnly,
  emptyLabel,
  disabled = false,
  status,
  ariaLabel,
  style,
}: {
  id?: string;
  value: SupplierChoice | undefined;
  onChange: (supplier: SupplierChoice | undefined) => void;
  activeOnly: boolean;
  emptyLabel: string;
  disabled?: boolean;
  status?: 'error' | undefined;
  ariaLabel?: string;
  style?: CSSProperties;
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const search = useDebounced(typed);
  const suppliers = useSuppliersQuery({ page: 1, pageSize: 20, search, isActive: activeOnly ? true : undefined }, !disabled);
  const found = (suppliers.data?.items ?? []).map((supplier) => ({
    value: supplier.id,
    label: supplier.isActive ? supplier.name : `${supplier.name} (${t('inventory.inactive')})`,
    name: supplier.name,
  }));
  if (value !== undefined && !found.some((choice) => choice.value === value.id)) {
    found.unshift({ value: value.id, label: value.name, name: value.name });
  }

  const none = '';
  return (
    <Select<string>
      {...(id === undefined ? {} : { id })}
      {...(ariaLabel === undefined ? {} : { 'aria-label': ariaLabel })}
      value={value?.id ?? none}
      status={status}
      disabled={disabled}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      loading={suppliers.isFetching}
      style={style ?? { width: '100%' }}
      options={[{ value: none, label: emptyLabel }, ...found.map(({ value: supplierId, label }) => ({ value: supplierId, label }))]}
      onChange={(supplierId: string) => {
        const choice = found.find((candidate) => candidate.value === supplierId);
        onChange(choice === undefined ? undefined : { id: choice.value, name: choice.name });
      }}
    />
  );
}
