import { Select } from 'antd';
import { useEffect, useState, type CSSProperties } from 'react';
import { useTranslation } from 'react-i18next';
import { useCustomersQuery, useDentistsQuery, type Currency } from '../customers/customersApi';
import { useAssignableUsersQuery, type PartyReference } from './ordersApi';

/** Waits for typing to pause before searching on the server. */
function useDebounced(value: string, delay = 300): string {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}

export interface CustomerChoice {
  readonly id: string;
  readonly name: string;
  readonly defaultCurrency: Currency;
}

/** Active customers (Customers.View), searched on the server one page at a time. */
export function CustomerPicker({
  id,
  value,
  onChange,
  status,
  activeOnly = true,
  allowClear = false,
  placeholder,
  ariaLabel,
  style,
}: {
  id?: string;
  value: { id: string; name: string } | undefined;
  onChange: (customer: CustomerChoice | undefined) => void;
  status?: 'error' | undefined;
  activeOnly?: boolean;
  allowClear?: boolean;
  placeholder?: string;
  ariaLabel?: string;
  style?: CSSProperties;
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const search = useDebounced(typed);
  const customers = useCustomersQuery({ page: 1, pageSize: 20, search, isActive: activeOnly ? true : undefined, currency: undefined });
  const items = customers.data?.items ?? [];
  const options = items.map((customer) => ({ value: customer.id, label: customer.name }));
  if (value !== undefined && !options.some((option) => option.value === value.id)) {
    options.unshift({ value: value.id, label: value.name });
  }

  return (
    <Select<string>
      {...(id === undefined ? {} : { id })}
      {...(ariaLabel === undefined ? {} : { 'aria-label': ariaLabel })}
      value={value?.id}
      status={status}
      allowClear={allowClear}
      style={style}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      placeholder={placeholder ?? t('orders.lookup.customer')}
      loading={customers.isFetching}
      notFoundContent={customers.isError ? t('orders.lookup.failed') : t('orders.lookup.noCustomers')}
      options={options}
      onChange={(selected: string | undefined) => {
        if (selected === undefined) {
          onChange(undefined);
          return;
        }

        const customer = items.find((item) => item.id === selected);
        if (customer !== undefined) {
          onChange({ id: customer.id, name: customer.name, defaultCurrency: customer.defaultCurrency });
        }
      }}
    />
  );
}

/**
 * Active dentist contacts of the customer (Customers.View). A current dentist that was deactivated
 * since stays shown and selectable as it is, but isn't offered for new choices.
 */
export function DentistSelect({
  id,
  customerId,
  value,
  current,
  onChange,
  status,
}: {
  id: string;
  customerId: string | undefined;
  value: string;
  current?: PartyReference | null;
  onChange: (dentistId: string) => void;
  status?: 'error' | undefined;
}) {
  const { t } = useTranslation();
  const dentists = useDentistsQuery(customerId ?? '');
  const options = [{ value: '', label: t('orders.lookup.noDentist') }, ...(dentists.data ?? []).filter((dentist) => dentist.isActive).map((dentist) => ({ value: dentist.id, label: dentist.fullName }))];
  if (current !== null && current !== undefined && !options.some((option) => option.value === current.id)) {
    options.push({ value: current.id, label: current.name });
  }

  return (
    <Select<string>
      id={id}
      value={value}
      status={status}
      disabled={customerId === undefined}
      loading={dentists.isFetching}
      onChange={onChange}
      options={options}
    />
  );
}

/** Wrapper so the dentist list is only requested once a customer is chosen. */
export function DentistField(props: Parameters<typeof DentistSelect>[0]) {
  const { t } = useTranslation();
  return props.customerId === undefined ? <Select id={props.id} disabled value="" options={[{ value: '', label: t('orders.lookup.chooseCustomerFirst') }]} /> : <DentistSelect {...props} />;
}

/**
 * Active employees, including those without application access (GET /api/orders/assignable-users,
 * no Users.Manage needed). Already assigned employees stay listed even when deactivated since.
 */
export function AssigneePicker({
  id,
  value,
  onChange,
  mode = 'multiple',
  ariaLabel,
  placeholder,
  style,
}: {
  id?: string;
  value: readonly PartyReference[];
  onChange: (assignees: PartyReference[]) => void;
  mode?: 'multiple' | 'single';
  ariaLabel?: string;
  placeholder?: string;
  style?: CSSProperties;
}) {
  const { t } = useTranslation();
  const [typed, setTyped] = useState('');
  const search = useDebounced(typed);
  const users = useAssignableUsersQuery(search);
  const known = new Map(value.map((user) => [user.id, user.name]));
  for (const user of users.data?.items ?? []) {
    known.set(user.id, user.fullName);
  }

  const options = [...known].map(([userId, name]) => ({ value: userId, label: name }));
  const common = {
    ...(id === undefined ? {} : { id }),
    ...(ariaLabel === undefined ? {} : { 'aria-label': ariaLabel }),
    style,
    showSearch: { filterOption: false, onSearch: setTyped },
    placeholder: placeholder ?? t('orders.lookup.employee'),
    loading: users.isFetching,
    notFoundContent: users.isError ? t('orders.lookup.failed') : t('orders.lookup.noEmployees'),
    options,
  };

  if (mode === 'single') {
    return (
      <Select<string>
        {...common}
        allowClear
        value={value[0]?.id}
        onChange={(selected: string | undefined) => onChange(selected === undefined ? [] : [{ id: selected, name: known.get(selected) ?? '' }])}
      />
    );
  }

  return (
    <Select<string[]>
      {...common}
      mode="multiple"
      value={value.map((user) => user.id)}
      onChange={(selected) => onChange(selected.map((userId) => ({ id: userId, name: known.get(userId) ?? '' })))}
    />
  );
}
