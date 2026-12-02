import { z } from 'zod';

export type ApiErrorKind = 'http' | 'network' | 'invalid-response';

/**
 * A failed API call. For HTTP errors it keeps what the backend's ProblemDetails contract
 * (ApiProblemDetails / ApiValidationProblemDetails) provides: status, stable code, correlation id
 * and validation errors by JSON field name. Server-provided text is deliberately not kept: the UI
 * shows its own Albanian messages chosen by code.
 */
export class ApiError extends Error {
  readonly kind: ApiErrorKind;
  readonly status: number | undefined;
  readonly code: string;
  readonly correlationId: string | undefined;
  readonly errors: Readonly<Record<string, readonly string[]>>;

  constructor(init: {
    kind: ApiErrorKind;
    code: string;
    status?: number | undefined;
    correlationId?: string | undefined;
    errors?: Readonly<Record<string, readonly string[]>> | undefined;
    cause?: unknown;
  }) {
    super(`API request failed (${init.kind}${init.status === undefined ? '' : ` ${init.status}`}, ${init.code}).`, {
      cause: init.cause,
    });
    this.name = 'ApiError';
    this.kind = init.kind;
    this.code = init.code;
    this.status = init.status;
    this.correlationId = init.correlationId;
    this.errors = init.errors ?? {};
  }

  static network(cause: unknown): ApiError {
    return new ApiError({ kind: 'network', code: 'network_error', cause });
  }

  /** The API answered with a redirect, which it never does: nothing is followed or re-sent. */
  static unexpectedRedirect(response: Response): ApiError {
    return new ApiError({
      kind: 'invalid-response',
      code: 'unexpected_redirect',
      status: response.status,
      correlationId: response.headers.get(correlationHeader) ?? undefined,
    });
  }

  static invalidResponse(response: Response): ApiError {
    return new ApiError({
      kind: 'invalid-response',
      code: 'invalid_response',
      status: response.status,
      correlationId: response.headers.get(correlationHeader) ?? undefined,
    });
  }
}

export const correlationHeader = 'X-Correlation-ID';

// Every field is optional: malformed or foreign error bodies degrade to status-based codes.
const problemSchema = z.object({
  code: z.string().min(1).optional(),
  correlationId: z.string().min(1).optional(),
  errors: z.record(z.string(), z.array(z.string())).optional(),
});

/** Builds an ApiError from a non-success response, tolerating bodies that aren't ProblemDetails. */
export async function apiErrorFromResponse(response: Response): Promise<ApiError> {
  let problem: z.infer<typeof problemSchema> | undefined;
  if (isJsonContentType(response.headers.get('Content-Type'))) {
    try {
      const parsed = problemSchema.safeParse(await response.json());
      problem = parsed.success ? parsed.data : undefined;
    } catch {
      problem = undefined;
    }
  }

  return new ApiError({
    kind: 'http',
    status: response.status,
    code: problem?.code ?? codeForStatus(response.status),
    correlationId: problem?.correlationId ?? response.headers.get(correlationHeader) ?? undefined,
    errors: problem?.errors,
  });
}

/** Mirrors the backend's default codes (ErrorCodes.ForStatus) for bodies without a code. */
export function codeForStatus(status: number): string {
  switch (status) {
    case 400:
      return 'bad_request';
    case 401:
      return 'unauthorized';
    case 403:
      return 'forbidden';
    case 404:
      return 'not_found';
    case 405:
      return 'method_not_allowed';
    case 409:
      return 'conflict';
    case 413:
      return 'payload_too_large';
    case 415:
      return 'unsupported_media_type';
    case 429:
      return 'too_many_requests';
    case 503:
      return 'service_unavailable';
    default:
      return status >= 500 ? 'internal_error' : 'error';
  }
}

export function isJsonContentType(contentType: string | null): boolean {
  if (contentType === null) {
    return false;
  }

  const mediaType = contentType.split(';')[0]?.trim().toLowerCase() ?? '';
  return mediaType === 'application/json' || mediaType.endsWith('+json');
}

/** True when a request was cancelled (AbortSignal), as opposed to a genuine failure. */
export function isAbortError(error: unknown): boolean {
  return (
    (error instanceof DOMException && error.name === 'AbortError') ||
    (error instanceof Error && error.name === 'AbortError')
  );
}
