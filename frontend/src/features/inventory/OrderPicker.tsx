import { Select } from 'antd';
import { useEffect, useState } from 'react';
import { useOrdersQuery } from '../orders/ordersApi';

export interface OrderChoice {
  readonly id: string;
  readonly number: string;
}

function useDebounced(value: string, delay = 300): string {
  const [debounced, setDebounced] = useState(value);
  useEffect(() => {
    const timer = setTimeout(() => setDebounced(value), delay);
    return () => clearTimeout(timer);
  }, [value, delay]);
  return debounced;
}

/**
 * The optional order of a StockOut (Orders.View), searched on the server by number or customer.
 * Cancelled orders are not offered (the backend refuses them with `movement_order_cancelled`).
 */
export function OrderPicker({
  id,
  value,
  onChange,
  placeholder,
}: {
  id?: string;
  value: OrderChoice | undefined;
  onChange: (order: OrderChoice | undefined) => void;
  placeholder?: string;
}) {
  const [typed, setTyped] = useState('');
  const search = useDebounced(typed);
  const orders = useOrdersQuery({ page: 1, pageSize: 20, search, customerId: undefined, status: undefined, assigneeId: undefined });
  const choices = (orders.data?.items ?? [])
    .filter((order) => order.status !== 'Cancelled')
    .map((order) => ({ value: order.id, label: `${order.number} · ${order.customer.name}`, number: order.number }));
  if (value !== undefined && !choices.some((choice) => choice.value === value.id)) {
    choices.unshift({ value: value.id, label: value.number, number: value.number });
  }

  return (
    <Select<string>
      {...(id === undefined ? {} : { id })}
      value={value?.id}
      showSearch={{ filterOption: false, onSearch: setTyped }}
      allowClear
      placeholder={placeholder}
      loading={orders.isFetching}
      style={{ width: '100%' }}
      options={choices.map(({ value: orderId, label }) => ({ value: orderId, label }))}
      onChange={(orderId: string | undefined) => {
        const choice = choices.find((candidate) => candidate.value === orderId);
        onChange(choice === undefined ? undefined : { id: choice.value, number: choice.number });
      }}
    />
  );
}
