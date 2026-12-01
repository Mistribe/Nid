import { screen, waitFor, within } from '@testing-library/react';
import { HttpResponse, http } from 'msw/http';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { resetFocus } from './focus';
import { proposal } from './testData';
import { serve } from './testServe';

const comparables = Array.from({ length: 10 }, (_, i) => ({
  soldOn: `2025-09-${String(10 + i)}`, surfaceM2: '50.00', rooms: 2, price: '150000.00', pricePerM2: '3000.00', distanceM: 460 - i * 40,
}));
const dvfBlock = (over: Record<string, unknown> = {}) => ({
  value: '150000.00', low: '135000.00', high: '165000.00', medianPerM2: '3000.00', surfaceM2: '50.00', confidence: 'medium',
  reasons: [{ code: 'few_sales', count: 10 }, { code: 'old_sales', newest: '2025-09-12' }, { code: 'spread', percent: 32 }],
  count: 10, discarded: 2, newestSale: '2025-09-12', radiusM: 1000, since: '2023-12-01', comparables, ...over,
});
const suggestion = (dvf = dvfBlock()) => proposal({
  kind: 'realestate.suggest_valuation', targetItemId: '00000000-0000-7000-8000-0000000000f1', targetName: 'Appartement Lyon', subjectKey: 'p1', sourceLabel: null,
  createdVia: 'job', payload: { asOf: '2026-12-01', amount: { amount: '150000.00', currency: 'EUR' }, dvf },
});
const preview = {
  current: null,
  previous: { asOf: '2025-12-31', amount: { amount: '140000.00', currency: 'EUR' } },
  proposed: { asOf: '2026-12-01', amount: { amount: '150000.00', currency: 'EUR' } },
};

/** #11 §5.5: a valuation suggested from the public sales around a property; only its amount is edited. */
describe('Une estimation à partir des ventes voisines', () => {
  beforeEach(resetFocus);
  beforeAll(async () => { await import('./ProposalDetailPage'); });

  it('Shows_value_range_confidence_and_reasons', async () => {
    const p = suggestion();
    serve([p], { preview });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByRole('heading', { level: 1, name: 'Estimation DVF' })).toBeInTheDocument();
    expect(screen.getByText(/150\s000,00\s€ · entre 135\s000,00\s€ et 165\s000,00\s€/)).toBeInTheDocument();
    expect(screen.getByText('Confiance moyenne')).toBeInTheDocument();
    expect(screen.getByText('10 ventes seulement')).toBeInTheDocument();
    expect(screen.getByText('la plus récente date de septembre 2025')).toBeInTheDocument();
    expect(screen.getByText('prix au m² très dispersés (32 %)')).toBeInTheDocument();
  });

  it('Shows_the_surface_used', async () => {
    const p = suggestion();
    serve([p], { preview });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText(/Surface utilisée : 50 m² · prix médian 3\s000,00\s€ \/ m²/)).toBeInTheDocument();
  });

  it('Shows_the_basis_newest_sale_and_the_gap_line', async () => {
    const p = suggestion();
    serve([p], { preview });
    const { unmount } = await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText('10 ventes à moins de 1 km depuis décembre 2023')).toBeInTheDocument();
    expect(screen.getByText('Vente la plus récente : 12 septembre 2025')).toBeInTheDocument();
    expect(screen.getByText('Données publiées avec environ six mois de retard.')).toBeInTheDocument();
    expect(screen.getByText('2 ventes écartées (prix hors norme)')).toBeInTheDocument();
    unmount();

    const all = suggestion(dvfBlock({ radiusM: 5000, since: null, discarded: 0 }));
    serve([all], { preview });
    await renderApp(`/proposals/${all.id}`);
    expect(await screen.findByText('10 ventes à moins de 5 km, toutes années chargées')).toBeInTheDocument();
    expect(screen.queryByText(/ventes? écartées?/)).toBeNull();
  });

  it('Lists_the_comparables', async () => {
    const p = suggestion();
    serve([p], { preview });
    await renderApp(`/proposals/${p.id}`);

    const rows = within(await screen.findByRole('table', { name: 'Ventes comparables' })).getAllByRole('row').slice(1);
    expect(rows).toHaveLength(10);
    expect(rows[0]).toHaveTextContent(/100 m/);
    expect(rows[9]).toHaveTextContent(/460 m/);
    expect(rows[0]).toHaveTextContent(/3\s000,00\s€/);
    expect(screen.queryByText(/plus proches sur/)).toBeNull();
  });

  it('Shows_a_dash_for_unknown_rooms', async () => {
    const p = suggestion(dvfBlock({ comparables: dvfBlock().comparables.map((c: object) => ({ ...c, rooms: null })) }));
    serve([p], { preview });
    await renderApp(`/proposals/${p.id}`);

    const rows = within(await screen.findByRole('table', { name: 'Ventes comparables' })).getAllByRole('row').slice(1);
    expect(rows[0]).toHaveTextContent('—');
    expect(rows[0]).not.toHaveTextContent('null');
    expect(screen.getByRole('region', { name: 'Ventes comparables' })).toHaveAttribute('tabindex', '0');
  });

  it('Says_when_the_list_is_cut', async () => {
    const p = suggestion(dvfBlock({ count: 140 }));
    serve([p], { preview });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText('10 plus proches sur 140')).toBeInTheDocument();
  });

  it('Says_a_same_day_estimate_will_be_replaced', async () => {
    const p = suggestion();
    serve([p], { preview: { ...preview, current: { asOf: '2026-12-01', amount: { amount: '145000.00', currency: 'EUR' } } } });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText('Une estimation existe déjà à cette date : elle sera remplacée.')).toBeInTheDocument();
  });

  it('Only_the_amount_is_edited', async () => {
    const p = suggestion();
    const sent = serve([p], { preview });
    const { user, unmount } = await renderApp(`/proposals/${p.id}`);

    expect(screen.queryByLabelText('Date')).toBeNull();
    const amount = await screen.findByLabelText('Montant (EUR)');
    await user.clear(amount);
    await user.type(amount, '150000,00');
    await user.click(screen.getByRole('button', { name: 'Approuver' }));
    await waitFor(() => expect(sent.approve).toEqual({ version: 1 }));
    unmount();

    const q = suggestion();
    const edited = serve([q], { preview });
    const again = await renderApp(`/proposals/${q.id}`);
    const field = await screen.findByLabelText('Montant (EUR)');
    await again.user.clear(field);
    await again.user.type(field, '180000');
    await again.user.click(screen.getByRole('button', { name: 'Approuver' }));
    await waitFor(() => expect(edited.approve).toEqual({
      version: 1, editedPayload: { asOf: '2026-12-01', amount: { amount: '180000', currency: 'EUR' }, dvf: dvfBlock() },
    }));
  });

  it('A_refused_approval_is_said_in_french', async () => {
    const p = suggestion();
    serve([p], { preview });
    server.use(http.post('*/api/v1/core/proposals/:id/approve', () => HttpResponse.json(
      { status: 422, code: 'realestate.dvf_not_opted_in', detail: 'The property is not opted in.' }, { status: 422 })));
    const { user } = await renderApp(`/proposals/${p.id}`);

    await user.click(await screen.findByRole('button', { name: 'Approuver' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Activez l’estimation à partir des ventes voisines pour ce bien, puis recalculez.');
  });
});
