import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useApiClient } from '../../shared/api/ApiClientProvider';

/** Contracts of the T09 laboratory settings API (hand-written, like the rest of the client). */
export interface BankAccountDetails {
  readonly bankName: string | null;
  readonly iban: string | null;
  readonly swift: string | null;
}

export interface LogoInfo {
  readonly contentType: string;
  readonly sizeBytes: number;
  readonly sha256: string;
  readonly uploadedAt: string;
}

export interface LaboratorySettings {
  readonly name: string;
  readonly address: string | null;
  readonly phone: string | null;
  readonly email: string | null;
  readonly website: string | null;
  readonly businessIdentifier: string | null;
  readonly allBankAccount: BankAccountDetails;
  readonly eurBankAccount: BankAccountDetails;
  readonly printPatientReferenceOnQuotations: boolean;
  readonly printPatientReferenceOnInvoices: boolean;
  readonly logo: LogoInfo | null;
  readonly version: number;
}

export type UpdateSettingsRequest = Omit<LaboratorySettings, 'logo'>;

/** Largest accepted logo (the API enforces the same limit and the image type). */
export const maxLogoBytes = 1024 * 1024;

const settingsKey = ['settings'] as const;

export function useSettingsQuery() {
  const api = useApiClient();
  return useQuery({
    queryKey: [...settingsKey, 'laboratory'],
    queryFn: ({ signal }) => api.get<LaboratorySettings>('/api/settings', { signal }),
    // Always edit the latest version (optimistic concurrency).
    staleTime: 0,
  });
}

/** The current logo as a Blob, keyed by its checksum (a new logo is a new key). */
export function useLogoQuery(sha256: string | undefined) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...settingsKey, 'logo', sha256],
    queryFn: async ({ signal }) => (await api.send('/api/settings/logo', { signal, headers: { Accept: 'image/*' } })).blob(),
    enabled: sha256 !== undefined,
    staleTime: Infinity,
  });
}

/** States of a scheduled operation (T34, `GET /api/settings/operations-status`). */
export type OperationsState = 'ok' | 'warning' | 'failed' | 'overdue' | 'missing' | 'unreadable';

export interface OperationsTaskStatus {
  readonly task: 'backup' | 'repository' | 'maintenance';
  readonly state: OperationsState;
  /** Failure code of the last run (only when it failed). */
  readonly code: string | null;
  readonly warnings: readonly string[];
  readonly lastRunAtUtc: string | null;
  readonly lastSuccessAtUtc: string | null;
}

export interface OperationsStatus {
  /** False where the server doesn't monitor backups (development); then `tasks` is empty. */
  readonly monitored: boolean;
  readonly overall: 'ok' | 'warning' | 'error';
  readonly tasks: readonly OperationsTaskStatus[];
}

export const operationsStatusPath = '/api/settings/operations-status';

/**
 * The backup and maintenance status for the administrators' alert (Settings.Manage only; the server
 * enforces it). Re-read every 10 minutes while the app is open; no other polling.
 */
export function useOperationsStatusQuery(enabled: boolean) {
  const api = useApiClient();
  return useQuery({
    queryKey: [...settingsKey, 'operations-status'],
    queryFn: ({ signal }) => api.get<OperationsStatus>(operationsStatusPath, { signal }),
    enabled,
    staleTime: 60_000,
    refetchInterval: 10 * 60_000,
    retry: false,
  });
}

export function useUpdateSettingsMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (request: UpdateSettingsRequest) => api.put<LaboratorySettings>('/api/settings', request),
    onSuccess: (settings) => queryClient.setQueryData([...settingsKey, 'laboratory'], settings),
  });
}

export function useUploadLogoMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (file: File) => {
      const form = new FormData();
      form.append('file', file);
      const response = await api.send('/api/settings/logo', { method: 'PUT', body: form });
      return (await response.json()) as LaboratorySettings;
    },
    onSuccess: (settings) => queryClient.setQueryData([...settingsKey, 'laboratory'], settings),
  });
}

export function useRemoveLogoMutation() {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: () => api.delete<LaboratorySettings>('/api/settings/logo'),
    onSuccess: (settings) => queryClient.setQueryData([...settingsKey, 'laboratory'], settings),
  });
}
