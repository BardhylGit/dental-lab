import { Link } from 'react-router';
import { useCan } from '../auth/AuthProvider';
import type { QuotationOrderReference } from './quotationsApi';

/** A linked order (source or converted): a link with Orders.View, otherwise its number only. */
export function OrderReference({ order }: { order: QuotationOrderReference }) {
  const canViewOrders = useCan()('Orders.View');
  return canViewOrders ? <Link to={`/orders/${order.id}`}>{order.number}</Link> : <span>{order.number}</span>;
}
