import { screen, waitFor, within } from '@testing-library/react';
import { HttpResponse, http } from 'msw/http';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { ProposalDetail, ProposalView } from '@/api/proposals';
import { expectNoAxeViolations } from '@/test/axe';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { resetFocus } from './focus';
import { proposal } from './testData';
import { preview, serve } from './testServe';

type Overlap = ProposalDetail['overlaps'][number];
const overlap = (over: Partial<Overlap> = {}): Overlap => ({
  id: '00000000-0000-7000-8000-0000000000d1', kind: 'subscriptions.set_insurance', status: 'approved', createdByPersonId: 'a',
  decidedByPersonId: 'a', decidedAt: '2026-10-17T09:00:00+00:00', ...over,
});
const insurance = (over: Partial<ProposalView> = {}) => proposal({
  kind: 'subscriptions.set_insurance', targetName: 'Assurance habitation', subjectKey: null, payload: { id: 'x', body: { kind: 'home' } }, ...over,
});
const TITLE = 'Un changement a été approuvé depuis cette proposition';
const refuse = (code: string) => server.use(http.post('*/api/v1/core/proposals/:id/approve', () =>
  HttpResponse.json({ status: 409, code, detail: 'English' }, { status: 409 })));

describe('A proposal another adult’s overlaps (#855)', () => {
  beforeEach(resetFocus);
  beforeAll(async () => { await import('./ProposalDetailPage'); });

  it('tells what was approved, then asks before it acknowledges it', async () => {
    const p = insurance();
    const sent = serve([p], { preview: {}, overlaps: [overlap()] });
    const { user, container } = await renderApp(`/proposals/${p.id}`);

    const notice = await screen.findByRole('region', { name: TITLE });
    await waitFor(() => expect(notice).toHaveTextContent(/approuvée par Camille le 17/));
    expect(within(notice).getByRole('link')).toHaveAttribute('href', `/proposals/${overlap().id}`);
    await expectNoAxeViolations(container);

    const approve = screen.getByRole('button', { name: 'Approuver' });
    await user.click(approve);
    await user.click(within(await screen.findByRole('alertdialog', { name: 'Approuver quand même ?' })).getByRole('button', { name: 'Annuler' }));
    expect(sent.approve).toBeUndefined();
    expect(approve).toHaveFocus();

    await user.click(approve);
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(sent.approve).toEqual({ version: 1, acknowledged: [overlap().id] }));
  });

  it('asks the same of a kind with its own form', async () => {
    const p = proposal();
    const sent = serve([p], { overlaps: [overlap({ kind: 'investments.record_valuation' })] });
    const { user } = await renderApp(`/proposals/${p.id}`);

    await user.click(await screen.findByRole('button', { name: 'Approuver' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));

    await waitFor(() => expect(sent.approve).toEqual({ version: 1, acknowledged: [overlap().id] }));
  });

  it('only mentions a pending one', async () => {
    const p = insurance();
    const sent = serve([p], { preview: {}, overlaps: [overlap({ status: 'pending', decidedByPersonId: null, decidedAt: null })] });
    const { user } = await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByRole('region', { name: /a aussi une proposition en attente/ })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: TITLE })).toBeNull();
    await user.click(screen.getByRole('button', { name: 'Approuver' }));
    await waitFor(() => expect(sent.approve).toEqual({ version: 1 }));
  });

  it('links nothing without a target: only its submitter opens it', async () => {
    const p = insurance({ kind: 'core.set_retirement', targetItemId: null, targetName: null });
    serve([p], { preview: {}, overlaps: [overlap({ kind: 'core.set_retirement' })] });
    await renderApp(`/proposals/${p.id}`);

    expect(within(await screen.findByRole('region', { name: TITLE })).queryByRole('link')).toBeNull();
  });

  it('« Recharger » on a page left open shows the approval and asks', async () => {
    const p = insurance();
    serve([p], { preview: {} });
    let overlaps: Overlap[] = [];
    server.use(http.get('*/api/v1/core/proposals/:id', () => HttpResponse.json({ proposal: p, preview, canDecide: true, overlaps })));
    refuse('core.proposal_overlap');
    const { user } = await renderApp(`/proposals/${p.id}`);

    await user.click(await screen.findByRole('button', { name: 'Approuver' }));
    expect(await screen.findByText(/vient d’être approuvée/)).toBeInTheDocument();
    overlaps = [overlap()];
    await user.click(screen.getByRole('button', { name: 'Recharger' }));

    expect(await screen.findByRole('region', { name: TITLE })).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText(/vient d’être approuvée/)).toBeNull());
    await user.click(screen.getByRole('button', { name: 'Approuver' }));
    expect(await screen.findByRole('alertdialog')).toBeInTheDocument();
  });

  it('a stale replayed write is told to be rejected, then and after a reload', async () => {
    const p = insurance({ kind: 'goals.edit_goal', warnings: [{ code: 'apply_failed', severity: 'error', message: 'goals.conflict: Changed.', field: null }] });
    serve([p], { preview: {} });
    refuse('goals.conflict');
    const { user } = await renderApp(`/proposals/${p.id}`);

    expect(await screen.findAllByText(/rejetez-la et demandez-en une nouvelle/)).toHaveLength(1);
    await user.click(screen.getByRole('button', { name: 'Approuver' }));

    await waitFor(() => expect(screen.getByRole('alert')).toHaveTextContent(/rejetez-la et demandez-en une nouvelle/));
    expect(screen.queryByText(/erreur inattendue/)).toBeNull();
  });
});
