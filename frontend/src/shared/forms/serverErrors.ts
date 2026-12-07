import type { FieldValues, Path, UseFormSetError } from 'react-hook-form';
import { ApiError } from '../api/apiError';

/**
 * Normalizes a validation-error key from the API to the JSON field name. FluentValidation already
 * uses camelCase JSON names; ASP.NET Core's own model validation (a missing required field) still
 * reports the C# name ("UserName"), so each segment's first letter is lowered.
 */
export function normalizeFieldKey(key: string): string {
  return key
    .split('.')
    .map((segment) => (segment.length === 0 ? segment : segment[0]!.toLowerCase() + segment.slice(1)))
    .join('.');
}

/**
 * Shows the API's validation errors (400 `validation_failed`) on the form's fields. The messages are
 * the form's own Albanian ones, never the server's text. Returns true when at least one field was
 * marked; errors for unknown fields are left to the form-level error.
 */
export function applyServerErrors<T extends FieldValues>(
  error: unknown,
  setError: UseFormSetError<T>,
  messages: Partial<Record<Path<T>, string>>,
): boolean {
  if (!(error instanceof ApiError) || error.code !== 'validation_failed') {
    return false;
  }

  const fields = new Map(Object.keys(messages).map((field) => [field.toLowerCase(), field as Path<T>]));
  let marked = false;
  for (const key of Object.keys(error.errors)) {
    const field = fields.get(normalizeFieldKey(key).toLowerCase());
    const message = field === undefined ? undefined : messages[field];
    if (field !== undefined && message !== undefined) {
      setError(field, { type: 'server', message }, { shouldFocus: !marked });
      marked = true;
    }
  }

  return marked;
}
