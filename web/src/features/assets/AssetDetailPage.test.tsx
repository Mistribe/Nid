import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { AssetView } from '@/api/assets';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ASSET, assetView } from './testData';

function serve(initial: AssetView, posted: unknown[] = [], puts: unknown[] = []) {
  let current = initial;
  server.use(
    http.put('*/api/v1/assets/:id', async ({ request }) => { puts.push(await request.json()); return HttpResponse.json({ id: ASSET }); }),
    http.get('*/api/v1/assets/:id', () => HttpResponse.json(current)),
    http.post('*/api/v1/assets/:id/valuations', async ({ request }) => {
      const body = (await request.json()) as { asOf: string; amount: string };
      posted.push(body);
      current = { ...current, valueFromPurchase: false, value: { amount: `${body.amount}.00`, currency: 'EUR' },
        valuations: [...current.valuations, { id: 'v2', asOf: body.asOf, amount: { amount: `${body.amount}.00`, currency: 'EUR' }, note: null, fromBank: false }] };
      return HttpResponse.json({ id: 'v2' }, { status: 201 });
    }),
  );
}

describe('AssetDetailPage', () => {
  beforeAll(async () => { await import('./AssetDetailPage'); }, 30_000);

  it('marks a value that is the purchase price', async () => {
    serve(assetView({ valueFromPurchase: true, valuations: [] }));
    await renderApp(`/other-assets/${ASSET}`);

    expect(await screen.findByText('prix d’achat', { selector: '[data-slot="badge"]' })).toBeInTheDocument();
  });

  // #778: an old purchase price alone asks for a newer value; a vehicle is offered its depreciation rule, unfolded.
  it('asks for a newer value when an old purchase price is all it has', async () => {
    serve(assetView({ kind: 'vehicle', valueFromPurchase: true, valueStale: true, valuations: [] }));
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    expect(await screen.findByText(/Seul un ancien prix d’achat donne la valeur de ce véhicule/)).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Appliquer une dépréciation' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    expect(dialog.getByLabelText('Perte de valeur par an (%)')).toBeInTheDocument();
  });

  it('asks nothing of a value that is not stale', async () => {
    serve(assetView({ valueFromPurchase: true, valuations: [] }));
    await renderApp(`/other-assets/${ASSET}`);

    await screen.findByRole('heading', { name: 'Citadine', level: 1 });
    expect(screen.queryByText(/Seul un ancien prix d’achat/)).not.toBeInTheDocument();
  });

  it('shows no badge once a valuation gives the value', async () => {
    serve(assetView());
    await renderApp(`/other-assets/${ASSET}`);

    await screen.findByRole('heading', { name: 'Citadine', level: 1 });
    expect(screen.queryByText('prix d’achat', { selector: '[data-slot="badge"]' })).not.toBeInTheDocument();
  });

  it('adds a valuation with a POST and shows it', async () => {
    const posted: unknown[] = [];
    serve(assetView({ valueFromPurchase: true, valuations: [] }), posted);
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=valuations`);

    await user.click(await screen.findByRole('button', { name: 'Ajouter une valeur' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Nouvelle valeur' }));
    await user.type(dialog.getByLabelText('Montant'), '9000');
    await user.clear(dialog.getByLabelText('Date'));
    await user.type(dialog.getByLabelText('Date'), '01/06/2026');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(posted).toEqual([expect.objectContaining({ asOf: '2026-06-01', amount: '9000' })]));
    const table = await screen.findByRole('table', { name: 'Valeurs du bien' });
    expect(await within(table).findByText('9 000,00 €')).toBeInTheDocument();
  });

  it('says in French why the last value of an asset without a purchase price cannot be deleted', async () => {
    serve(assetView());
    server.use(http.delete('*/api/v1/assets/:id/valuations/:valuationId', () => HttpResponse.json(
      { status: 422, code: 'assets.value_required', detail: 'An asset has a purchase price or at least one valuation.' }, { status: 422 })));
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=valuations`);

    await user.click(await screen.findByRole('button', { name: /^Actions pour la valeur du/ }));
    await user.click(await screen.findByRole('menuitem', { name: 'Supprimer' }));
    await user.click(await screen.findByRole('button', { name: 'Confirmer' }));

    expect(await screen.findByText('Indiquez ce que vaut ce bien : son prix d’achat ou sa valeur actuelle.')).toBeInTheDocument();
    expect(screen.queryByText(/An asset has/)).not.toBeInTheDocument();
  });

  it('shows the latest mileage reading of a vehicle with its date', async () => {
    serve(assetView({ registeredOn: '2022-03-01', mileageKm: 45000, mileageOn: '2025-06-01', fiscalHp: 5, energy: 'diesel' }));
    await renderApp(`/other-assets/${ASSET}`);

    const figures = within(await screen.findByRole('region', { name: 'Valeur du bien' }));
    expect(figures.getByText(/45\s000 km/)).toBeInTheDocument();
    expect(figures.getByText('Diesel')).toBeInTheDocument();
    expect(figures.getByText(/5 CV/)).toBeInTheDocument();
  });

  it('updates the mileage with a PUT of the whole asset', async () => {
    const puts: unknown[] = [];
    serve(assetView({ registeredOn: '2022-03-01', mileageKm: 45000, mileageOn: '2025-06-01', fiscalHp: 5, energy: 'diesel', note: null }), [], puts);
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Autres actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Mettre à jour le kilométrage' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Mettre à jour le kilométrage' }));
    await user.clear(dialog.getByLabelText('Kilométrage (km)'));
    await user.type(dialog.getByLabelText('Kilométrage (km)'), '51000');
    await user.clear(dialog.getByLabelText('Date du relevé'));
    await user.type(dialog.getByLabelText('Date du relevé'), '01/06/2026');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(puts).toEqual([expect.objectContaining({
      name: 'Citadine', kind: 'vehicle', version: 1, purchasePrice: '12000', purchasedOn: '2022-03-01',
      registeredOn: '2022-03-01', mileageKm: 51000, mileageOn: '2026-06-01', fiscalHp: 5, energy: 'diesel',
    })]));
  });

  it('shows an estimate with its base and the rate', async () => {
    serve(assetView({ valueEstimated: true, valueBase: { amount: '8000.00', currency: 'EUR' }, valueOn: '2026-06-01', depreciationRate: 12.5 }));
    await renderApp(`/other-assets/${ASSET}`);

    expect(await screen.findByText('estimée', { selector: '[data-slot="badge"]' })).toBeInTheDocument();
    expect(screen.getByText(/estimée à partir de la valeur du/)).toBeInTheDocument();
    expect(screen.getByText('12,5 % par an')).toBeInTheDocument();
  });

  it('sends the rate with the edit, folded under Personnaliser', async () => {
    const puts: unknown[] = [];
    serve(assetView({ note: null, depreciationRate: 12.5 }), [], puts);
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    expect(dialog.queryByLabelText('Perte de valeur par an (%)')).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: 'Personnaliser' }));
    expect(dialog.getByLabelText('Perte de valeur par an (%)')).toHaveValue('12,5');
    await user.clear(dialog.getByLabelText('Perte de valeur par an (%)'));
    await user.type(dialog.getByLabelText('Perte de valeur par an (%)'), '15');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(puts).toEqual([expect.objectContaining({ kind: 'vehicle', depreciationRate: 15 })]));
  });

  it('follows the kind picked in the form for the rate fold', async () => {
    serve(assetView({ kind: 'art', note: null }));
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    expect(dialog.queryByRole('button', { name: 'Personnaliser' })).not.toBeInTheDocument();
    await pick(user, 'Type', 'Véhicule');
    expect(dialog.getByRole('button', { name: 'Personnaliser' })).toBeInTheDocument();
    await pick(user, 'Type', 'Œuvre d’art');
    expect(dialog.queryByRole('button', { name: 'Personnaliser' })).not.toBeInTheDocument();
  });

  it('refuses a rate of 100 % before sending', async () => {
    const puts: unknown[] = [];
    serve(assetView({ note: null }), [], puts);
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    await user.click(dialog.getByRole('button', { name: 'Personnaliser' }));
    await user.type(dialog.getByLabelText('Perte de valeur par an (%)'), '100');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    expect(await dialog.findByText(/pourcentage entre 0 et 100 exclus/)).toBeInTheDocument();
    expect(puts).toEqual([]);
  });

  it('offers no mileage update for another kind', async () => {
    serve(assetView({ kind: 'art' }));
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Autres actions' }));
    await screen.findByRole('menuitem', { name: 'Archiver' });
    expect(screen.queryByRole('menuitem', { name: 'Mettre à jour le kilométrage' })).not.toBeInTheDocument();
  });
  const LINKED = { id: '0192f0bb-0000-7000-8000-0000000000a1', name: 'Assurance auto', price: { amount: '40.00', currency: 'EUR' }, every: { count: 3, unit: 'month' }, nextDeadline: '2026-12-01' };

  // #651: the dates not to miss, as the server gives them.
  const SUGGESTED = { on: '2027-05-01', basis: 'registration', overdue: false, suggestedOn: '2027-05-01' };

  it('shows the next inspection, the next service and the linked contract due first', async () => {
    const later = { ...LINKED, id: '0192f0bb-0000-7000-8000-0000000000a2', name: 'Assistance', nextDeadline: '2027-03-01' };
    serve(assetView({ nextInspection: SUGGESTED, nextServiceOn: '2026-01-20', subscriptions: [later, LINKED] }));
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    const figures = within(await screen.findByRole('region', { name: 'Valeur du bien' }));
    expect(figures.getByText('1 mai 2027')).toBeInTheDocument();
    expect(figures.getByText('20 janvier 2026')).toBeInTheDocument();
    expect(figures.getByText('1 décembre 2026')).toBeInTheDocument();
    expect(figures.getByText('Assurance auto')).toBeInTheDocument();
    expect(figures.queryByText('en retard')).not.toBeInTheDocument();
    await user.hover(figures.getByRole('button', { name: 'À propos : Prochain contrôle technique' }));
    expect(await screen.findByRole('tooltip')).toHaveTextContent(/Proposé d’après la date de mise en circulation/);
  });

  it('flags an overdue inspection', async () => {
    serve(assetView({ nextInspection: { on: '2023-03-01', basis: 'registration', overdue: true, suggestedOn: '2023-03-01' } }));
    await renderApp(`/other-assets/${ASSET}`);

    const figures = within(await screen.findByRole('region', { name: 'Valeur du bien' }));
    expect(figures.getByText('en retard')).toBeInTheDocument();
  });

  it('sends the household’s inspection and service dates with the edit', async () => {
    const puts: unknown[] = [];
    serve(assetView({ note: null, nextInspection: SUGGESTED }), [], puts);
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    const inspection = dialog.getByLabelText('Prochain contrôle technique');
    expect(inspection).toHaveValue('');
    expect(dialog.getByText('Vide : le 1 mai 2027, proposé par Nid.')).toBeInTheDocument();
    await user.type(inspection, '01/12/2026');
    await user.type(dialog.getByLabelText('Prochain entretien'), '20/01/2026');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(puts).toEqual([expect.objectContaining({ kind: 'vehicle', nextInspectionOn: '2026-12-01', nextServiceOn: '2026-01-20' })]));
  });

  it('goes back to the suggested inspection by clearing the household’s date', async () => {
    const puts: Record<string, unknown>[] = [];
    serve(assetView({ note: null, nextInspection: { on: '2026-12-01', basis: 'household', overdue: false, suggestedOn: '2027-05-01' } }), [], puts);
    const { user } = await renderApp(`/other-assets/${ASSET}`);

    await user.click(await screen.findByRole('button', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier le bien' }));
    expect(dialog.getByLabelText('Prochain contrôle technique')).toHaveValue('01/12/2026');
    await user.click(dialog.getByRole('button', { name: 'Revenir à la date proposée' }));
    expect(dialog.getByLabelText('Prochain contrôle technique')).toHaveValue('');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(puts).toHaveLength(1));
    expect(puts[0]).not.toHaveProperty('nextInspectionOn');
  });

  it('lists the linked subscriptions and unlinks one with a PUT', async () => {
    const unlinked: unknown[] = [];
    serve(assetView({ subscriptions: [LINKED] }));
    server.use(http.put('*/api/v1/subscriptions/:id/asset', async ({ request }) => { unlinked.push(await request.json()); return HttpResponse.json({ id: LINKED.id }); }));
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=subscriptions`);

    const table = within(await screen.findByRole('table', { name: 'Abonnements liés à ce bien' }));
    expect(table.getByRole('link', { name: 'Assurance auto' })).toHaveAttribute('href', `/subscriptions/${LINKED.id}`);
    expect(table.getByRole('row', { name: /Assurance auto/ })).toHaveTextContent('tous les 3 mois');
    await user.click(table.getByRole('button', { name: 'Actions de l’abonnement' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Délier' }));

    await waitFor(() => expect(unlinked).toEqual([{ assetId: null }]));
  });

  it('links a subscription picked in the list with a PUT', async () => {
    const linked: unknown[] = [];
    const asked: string[] = [];
    serve(assetView());
    server.use(
      http.get('*/api/v1/subscriptions', ({ request }) => {
        asked.push(new URL(request.url).search);
        return HttpResponse.json({ items: [{ id: LINKED.id, displayName: 'Assurance auto' }], groups: [], findings: [] });
      }),
      http.put('*/api/v1/subscriptions/:id/asset', async ({ request }) => { linked.push(await request.json()); return HttpResponse.json({ id: LINKED.id }); }),
    );
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=subscriptions`);

    await user.click(await screen.findByRole('button', { name: 'Lier un abonnement' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Lier un abonnement' }));
    await user.click(await dialog.findByRole('combobox'));
    await user.click(await screen.findByRole('option', { name: 'Assurance auto' }));
    await user.click(dialog.getByRole('button', { name: 'Lier' }));

    await waitFor(() => expect(linked).toEqual([{ assetId: ASSET }]));
    expect(asked[0]).toContain('asset=none'); // only the subscriptions without an asset, filtered by the server
  });

  it('shows the readable loans, the server\'s net value, and links a free loan with a PATCH (#188)', async () => {
    const patched: unknown[] = [];
    serve(assetView({ loans: [{ id: 'loan-1', name: 'Crédit auto', balance: { amount: '4000.00', currency: 'EUR' } }], netValue: { amount: '6000.00', currency: 'EUR' } }));
    server.use(
      http.get('*/api/v1/realestate/loans', () => HttpResponse.json({ items: [{ id: 'loan-2', name: 'Prêt travaux', canWrite: true }, { id: 'loan-3', name: 'Prêt de B', canWrite: false }] })),
      http.patch('*/api/v1/realestate/loans/:id', async ({ request }) => { patched.push(await request.json()); return HttpResponse.json({ id: 'loan-2' }); }),
    );
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=loans`);

    const table = await screen.findByRole('table', { name: 'Crédits qui financent ce bien' });
    expect(within(table).getByRole('link', { name: 'Crédit auto' })).toBeInTheDocument();
    expect(within(table).getByText('4 000,00 €')).toBeInTheDocument();
    expect(screen.getAllByText('6 000,00 €').length).toBeGreaterThan(0);

    await user.click(screen.getByRole('button', { name: 'Lier un crédit' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Lier un crédit' }));
    await pick(user, 'Crédit', 'Prêt travaux');
    await user.click(dialog.getByRole('button', { name: 'Lier' }));

    await waitFor(() => expect(patched).toEqual([expect.objectContaining({ assetId: ASSET, clearAsset: false })]));
  });

  it('unlinks a loan with clearAsset, and flags a loan with no exchange rate (#188)', async () => {
    const patched: unknown[] = [];
    serve(assetView({
      loans: [{ id: 'loan-1', name: 'Crédit en francs', balance: null }], netValue: { amount: '8000.00', currency: 'EUR' }, fxMissing: true,
    }));
    server.use(http.patch('*/api/v1/realestate/loans/:id', async ({ request }) => { patched.push(await request.json()); return HttpResponse.json({ id: 'loan-1' }); }));
    const { user } = await renderApp(`/other-assets/${ASSET}?tab=loans`);

    expect((await screen.findAllByText('Un crédit lié n’a pas de taux de change : il n’est pas déduit.')).length).toBe(2); // the header's net value and the loans tab
    await user.click(screen.getByRole('button', { name: 'Actions du crédit' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Délier' }));

    await waitFor(() => expect(patched).toEqual([expect.objectContaining({ clearAsset: true })]));
  });

  it('warns under the net value when a linked loan has no exchange rate', async () => {
    serve(assetView({ loans: [{ id: 'loan-1', name: 'Crédit en francs', balance: null }], netValue: { amount: '8000.00', currency: 'EUR' }, fxMissing: true }));
    await renderApp(`/other-assets/${ASSET}`);

    expect(await screen.findByText('Un crédit lié n’a pas de taux de change : il n’est pas déduit.')).toBeInTheDocument();
  });
});
