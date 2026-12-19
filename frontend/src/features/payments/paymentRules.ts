import { parseAmount } from '../catalog/money';
import type { Currency } from '../customers/customersApi';
import { fromMinor, toMinor } from '../orders/previewMoney';

export type AllocationProblem = 'required' | 'format' | 'scale' | 'negative' | 'tooLarge' | 'positive' | 'exceeds';

/**
 * Checks an allocation typed by the operator before sending: a positive amount at the currency's
 * scale (never rounded) that is not above what the invoice still owed when it was last loaded. Only
 * advisory: the backend checks it again under the invoice lock (a concurrent payment may have
 * reduced the outstanding amount meanwhile).
 */
export function allocationProblem(text: string, currency: Currency, outstanding: number): AllocationProblem | undefined {
  const parsed = parseAmount(text, currency);
  if (!parsed.ok) {
    return parsed.reason;
  }

  if (parsed.value === null) {
    return 'required';
  }

  if (parsed.value <= 0) {
    return 'positive';
  }

  return toMinor(parsed.value, currency) > toMinor(outstanding, currency) ? 'exceeds' : undefined;
}

/**
 * The payment amount derived from the allocations: their exact sum in minor units (BigInt, no
 * floating-point error). Undefined while any allocation is missing or invalid. The backend requires
 * the amount to equal the sum of the allocations and checks it again.
 */
export function paymentTotal(allocations: readonly { readonly text: string; readonly outstanding: number }[], currency: Currency): number | undefined {
  if (allocations.length === 0) {
    return undefined;
  }

  let sum = 0n;
  for (const allocation of allocations) {
    if (allocationProblem(allocation.text, currency, allocation.outstanding) !== undefined) {
      return undefined;
    }

    const parsed = parseAmount(allocation.text, currency);
    sum += parsed.ok && parsed.value !== null ? toMinor(parsed.value, currency) : 0n;
  }

  return fromMinor(sum, currency);
}
