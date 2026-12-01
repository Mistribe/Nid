import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { describe, expect, it } from 'vitest';
import { expectNoAxeViolations } from '@/test/axe';
import { adminCapabilities } from '@/test/fixtures';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { toasts } from '@/test/toasts';

const settings = { maxAdults: 2, referenceCurrency: 'EUR', adultCount: 2, pricesEnabled: false, dvfEnabled: false };

const departements = { items: [{ code: '69', years: [2024, 2025], sales: 6, newestSale: '2025-06-30' }] };
const runs = {
  items: [{ id: 'r1', startedAt: '2026-10-19T07:00:00+00:00', finishedAt: '2026-10-19T07:00:02+00:00', status: 'succeeded', located: 2, files: 3, sales: 6, message: 'Deux biens situés' }],
  total: 1,
  page: 1,
};
const serve = (dvfEnabled = true) => server.use(
  http.get('*/api/v1/admin/household', () => HttpResponse.json({ ...settings, dvfEnabled })),
  http.get('*/api/v1/realestate/dvf/departements', () => HttpResponse.json(departements)),
  http.get('*/api/v1/realestate/dvf/runs', () => HttpResponse.json(runs)),
);

describe('Administration › DVF', () => {
  it('shows the switch off and says what leaves the server', async () => {
    server.use(http.get('*/api/v1/admin/household', () => HttpResponse.json(settings)));
    const { container } = await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    expect(await screen.findByRole('switch', { name: 'Estimer les biens avec les ventes publiques' })).not.toBeChecked();
    expect(screen.getByRole('heading', { level: 1, name: 'Ventes publiques (DVF)' })).toBeInTheDocument();
    expect(screen.getByText(/son adresse postale est envoyée une fois par adresse à la Géoplateforme de l’IGN/)).toBeInTheDocument();
    expect(screen.getByText(/« Recalculer » sur un bien propose une estimation dans À valider ; sa mise à jour après chaque publication arrivera ensuite/)).toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it('turns the data on from the switch', async () => {
    const sent: unknown[] = [];
    server.use(
      http.get('*/api/v1/admin/household', () => HttpResponse.json(settings)),
      http.patch('*/api/v1/admin/household', async ({ request }) => {
        sent.push(await request.json());
        return HttpResponse.json({ ...settings, dvfEnabled: true });
      }),
    );
    const { user } = await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    await user.click(await screen.findByRole('switch', { name: 'Estimer les biens avec les ventes publiques' }));
    await waitFor(() => expect(sent).toEqual([{ dvfEnabled: true }]));
  });

  it('disables the update while the data is off', async () => {
    serve(false);
    await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    expect(await screen.findByRole('button', { name: 'Mettre à jour maintenant' })).toBeDisabled();
  });

  it('asks for an update once confirmed', async () => {
    let calls = 0;
    serve();
    server.use(http.post('*/api/v1/realestate/dvf/sync', () => { calls += 1; return HttpResponse.json({ requested: true }, { status: 202 }); }));
    const { user } = await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    await user.click(await screen.findByRole('button', { name: 'Mettre à jour maintenant' }));
    expect(await screen.findByText(/Un téléchargement des ventes publiques va démarrer maintenant/)).toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(toasts()).toHaveTextContent('Mise à jour demandée'));
    expect(calls).toBe(1);
  });

  it('says an update is already running without showing a problem', async () => {
    serve();
    server.use(http.post('*/api/v1/realestate/dvf/sync', () => HttpResponse.json({ status: 409, code: 'realestate.dvf_sync_running' }, { status: 409, headers: { 'content-type': 'application/problem+json' } })));
    const { user } = await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    await user.click(await screen.findByRole('button', { name: 'Mettre à jour maintenant' }));
    await user.click(await screen.findByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(toasts()).toHaveTextContent('Une mise à jour est déjà en cours'));
    expect(screen.queryByRole('alert')).not.toBeInTheDocument();
  });

  it('lists the loaded départements', async () => {
    serve();
    await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    const row = await screen.findByRole('row', { name: /69/ });
    expect(row).toHaveTextContent('2024, 2025');
    expect(row).toHaveTextContent('6');
  });

  it('leaves the separator out of a département without a sale date', async () => {
    serve();
    server.use(http.get('*/api/v1/realestate/dvf/departements', () => HttpResponse.json({ items: [{ code: '01', years: [2025], sales: 0, newestSale: null }] })));
    await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    expect(await screen.findByText('0', { selector: 'p' })).toBeInTheDocument();
    expect(screen.queryByText(/0 ·/)).not.toBeInTheDocument();
  });

  it('shows the journal on its tab', async () => {
    serve();
    const { user } = await renderApp('/admin/dvf', { capabilities: adminCapabilities });

    await user.click(await screen.findByRole('tab', { name: 'Journal' }));
    expect(await screen.findByRole('row', { name: /réussi/ })).toHaveTextContent('Deux biens situés');
  });
});
