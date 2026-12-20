import { Select } from 'antd';
import { useState } from 'react';
import { useOrdersQuery } from '../orders/ordersApi';
import { useDebounced } from './useDebounced';

export interface OrderChoice {
  readonly id: string;
  readonly number: string;
}

/**
 * The optional order of a StockOut (Orders.View), searched on the server by number or customer.
 * Cancelled orders are left out by the server before paging (`excludeCancelled`), so every order on the
 * page can be linked; the backend still refuses a cancelled one with `movement_order_cancelled`.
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
  const orders = useOrdersQuery({ page: 1, pageSize: 20, search, customerId: undefined, status: undefined, assigneeId: undefined, excludeCancelled: true });
  const choices = (orders.data?.items ?? []).map((order) => ({ value: order.id, label: `${order.number} · ${order.customer.name}`, number: order.number }));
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
