import { describe, expect, it, vi } from 'vitest';
import { ApiError } from '../api/apiError';
import { applyServerErrors, normalizeFieldKey } from './serverErrors';

interface Fields {
  userName: string;
  password: string;
}

const validation = (errors: Record<string, string[]>) => new ApiError({ kind: 'http', status: 400, code: 'validation_failed', errors });

describe('server validation errors', () => {
  it.each([
    ['userName', 'userName'],
    ['UserName', 'userName'],
    ['Lines.Quantity', 'lines.quantity'],
    ['', ''],
  ])('normalizes %s to the JSON field name %s', (key, expected) => {
    expect(normalizeFieldKey(key)).toBe(expected);
  });

  it('marks known fields with the form messages, never the server text', () => {
    const setError = vi.fn();

    const marked = applyServerErrors<Fields>(validation({ UserName: ['The UserName field is required.'], other: ['x'] }), setError, {
      userName: 'Albanian message',
      password: 'Password message',
    });

    expect(marked).toBe(true);
    expect(setError).toHaveBeenCalledTimes(1);
    expect(setError).toHaveBeenCalledWith('userName', { type: 'server', message: 'Albanian message' }, { shouldFocus: true });
  });

  it('leaves other errors to the form-level message', () => {
    const setError = vi.fn();

    expect(applyServerErrors<Fields>(validation({ other: ['x'] }), setError, { userName: 'm' })).toBe(false);
    expect(applyServerErrors<Fields>(new ApiError({ kind: 'http', status: 409, code: 'conflict' }), setError, { userName: 'm' })).toBe(false);
    expect(applyServerErrors<Fields>(new Error('x'), setError, { userName: 'm' })).toBe(false);
    expect(setError).not.toHaveBeenCalled();
  });
});
