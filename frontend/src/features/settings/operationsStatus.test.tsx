import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw';
import { describe, expect, it } from 'vitest';
import { administrator, api, operationsStatusHandler, problem, testUser } from '../../test/api';
import { renderRoutes } from '../../test/render';
import { server } from '../../test/server';
import type { LaboratorySettings, OperationsStatus } from './settingsApi';

const settings: LaboratorySettings = {
  name: 'Laboratori Test',
  address: null,
  phone: null,
  email: null,
  website: null,
  businessIdentifier: null,
  allBankAccount: { bankName: null, iban: null, swift: null },
  eurBankAccount: { bankName: null, iban: null, swift: null },
  printPatientReferenceOnQuotations: false,
  printPatientReferenceOnInvoices: false,
  logo: null,
  version: 1,
};

const failing: OperationsStatus = {
  monitored: true,
  overall: 'error',
  tasks: [
    { task: 'backup', state: 'failed', code: 'repository_unavailable', warnings: [], lastRunAtUtc: '2026-12-20T00:31:00Z', lastSuccessAtUtc: '2026-12-18T23:45:00Z' },
    { task: 'repository', state: 'ok', code: null, warnings: [], lastRunAtUtc: '2026-12-13T03:10:00Z', lastSuccessAtUtc: '2026-12-13T03:10:00Z' },
    { task: 'maintenance', state: 'missing', code: null, warnings: [], lastRunAtUtc: null, lastSuccessAtUtc: null },
  ],
};

function settingsPage() {
  server.use(http.get(api('/api/settings'), () => HttpResponse.json(settings)));
}

describe('operations alert (T34)', () => {
  it('shows failed and missing tasks to administrators with codes and the last success, not the ok ones', async () => {
    settingsPage();
    server.use(operationsStatusHandler(failing));
    renderRoutes('/settings', { user: administrator() });

    const alert = await screen.findByText('Kopjet rezervë ose mirëmbajtja e serverit kërkojnë vëmendje');
    expect(alert).toBeInTheDocument();
    expect(screen.getByText(/Kopja rezervë e natës: dështoi · kodi repository_unavailable · suksesi i fundit/)).toBeInTheDocument();
    expect(screen.getByText(/Mirëmbajtja ditore: nuk është ekzekutuar ende · asnjë sukses i regjistruar/)).toBeInTheDocument();
    expect(screen.queryByText(/Kontrolli javor/)).not.toBeInTheDocument();
  });

  it('shows warnings as a warning', async () => {
    settingsPage();
    server.use(
      operationsStatusHandler({
        monitored: true,
        overall: 'warning',
        tasks: [
          { task: 'backup', state: 'ok', code: null, warnings: [], lastRunAtUtc: null, lastSuccessAtUtc: '2026-12-20T00:40:00Z' },
          { task: 'repository', state: 'ok', code: null, warnings: [], lastRunAtUtc: null, lastSuccessAtUtc: '2026-12-13T03:10:00Z' },
          { task: 'maintenance', state: 'warning', code: null, warnings: ['disk_space_low'], lastRunAtUtc: null, lastSuccessAtUtc: '2026-12-20T05:30:00Z' },
        ],
      } satisfies OperationsStatus),
    );
    renderRoutes('/settings', { user: administrator() });

    expect(await screen.findByText('Paralajmërim nga mirëmbajtja e serverit')).toBeInTheDocument();
    expect(screen.getByText(/Mirëmbajtja ditore: me paralajmërime · paralajmërime: disk_space_low/)).toBeInTheDocument();
  });

  it('shows nothing when everything is fine, unmonitored or the status fails to load', async () => {
    const answers = [
      () => HttpResponse.json({ monitored: true, overall: 'ok', tasks: [] }),
      () => HttpResponse.json({ monitored: false, overall: 'ok', tasks: [] }),
      () => problem(500, 'internal_error'),
    ];
    for (const answer of answers) {
      settingsPage();
      let calls = 0;
      server.use(
        http.get(api('/api/settings/operations-status'), () => {
          calls += 1;
          return answer();
        }),
      );
      const view = renderRoutes('/settings', { user: administrator() });

      expect(await screen.findByDisplayValue('Laboratori Test')).toBeInTheDocument();
      await waitFor(() => expect(calls).toBe(1));
      expect(screen.queryByRole('alert')).not.toBeInTheDocument();
      view.unmount();
      server.resetHandlers();
    }
  });

  it('is never requested without Settings.Manage', async () => {
    let calls = 0;
    server.use(
      http.get(api('/api/settings/operations-status'), () => {
        calls += 1;
        return HttpResponse.json(failing);
      }),
    );
    renderRoutes('/', { user: testUser({ permissions: [] }) });

    expect(await screen.findByRole('navigation')).toBeInTheDocument();
    await new Promise((resolve) => setTimeout(resolve, 50));
    expect(calls).toBe(0);
    expect(screen.queryByText(/Kopjet rezervë/)).not.toBeInTheDocument();
  });
});
