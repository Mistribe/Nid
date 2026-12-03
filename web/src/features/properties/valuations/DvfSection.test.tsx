import { screen, waitFor } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { components } from '@/api/schema';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { toasts } from '@/test/toasts';
import { PROPERTY, propertyDetail } from '../testData';

type View = components['schemas']['PropertyDvfView'];
const view = (over: Partial<View> = {}): View => ({ available: true, eligible: true, optedIn: false, dwelling: null, location: null, reason: null, ...over });
const located = { label: "10 Rue de l'Exemple 69002 Lyon", locatedAt: '2026-06-01T10:00:00Z' };
const PAGE = `/properties/${PROPERTY}?tab=valuations`;
const TITLE = 'Estimation à partir des ventes voisines';

const PROBLEM = { status: 503, code: 'core.unavailable', detail: 'Down.' };
let propertyReads = 0;

const PENDING_ID = '5b0c6d1e-0000-4000-8000-000000000001';
const suggestion = { id: PENDING_ID, kind: 'realestate.suggest_valuation', status: 'pending', targetItemId: PROPERTY, payload: {}, warnings: [], createdVia: 'system' };

function serve(initial: View, canWrite = true, fail: 'get' | 'put' | null = null, suggest: { created?: boolean; refusal?: { code: string; detail: string } } = {}, pendingProposal = false) {
  let current = initial;
  let waiting = pendingProposal;
  const sent: { method: string; body?: unknown }[] = [];
  propertyReads = 0;
  server.use(
    http.get('*/api/v1/core/proposals', () => HttpResponse.json({ items: waiting ? [suggestion] : [], total: waiting ? 1 : 0, page: 1 })),
    http.post('*/api/v1/realestate/properties/:id/dvf/suggestion', () => {
      sent.push({ method: 'POST' });
      if (suggest.refusal) return HttpResponse.json({ status: 422, ...suggest.refusal }, { status: 422 });
      waiting = true;
      return HttpResponse.json({ created: suggest.created ?? true });
    }),
    http.get('*/api/v1/realestate/properties/:id', () => { propertyReads += 1; return HttpResponse.json(propertyDetail({ canWrite })); }),
    http.get('*/api/v1/realestate/properties/:id/dvf', () => fail === 'get' ? HttpResponse.json(PROBLEM, { status: 503 }) : HttpResponse.json(current)),
    http.put('*/api/v1/realestate/properties/:id/dvf', async ({ request }) => {
      const body = (await request.json()) as { dwelling: 'flat' | 'house' };
      sent.push({ method: 'PUT', body });
      if (fail === 'put') return HttpResponse.json({ status: 422, code: 'realestate.dvf_disabled', detail: 'Disabled.' }, { status: 422 });
      current = view({ optedIn: true, dwelling: body.dwelling, location: located });
      return HttpResponse.json(current);
    }),
    http.delete('*/api/v1/realestate/properties/:id/dvf', () => {
      sent.push({ method: 'DELETE' });
      current = view({ available: current.available, reason: current.available ? null : 'disabled' });
      return HttpResponse.json(current);
    }),
  );
  return sent;
}

