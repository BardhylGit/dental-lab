import { isOpen } from './lifecycle';
import type { OrderStatus } from './ordersApi';

/** Business dates are Europe/Tirane calendar dates (D007 conventions, `BusinessCalendar` in the backend). */
const tiraneDate = new Intl.DateTimeFormat('en-CA', { timeZone: 'Europe/Tirane', year: 'numeric', month: '2-digit', day: '2-digit' });

/** Today's business date (yyyy-mm-dd) in Europe/Tirane, whatever the browser's time zone. */
export function businessToday(now: Date = new Date()): string {
  const parts = Object.fromEntries(tiraneDate.formatToParts(now).map((part) => [part.type, part.value]));
  return `${parts.year}-${parts.month}-${parts.day}`;
}

/** Past its due date and still in work; delivered and cancelled orders are never overdue. */
export function isOverdue(order: { readonly dueDate: string | null; readonly status: OrderStatus }, today: string): boolean {
  return order.dueDate !== null && isOpen(order.status) && order.dueDate < today;
}

/** A date-only value (yyyy-mm-dd) for display (dd.mm.yyyy); no time-zone conversion. */
export function formatDate(date: string | null): string {
  if (date === null) {
    return '';
  }

  const [year, month, day] = date.split('-');
  return year === undefined || month === undefined || day === undefined ? date : `${day}.${month}.${year}`;
}
