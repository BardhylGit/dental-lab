import { screen, waitFor, within } from '@testing-library/react';
import userEvent from '@testing-library/user-event';
import i18n from 'i18next';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import { auditListPath, type AuditEntry } from './auditApi';
import { dayStart, describeChanges } from './AuditPage';

const entries: AuditEntry[] = [
  {
    id: 3,
    occurredAt: '2026-12-08T09:15:00Z',
    actorUserId: 'admin-1',
    actorUserName: 'admin',
    action: 'user.updated',
    entityType: 'user',
    entityId: 'user-9',
    correlationId: 'abcdef1234567890',
    changes: JSON.stringify({ role: { from: { id: 'r1', name: 'Teknik' }, to: { id: 'r2', name: 'Recepsion' } }, isActive: { from: true, to: false }, fullNameChanged: true }),
  },
  {
    id: 2,
    occurredAt: '2026-12-08T09:00:00Z',
    actorUserId: null,
    actorUserName: null,
    action: 'auth.login_failed',
    entityType: 'user',
    entityId: null,
    correlationId: null,
    changes: JSON.stringify({ reason: 'unknown_user' }),
  },
];

describe('audit page', () => {
  it('requires Audit.View and is hidden from the menu otherwise', async () => {
    renderRoutes('/audit', { user: testUser({ permissions: ['Settings.Manage'] }) });

    expect(await screen.findByText('Nuk keni akses')).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Auditimi' })).not.toBeInTheDocument();
  });

  it('lists entries newest first with readable, Albanian change descriptions and no edit actions', async () => {
    server.use(http.get(api('/api/audit'), () => HttpResponse.json({ items: entries, page: 1, pageSize: 20, totalCount: 2 })));
    renderRoutes('/audit', { user: administrator() });

    await screen.findByText('Roli: Teknik → Recepsion');
    const rows = screen.getAllByRole('row');
    const first = within(rows[1]!);
    expect(first.getByText('Ndryshim përdoruesi')).toBeInTheDocument();
    expect(first.getByText('Roli: Teknik → Recepsion')).toBeInTheDocument();
    expect(first.getByText('Aktiv: Po → Jo')).toBeInTheDocument();
    expect(first.getByText('Emri i plotë: u ndryshua')).toBeInTheDocument();
    expect(first.getByText('admin')).toBeInTheDocument();

    const second = within(rows[2]!);
    expect(second.getByText('Hyrje e dështuar')).toBeInTheDocument();
    expect(second.getByText('I panjohur')).toBeInTheDocument();
    expect(second.getByText('Arsyeja: përdorues i panjohur')).toBeInTheDocument();

    expect(within(screen.getByRole('table')).queryByRole('button', { name: /Fshi|Ndrysho/ })).not.toBeInTheDocument();
  });

  it('filters by action on the server and resets to the first page', async () => {
    const requested: string[] = [];
    server.use(
      http.get(api('/api/audit'), ({ request }) => {
        requested.push(new URL(request.url).search);
        return HttpResponse.json({ items: entries, page: 1, pageSize: 20, totalCount: 2 });
      }),
    );
    renderRoutes('/audit', { user: administrator() });

    await screen.findByText('Roli: Teknik → Recepsion');
    await userEvent.click(screen.getByRole('combobox', { name: 'Veprimi' }));
    await userEvent.click(await screen.findByTitle('Krijim roli'));

    await waitFor(() => expect(requested.at(-1)).toBe('?page=1&pageSize=20&action=role.created'));
  });
});

describe('audit helpers', () => {
  it('builds the list path with only the set filters', () => {
    expect(auditListPath({ page: 2, pageSize: 50, from: '2026-12-01T00:00:00.000Z', to: undefined, action: undefined, entityType: 'role' })).toBe(
      '/api/audit?page=2&pageSize=50&from=2026-12-01T00%3A00%3A00.000Z&entityType=role',
    );
  });

  it('turns calendar dates into an inclusive start and exclusive end', () => {
    const start = dayStart('2026-12-08')!;
    const end = dayStart('2026-12-08', true)!;
    expect(new Date(end).getTime() - new Date(start).getTime()).toBe(24 * 60 * 60 * 1000);
    expect(dayStart('08.12.2026')).toBeUndefined();
  });

  it('describes permission lists with their Albanian labels and tolerates bad JSON', () => {
    const t = i18n.t.bind(i18n);
    expect(describeChanges(JSON.stringify({ permissionsAdded: ['Orders.View'], permissionsRemoved: [] }), t)).toEqual([
      'Leje të shtuara: Shiko porositë',
      'Leje të hequra: (bosh)',
    ]);
    expect(describeChanges('{not json', t)).toEqual([]);
    expect(describeChanges(null, t)).toEqual([]);
  });
});