describe('DVF section', () => {
  beforeAll(async () => { await import('../PropertyDetailPage'); }, 30_000);

  it.each([[{ available: false }], [{ eligible: false }]])('is absent when %j', async (over) => {
    serve(view(over));
    await renderApp(PAGE);
    await screen.findByRole('region', { name: 'Estimations' });
    expect(screen.queryByRole('region', { name: TITLE })).toBeNull();
  });

  it('is read-only text without write access', async () => {
    serve(view({ optedIn: true, dwelling: 'flat', location: located }), false);
    await renderApp(PAGE);
    await screen.findByRole('region', { name: TITLE });
    expect(screen.queryByRole('switch')).toBeNull();
    expect(screen.getByText(`Activée · Situé : ${located.label}`)).toBeInTheDocument();
  });

  it('asks the dwelling on switch on, then sends it', async () => {
    const sent = serve(view());
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('switch', { name: 'Suggérer une estimation' }));
    expect(sent).toEqual([]);
    await user.click(await screen.findByRole('radio', { name: 'Maison' }));
    expect(await screen.findByText(`Situé : ${located.label}`)).toBeInTheDocument();
    expect(sent).toEqual([{ method: 'PUT', body: { dwelling: 'house' } }]);
  });

  it('opts out on switch off', async () => {
    const sent = serve(view({ optedIn: true, dwelling: 'flat', location: located }));
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('switch', { name: 'Suggérer une estimation' }));
    await screen.findByRole('switch', { name: 'Suggérer une estimation', checked: false });
    expect(sent).toEqual([{ method: 'DELETE' }]);
  });

  it.each([
    ['no_address', 'Ajoutez l’adresse postale dans Réglages pour situer le bien'],
    ['not_found', 'Adresse introuvable : précisez-la dans Réglages'],
    ['pending', 'Localisation en attente.'],
  ] as const)('says what %s means', async (reason, sentence) => {
    serve(view({ optedIn: true, dwelling: 'flat', reason }));
    await renderApp(PAGE);
    expect(await screen.findByText(sentence)).toBeInTheDocument();
  });

  it('retries a pending location with the chosen dwelling', async () => {
    const sent = serve(view({ optedIn: true, dwelling: 'flat', reason: 'pending' }));
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('button', { name: 'Réessayer' }));
    expect(await screen.findByText(`Situé : ${located.label}`)).toBeInTheDocument();
    expect(sent).toEqual([{ method: 'PUT', body: { dwelling: 'flat' } }]);
    expect(screen.queryByRole('button', { name: 'Réessayer' })).toBeNull();
  });

  it('reads the property again after an opt-in, whose version moved', async () => {
    serve(view());
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('switch', { name: 'Suggérer une estimation' }));
    const before = propertyReads;
    await user.click(await screen.findByRole('radio', { name: 'Maison' }));
    await waitFor(() => expect(propertyReads).toBeGreaterThan(before));
  });

  it('lets an opted-in property opt out while the administrator has it off', async () => {
    const sent = serve(view({ available: false, optedIn: true, dwelling: 'flat', reason: 'disabled' }));
    const { user } = await renderApp(PAGE);
    expect(await screen.findByText('Les ventes publiques sont désactivées par l’administrateur.')).toBeInTheDocument();
    expect(screen.queryByRole('switch')).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Désactiver pour ce bien' }));
    await waitFor(() => expect(screen.queryByRole('region', { name: TITLE })).toBeNull());
    expect(sent).toEqual([{ method: 'DELETE' }]);
  });

  it('says so when the read fails', async () => {
    serve(view(), true, 'get');
    await renderApp(PAGE);
    expect(await screen.findByRole('alert')).toBeInTheDocument();
  });

  it('shows a refused opt-in and keeps the choice for a retry', async () => {
    serve(view(), true, 'put');
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('switch', { name: 'Suggérer une estimation' }));
    await user.click(await screen.findByRole('radio', { name: 'Maison' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: 'Appartement' })).toBeEnabled();
  });

  it('drops a refused opt-in when switched off before any opt-in', async () => {
    serve(view(), true, 'put');
    const { user } = await renderApp(PAGE);
    const toggle = await screen.findByRole('switch', { name: 'Suggérer une estimation' });
    await user.click(toggle);
    await user.click(await screen.findByRole('radio', { name: 'Maison' }));
    expect(await screen.findByRole('alert')).toBeInTheDocument();
    await user.click(toggle);
    expect(screen.queryByRole('alert')).toBeNull();
  });

  it('sends nothing when switched on then off without a choice', async () => {
    const sent = serve(view());
    const { user } = await renderApp(PAGE);
    const toggle = await screen.findByRole('switch', { name: 'Suggérer une estimation' });
    await user.click(toggle);
    await user.click(toggle);
    expect(screen.queryByRole('radio', { name: 'Maison' })).toBeNull();
    expect(sent).toEqual([]);
  });

  it('is read-only text with a reason too', async () => {
    serve(view({ optedIn: true, dwelling: 'flat', reason: 'not_found' }), false);
    await renderApp(PAGE);
    expect(await screen.findByText('Activée')).toBeInTheDocument();
  });

  const ready = view({ optedIn: true, dwelling: 'flat', location: located });

  it('Recalculer_posts_and_announces_the_suggestion', async () => {
    const sent = serve(ready);
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('button', { name: 'Recalculer' }));
    await waitFor(() => expect(toasts()).toHaveTextContent('Suggestion envoyée dans À valider.'));
    expect(sent).toEqual([{ method: 'POST' }]);
    expect(await screen.findByText('Suggestion en attente dans À valider')).toBeInTheDocument();
  });

  it('Says_when_it_was_already_pending', async () => {
    serve(ready, true, null, { created: false });
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('button', { name: 'Recalculer' }));
    await waitFor(() => expect(toasts()).toHaveTextContent('Cette suggestion attend déjà dans À valider.'));
  });

  it('Too_few_names_the_surface_to_check', async () => {
    serve(ready, true, null, { refusal: { code: 'realestate.dvf_too_few_sales', detail: 'Server text.' } });
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('button', { name: 'Recalculer' }));
    expect(await screen.findByText('Trop peu de ventes comparables : même type de bien, surface à 30 % près, à moins de 5 km. Vérifiez la surface du bien dans Réglages.')).toBeInTheDocument();
  });

  it('Shows_the_pending_suggestion_with_its_link', async () => {
    serve(ready, true, null, {}, true);
    await renderApp(PAGE);
    expect(await screen.findByText('Suggestion en attente dans À valider')).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Voir' })).toHaveAttribute('href', `/proposals/${PENDING_ID}`);
  });

  it('No_recalculate_until_located', async () => {
    serve(view({ optedIn: true, dwelling: 'flat', reason: 'pending' }));
    await renderApp(PAGE);
    await screen.findByText('Localisation en attente.');
    expect(screen.queryByRole('button', { name: 'Recalculer' })).toBeNull();
  });

  it('A_reader_sees_no_recalculate', async () => {
    // The server lists only the proposals the viewer can decide: a reader gets none.
    serve(ready, false);
    await renderApp(PAGE);
    await screen.findByText(`Activée · Situé : ${located.label}`);
    expect(screen.queryByRole('button', { name: 'Recalculer' })).toBeNull();
  });

  it('Drops_an_old_refusal_after_opting_out', async () => {
    serve(ready, true, null, { refusal: { code: 'realestate.dvf_too_few_sales', detail: 'Server text.' } });
    const { user } = await renderApp(PAGE);
    await user.click(await screen.findByRole('button', { name: 'Recalculer' }));
    await screen.findByText(/Trop peu de ventes comparables/);
    await user.click(screen.getByRole('switch', { name: 'Suggérer une estimation' }));
    await waitFor(() => expect(screen.queryByText(/Trop peu de ventes comparables/)).toBeNull());
  });

  it('Keeps_the_pending_line_when_the_administrator_turns_it_off', async () => {
    serve(view({ available: false, optedIn: true, dwelling: 'flat', reason: 'disabled' }), true, null, {}, true);
    await renderApp(PAGE);
    expect(await screen.findByText('Suggestion en attente dans À valider')).toBeInTheDocument();
  });
});
