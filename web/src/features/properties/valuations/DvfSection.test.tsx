import { screen } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { components } from '@/api/schema';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { PROPERTY, propertyDetail } from '../testData';

type View = components['schemas']['PropertyDvfView'];
const view = (over: Partial<View> = {}): View => ({ available: true, eligible: true, optedIn: false, dwelling: null, location: null, reason: null, ...over });
const located = { label: "10 Rue de l'Exemple 69002 Lyon", locatedAt: '2026-06-01T10:00:00Z' };
const PAGE = `/properties/${PROPERTY}?tab=valuations`;
const TITLE = 'Estimation à partir des ventes voisines';

const PROBLEM = { status: 503, code: 'core.unavailable', detail: 'Down.' };

function serve(initial: View, canWrite = true, fail: 'get' | 'put' | null = null) {
  let current = initial;
  const sent: { method: string; body?: unknown }[] = [];
  server.use(
    http.get('*/api/v1/realestate/properties/:id', () => HttpResponse.json(propertyDetail({ canWrite }))),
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
      current = view();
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
    ['no_address', "Ajoutez l'adresse postale dans Réglages pour situer le bien"],
    ['not_found', 'Adresse introuvable : précisez-la dans Réglages'],
    ['pending', 'Localisation en attente : réessayez plus tard'],
  ] as const)('says what %s means', async (reason, sentence) => {
    serve(view({ optedIn: true, dwelling: 'flat', reason }));
    await renderApp(PAGE);
    expect(await screen.findByText(sentence)).toBeInTheDocument();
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
});
