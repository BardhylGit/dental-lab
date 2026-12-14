import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useCallback } from 'react';
import { useApiClient } from '../../shared/api/ApiClientProvider';

/**
 * Order attachments (T18): metadata from `GET /api/orders/{id}/attachments` (Orders.View and
 * Attachments.View); upload and removal with Attachments.Manage. File content is only fetched through
 * the authenticated download endpoint, as a Blob, never from a static URL.
 */
export const attachmentFormats = ['Jpeg', 'Png', 'Pdf', 'Stl', 'Ply', 'Obj'] as const;

export type AttachmentFormat = (typeof attachmentFormats)[number];

export interface Attachment {
  readonly id: string;
  readonly orderId: string;
  readonly fileName: string;
  readonly format: AttachmentFormat;
  readonly contentType: string;
  readonly sizeBytes: number;
  readonly sha256: string;
  readonly uploadedAt: string;
  readonly uploadedBy: { readonly id: string; readonly fullName: string } | null;
}

/** The extensions the backend accepts (it also checks the content). */
export const allowedExtensions = ['.jpg', '.jpeg', '.png', '.pdf', '.stl', '.ply', '.obj'] as const;

export function hasAllowedExtension(fileName: string): boolean {
  const lower = fileName.toLowerCase();
  return allowedExtensions.some((extension) => lower.endsWith(extension));
}

/** Only validated images are previewed (from the authenticated download); 3D scans are download-only. */
export function isPreviewable(attachment: Attachment): boolean {
  return attachment.format === 'Jpeg' || attachment.format === 'Png';
}

const attachmentsPath = (orderId: string) => `/api/orders/${encodeURIComponent(orderId)}/attachments`;
const attachmentsKey = (orderId: string) => ['orders', 'attachments', orderId] as const;

export function useAttachmentsQuery(orderId: string) {
  const api = useApiClient();
  return useQuery({
    queryKey: attachmentsKey(orderId),
    queryFn: ({ signal }) => api.get<Attachment[]>(attachmentsPath(orderId), { signal }),
    staleTime: 0,
  });
}

/** One file as multipart (field `file`); the client sends FormData without setting a boundary itself. */
export function useUploadAttachmentMutation(orderId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: async (file: File) => {
      const form = new FormData();
      form.append('file', file, file.name);
      const response = await api.send(attachmentsPath(orderId), { method: 'POST', body: form });
      return (await response.json()) as Attachment;
    },
    onSettled: () => queryClient.invalidateQueries({ queryKey: attachmentsKey(orderId) }),
  });
}

export function useRemoveAttachmentMutation(orderId: string) {
  const api = useApiClient();
  const queryClient = useQueryClient();
  return useMutation({
    mutationFn: (attachmentId: string) => api.delete<undefined>(`${attachmentsPath(orderId)}/${encodeURIComponent(attachmentId)}`),
    onSettled: () => queryClient.invalidateQueries({ queryKey: attachmentsKey(orderId) }),
  });
}

/** The attachment's content through the authenticated download endpoint. */
export function useAttachmentDownload(orderId: string) {
  const api = useApiClient();
  return useCallback(
    async (attachment: Attachment, signal?: AbortSignal): Promise<Blob> => {
      const response = await api.send(`${attachmentsPath(orderId)}/${encodeURIComponent(attachment.id)}/download`, {
        signal,
        headers: { Accept: '*/*' },
      });
      return response.blob();
    },
    [api, orderId],
  );
}

/**
 * Saves a Blob under the attachment's name through a temporary object URL. The URL is revoked on the
 * next task (some browsers cancel a download whose URL is revoked synchronously after the click).
 */
export function saveBlob(blob: Blob, fileName: string): void {
  const url = URL.createObjectURL(blob);
  const link = document.createElement('a');
  link.href = url;
  link.download = fileName;
  link.rel = 'noopener';
  link.style.display = 'none';
  document.body.append(link);
  try {
    link.click();
  } finally {
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 0);
  }
}
