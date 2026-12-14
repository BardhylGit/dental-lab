import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ApiError, apiErrorFromResponse } from '../../shared/api/apiError';
import type { ApiRequestOptions } from '../../shared/api/apiClient';
import { administrator, api, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { describeChanges } from '../audit/AuditPage';
import type { Permission } from '../auth/permissions';
import type { Attachment } from './attachmentsApi';
import type { Order } from './ordersApi';

const order: Order = {
  id: 'o-1',
  number: 'ORD-2026-00001',
  customer: { id: 'c-1', name: 'Klinika Dent' },
  dentist: null,
  patientReference: null,
  receivedDate: '2026-12-01',
  dueDate: null,
  notes: null,
  currency: 'EUR',
  status: 'Pending',
  items: [],
  assignees: [],
  createdAt: '2026-12-10T08:00:00Z',
  updatedAt: '2026-12-10T08:00:00Z',
  version: 7,
};

const photo: Attachment = {
  id: 'a-1',
  orderId: 'o-1',
  fileName: 'foto e dhëmbit.jpg',
  format: 'Jpeg',
  contentType: 'image/jpeg',
  sizeBytes: 2_621_440,
  sha256: 'a'.repeat(64),
  uploadedAt: '2026-12-11T09:30:00Z',
  uploadedBy: { id: 'u-1', fullName: 'Besa Teknike' },
};

const scan: Attachment = {
  ...photo,
  id: 'a-2',
  fileName: 'nofulla.stl',
  format: 'Stl',
  contentType: 'application/octet-stream',
  sizeBytes: 512,
  uploadedBy: null,
};

const user = (...permissions: Permission[]) => testUser({ permissions });

/** A button's exact name; Ant Design keeps its loading icon in jsdom once a request ran. */
const named = (label: string) => new RegExp(`^(loading )?${label}$`, 'u');

function handlers(attachments: Attachment[], current: Order = order) {
  const requests: string[] = [];
  server.use(
    http.get(api('/api/orders/o-1'), () => HttpResponse.json(current)),
    http.get(api('/api/orders/o-1/attachments'), ({ request }) => {
      requests.push(new URL(request.url).pathname);
      return HttpResponse.json(attachments);
    }),
  );
  return requests;
}

/**
 * jsdom's FormData can't travel through Node's fetch, so uploads are answered at the API client (as in
 * the settings logo test): the request is checked there and the reply goes through the client's own
 * error handling. The multipart transport itself is covered by the API client's tests.
 */
function answerUploads(apiClient: { send: (path: string, options?: ApiRequestOptions) => Promise<Response> }, ...replies: (() => Response)[]) {
  const sent: { path: string; file: File | null; method: string | undefined }[] = [];
  const originalSend = apiClient.send.bind(apiClient);
  vi.spyOn(apiClient, 'send').mockImplementation(async (path, options) => {
    if (options?.body instanceof FormData) {
      sent.push({ path, method: options.method, file: options.body.get('file') as File | null });
      const response = replies[Math.min(sent.length - 1, replies.length - 1)]!();
      if (!response.ok) {
        throw await apiErrorFromResponse(response);
      }

      return response;
    }

    return originalSend(path, options);
  });
  return sent;
}

async function section() {
  return (await screen.findByText('Bashkëngjitjet', { selector: '.ant-card-head-title' })).closest('.ant-card') as HTMLElement;
}

// jsdom has no object URLs.
const createObjectURL = vi.fn<(blob: Blob) => string>(() => 'blob:attachment');
const revokeObjectURL = vi.fn<(url: string) => void>();

beforeEach(() => {
  createObjectURL.mockClear();
  revokeObjectURL.mockClear();
  URL.createObjectURL = createObjectURL;
  URL.revokeObjectURL = revokeObjectURL;
});

afterEach(() => {
  vi.restoreAllMocks();
});

describe('order attachments', () => {
  it('lists the metadata with icons and labels, and offers previews only for images', async () => {
    handlers([photo, scan]);
    renderRoutes('/orders/o-1', { user: administrator() });

    const card = await section();
    const photoRow = (await within(card).findByText('foto e dhëmbit.jpg')).closest('tr')!;
    expect(within(photoRow).getByText('Foto JPG')).toBeInTheDocument();
    expect(within(photoRow).getByText('2,5 MB')).toBeInTheDocument();
    expect(within(photoRow).getByText('Besa Teknike')).toBeInTheDocument();
    expect(photoRow.querySelector('.anticon-file-image')).not.toBeNull();
    expect(within(photoRow).getByRole('button', { name: /Shiko foto e dhëmbit.jpg/u })).toBeInTheDocument();

    const scanRow = within(card).getByText('nofulla.stl').closest('tr')!;
    expect(within(scanRow).getByText('Skanim 3D (STL)')).toBeInTheDocument();
    expect(within(scanRow).getByText('512 B')).toBeInTheDocument();
    expect(within(scanRow).getByText('—')).toBeInTheDocument();
    // 3D scans are download-only: no viewer, no preview.
    expect(within(scanRow).queryByRole('button', { name: /Shiko/u })).not.toBeInTheDocument();
    expect(within(scanRow).getByRole('button', { name: /Shkarko nofulla.stl/u })).toBeInTheDocument();
    expect(within(card).getByText(/Lejohen JPG, PNG, PDF, STL, PLY dhe OBJ/u)).toBeInTheDocument();
  });

  it('shows nothing and requests nothing without Attachments.View, and no changes without Attachments.Manage', async () => {
    const requests = handlers([photo]);
    const view = renderRoutes('/orders/o-1', { user: user('Orders.View', 'Attachments.Manage') });
    expect(await screen.findByRole('heading', { name: 'Porosia ORD-2026-00001' })).toBeInTheDocument();
    expect(screen.queryByText('Bashkëngjitjet')).not.toBeInTheDocument();
    expect(requests).toHaveLength(0);
    view.unmount();

    renderRoutes('/orders/o-1', { user: user('Orders.View', 'Attachments.View') });
    const card = await section();
    expect(await within(card).findByText('foto e dhëmbit.jpg')).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: /Shkarko/u })).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Ngarko skedar/u })).not.toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Hiq/u })).not.toBeInTheDocument();
  });

  it('keeps a cancelled order readable but offers no upload or removal', async () => {
    handlers([photo], { ...order, status: 'Cancelled' });
    renderRoutes('/orders/o-1', { user: administrator() });

    const card = await section();
    expect(await within(card).findByText('foto e dhëmbit.jpg')).toBeInTheDocument();
    expect(within(card).getByText(/Porosia është anuluar/u)).toBeInTheDocument();
    expect(within(card).getByRole('button', { name: /Shkarko/u })).toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Ngarko skedar/u })).not.toBeInTheDocument();
    expect(within(card).queryByRole('button', { name: /Hiq/u })).not.toBeInTheDocument();
  });

  it('uploads one file as multipart through the API client and refreshes the list', async () => {
    let listed: Attachment[] = [];
    server.use(
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)),
      http.get(api('/api/orders/o-1/attachments'), () => HttpResponse.json(listed)),
    );
    const { container, apiClient } = renderRoutes('/orders/o-1', { user: administrator() });
    const sent = answerUploads(apiClient, () => {
      listed = [scan];
      return HttpResponse.json(scan, { status: 201 });
    });

    const card = await section();
    expect(await within(card).findByText('Nuk ka bashkëngjitje.')).toBeInTheDocument();
    const input = container.querySelector<HTMLInputElement>('input[type="file"]')!;
    expect(input).toHaveAttribute('accept', '.jpg,.jpeg,.png,.pdf,.stl,.ply,.obj');
    await userEvent.upload(input, new File([new Uint8Array([1, 2, 3])], 'nofulla.stl', { type: '' }));

    expect(await screen.findByText('Skedari u ngarkua.')).toBeInTheDocument();
    expect(await within(card).findByText('nofulla.stl')).toBeInTheDocument();
    expect(sent).toHaveLength(1);
    expect(sent[0]!.path).toBe('/api/orders/o-1/attachments');
    expect(sent[0]!.method).toBe('POST');
    expect(sent[0]!.file?.name).toBe('nofulla.stl');
  });

  it('refuses a type that is not allowed before sending, and explains server refusals in Albanian', async () => {
    handlers([]);
    const { container, apiClient } = renderRoutes('/orders/o-1', { user: administrator() });
    const sent = answerUploads(
      apiClient,
      () => problem(400, 'attachment_content_invalid', { detail: 'Server detail' }),
      () => problem(413, 'payload_too_large'),
      () => problem(415, 'attachment_type_not_allowed'),
      () => {
        // What the client throws when the server can't be reached.
        throw ApiError.network(new TypeError('Failed to fetch'));
      },
    );
    await within(await section()).findByText('Nuk ka bashkëngjitje.');
    // Ant Design replaces its file input after each selection.
    const input = () => container.querySelector<HTMLInputElement>('input[type="file"]')!;

    // The accept filter is only a hint: a dropped file is checked again.
    await userEvent.upload(input(), new File(['<svg/>'], 'vizatim.svg', { type: 'image/svg+xml' }), { applyAccept: false });
    expect(await screen.findByText(i18n.t('orders.attachments.typeNotAllowed'))).toBeInTheDocument();
    expect(sent).toHaveLength(0);

    const expectations = [i18n.t('errors.attachmentContentInvalid'), i18n.t('errors.payloadTooLarge'), i18n.t('errors.attachmentTypeNotAllowed'), i18n.t('errors.network')];
    for (const [index, text] of expectations.entries()) {
      await userEvent.upload(input(), new File([new Uint8Array([1])], `skedar-${index}.png`, { type: 'image/png' }));
      expect(await screen.findByText(`Skedari nuk u ngarkua. ${text}`)).toBeInTheDocument();
    }

    expect(sent).toHaveLength(4);
    expect(screen.queryByText(/Server detail/u)).not.toBeInTheDocument();
  });

  it('reloads the order when an upload finds it cancelled meanwhile', async () => {
    let current: Order = order;
    server.use(
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(current)),
      http.get(api('/api/orders/o-1/attachments'), () => HttpResponse.json([])),
    );
    const { container, apiClient } = renderRoutes('/orders/o-1', { user: administrator() });
    answerUploads(apiClient, () => {
      current = { ...order, status: 'Cancelled', version: 8 };
      return problem(409, 'order_not_editable');
    });
    await within(await section()).findByText('Nuk ka bashkëngjitje.');

    await userEvent.upload(container.querySelector<HTMLInputElement>('input[type="file"]')!, new File([new Uint8Array([1])], 'foto.png', { type: 'image/png' }));

    expect(await screen.findByText(`Skedari nuk u ngarkua. ${i18n.t('errors.orderNotEditable')}`)).toBeInTheDocument();
    expect(await screen.findByText('Anuluar')).toBeInTheDocument();
    expect(await within(await section()).findByText(/Porosia është anuluar/u)).toBeInTheDocument();
    expect(within(await section()).queryByRole('button', { name: /Ngarko skedar/u })).not.toBeInTheDocument();
  });

  it('downloads through the authenticated endpoint as a Blob and revokes the object URL', async () => {
    handlers([scan]);
    const accepts: (string | null)[] = [];
    server.use(
      http.get(api('/api/orders/o-1/attachments/a-2/download'), ({ request }) => {
        accepts.push(request.headers.get('Accept'));
        return new HttpResponse(new Uint8Array([7, 8, 9]), { headers: { 'Content-Type': 'application/octet-stream' } });
      }),
    );
    const clicks: HTMLAnchorElement[] = [];
    vi.spyOn(HTMLAnchorElement.prototype, 'click').mockImplementation(function (this: HTMLAnchorElement) {
      clicks.push(this);
    });
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await within(await section()).findByRole('button', { name: /Shkarko nofulla.stl/u }));

    await waitFor(() => expect(clicks).toHaveLength(1));
    expect(clicks[0]!.download).toBe('nofulla.stl');
    expect(clicks[0]!.getAttribute('href')).toBe('blob:attachment');
    const blob = createObjectURL.mock.calls[0]![0];
    expect(new Uint8Array(await blob.arrayBuffer())).toEqual(new Uint8Array([7, 8, 9]));
    await waitFor(() => expect(revokeObjectURL).toHaveBeenCalledWith('blob:attachment'));
    expect(accepts).toEqual(['*/*']);
    // The temporary link is gone.
    expect(document.querySelector('a[download]')).toBeNull();
  });

  it('explains a failed download without server text', async () => {
    handlers([scan]);
    server.use(http.get(api('/api/orders/o-1/attachments/a-2/download'), () => problem(404, 'attachment_file_missing', { detail: 'D:\\DentalLabData\\files' })));
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await within(await section()).findByRole('button', { name: /Shkarko nofulla.stl/u }));

    expect(await screen.findByText(`Skedari nuk u shkarkua. ${i18n.t('errors.attachmentFileMissing')}`)).toBeInTheDocument();
    expect(screen.queryByText(/DentalLabData/u)).not.toBeInTheDocument();
  });

  it('previews a validated image from the authenticated download and revokes it on close', async () => {
    handlers([photo]);
    server.use(http.get(api('/api/orders/o-1/attachments/a-1/download'), () => new HttpResponse(new Uint8Array([0xff, 0xd8, 0xff]), { headers: { 'Content-Type': 'image/jpeg' } })));
    renderRoutes('/orders/o-1', { user: administrator() });

    await userEvent.click(await within(await section()).findByRole('button', { name: /Shiko foto e dhëmbit.jpg/u }));
    const dialog = await screen.findByRole('dialog');
    expect(await within(dialog).findByRole('img', { name: 'Pamje e skedarit foto e dhëmbit.jpg' })).toHaveAttribute('src', 'blob:attachment');

    // (The dialog's close icon is also named "Mbyll".)
    await userEvent.click(within(dialog).getAllByRole('button', { name: 'Mbyll' }).at(-1)!);
    await waitFor(() => expect(revokeObjectURL).toHaveBeenCalledWith('blob:attachment'));
  });

  it('removes only after confirmation, then refreshes the list', async () => {
    let listed = [photo, scan];
    const deleted: string[] = [];
    server.use(
      http.get(api('/api/orders/o-1'), () => HttpResponse.json(order)),
      http.get(api('/api/orders/o-1/attachments'), () => HttpResponse.json(listed)),
      http.delete(api('/api/orders/o-1/attachments/:id'), ({ params }) => {
        deleted.push(String(params.id));
        listed = [photo];
        return new HttpResponse(null, { status: 204 });
      }),
    );
    renderRoutes('/orders/o-1', { user: administrator() });

    const card = await section();
    await userEvent.click(await within(card).findByRole('button', { name: /Hiq nofulla.stl/u }));
    const confirm = await screen.findByRole('tooltip');
    expect(within(confirm).getByText(/ruhet në server/u)).toBeInTheDocument();
    await userEvent.click(within(confirm).getByRole('button', { name: 'Anulo' }));
    expect(deleted).toHaveLength(0);

    await userEvent.click(within(card).getByRole('button', { name: /Hiq nofulla.stl/u }));
    await userEvent.click(within(await screen.findByRole('tooltip')).getByRole('button', { name: named('Hiq') }));

    expect(await screen.findByText('Bashkëngjitja u hoq.')).toBeInTheDocument();
    await waitFor(() => expect(within(card).queryByText('nofulla.stl')).not.toBeInTheDocument());
    expect(deleted).toEqual(['a-2']);
  });

  it('labels attachment audit entries without file names', () => {
    const t = i18n.t.bind(i18n);
    expect(t('audit.actions.order_attachment.added')).toBe('Shtim bashkëngjitjeje në porosi');
    expect(t('audit.actions.order_attachment.removed')).toBe('Heqje bashkëngjitjeje nga porosia');
    expect(t('audit.entityTypes.order_attachment')).toBe('Bashkëngjitje porosie');
    expect(describeChanges('{"orderId":"o-1","number":"ORD-2026-00001","format":"Stl","sizeBytes":512}', t)).toEqual([
      'Porosia (ID): o-1',
      'Numri: ORD-2026-00001',
      'Lloji i skedarit: Stl',
      'Madhësia (bajt): 512',
    ]);
  });
});
