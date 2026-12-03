import { screen, waitFor, within } from '@testing-library/react';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import { expectNoAxeViolations } from '@/test/axe';
import { renderApp } from '@/test/renderApp';
import { resetFocus } from './focus';
import { proposal } from './testData';
import { serve } from './testServe';

const categorise = (over: Parameters<typeof proposal>[0] = {}) => proposal({
  kind: 'banking.categorise_transactions', targetItemId: null, targetName: null, subjectKey: null, sourceLabel: null, createdVia: 'mcp',
  payload: { lines: [
    { transactionId: 'l1', categoryId: 'c1' }, { transactionId: 'l2', categoryId: 'c1' }, { transactionId: 'l3', categoryId: 'c2' },
  ] },
  ...over,
});
const categorisePreview = {
  count: 3,
  hidden: 1,
  lines: [
    { transactionId: 'l1', bookedOn: '2026-10-05', label: 'CARREFOUR CITY', accountName: 'Courant B', amount: '-30.00', currency: 'EUR', current: null, proposed: 'Courses', applies: true },
    { transactionId: 'l2', bookedOn: '2026-10-06', label: 'DECATHLON', accountName: 'Courant A', amount: '-25.00', currency: 'EUR', current: 'Divers', proposed: 'Sport', applies: false },
  ],
};

/** Spec §Hints and the assistant: the assistant's categories for a batch of bank lines, approved as proposed or rejected. */
describe('Des catégories d’opérations bancaires', () => {
  beforeEach(resetFocus);
  beforeAll(async () => { await import('./ProposalDetailPage'); await import('./ProposalsPage'); });

  it('lists the lines that will change apart from the others, and counts both', async () => {
    const p = categorise();
    const sent = serve([p], { preview: categorisePreview });
    const { user, container } = await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByRole('heading', { level: 1, name: 'Catégories d’opérations bancaires' })).toBeInTheDocument();
    expect(screen.queryByText('Nouvel élément')).toBeNull();
    // Three proposed: one applies, one a person chose, one on an account the reader does not see.
    expect(screen.getByText('1 catégorie sera appliquée. 2 opérations ne seront pas modifiées. Parmi elles, 1 est sur un compte que vous ne voyez pas.')).toBeInTheDocument();
    const applied = within(screen.getByRole('table', { name: 'Catégories à appliquer' })).getAllByRole('row');
    expect(applied).toHaveLength(2);
    expect(applied[1]).toHaveTextContent(/5 oct. 2026.*CARREFOUR CITY.*Courant B.*-30,00\s€.*—.*Courses/);
    const left = within(screen.getByRole('region', { name: 'Opérations non modifiées' }));
    expect(left.getByText(/a déjà été choisie ou validée par une personne/)).toBeInTheDocument();
    const rows = within(left.getByRole('table')).getAllByRole('row');
    expect(rows).toHaveLength(2);
    expect(rows[1]).toHaveTextContent(/DECATHLON.*Courant A.*-25,00\s€.*Divers.*Sport/);
    expect(screen.queryByRole('textbox')).toBeNull();
    await expectNoAxeViolations(container);

    await user.click(screen.getByRole('button', { name: 'Approuver' }));
    await waitFor(() => expect(sent.approve).toEqual({ version: 1 }));
  });

  it('names the current and the proposed category of each line on a phone too', async () => {
    const p = categorise();
    serve([p], { preview: categorisePreview });
    await renderApp(`/proposals/${p.id}`);

    const item = within(await screen.findByRole('list', { name: 'Opérations non modifiées' })).getByRole('listitem');
    expect(item).toHaveTextContent(/DECATHLON.*-25,00\s€.*Courant A.*Catégorie actuelle\s: Divers.*Catégorie proposée\s: Sport/);
  });

  it('says only what applies when every line will change', async () => {
    const p = categorise();
    serve([p], { preview: { count: 1, hidden: 0, lines: [categorisePreview.lines[0]] } });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText('1 catégorie sera appliquée.')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Opérations non modifiées' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Approuver' })).toBeEnabled();
  });

  it('cannot be approved when no line would change', async () => {
    const p = categorise();
    serve([p], { preview: { count: 3, hidden: 2, lines: [categorisePreview.lines[1]] } });
    await renderApp(`/proposals/${p.id}`);

    expect(await screen.findByText('3 opérations ne seront pas modifiées. Parmi elles, 2 sont sur des comptes que vous ne voyez pas.')).toBeInTheDocument();
    expect(screen.queryByRole('table', { name: 'Catégories à appliquer' })).toBeNull();
    const approve = screen.getByRole('button', { name: 'Approuver' });
    expect(approve).toBeDisabled();
    expect(approve).toHaveAccessibleDescription('Aucune opération ne serait modifiée : rejetez la proposition.');
    expect(screen.queryByText(/approuvez, ou rejetez/)).toBeNull();
    expect(screen.getByRole('button', { name: 'Rejeter' })).toBeEnabled();
  });

  it('tells, once approved, how many lines were applied and how many were left unchanged', async () => {
    const p = categorise({ status: 'approved', decidedAt: '2026-10-17T08:00:00+00:00', decidedByPersonId: 'a', appliedRefs: ['l1', 'l3'] });
    serve([p], { preview: categorisePreview });
    await renderApp(`/proposals/${p.id}`);
    expect(await screen.findByText('2 appliquées, 1 non modifiée')).toBeInTheDocument();
  });

  it('is listed by its count of lines', async () => {
    serve([categorise()]);
    await renderApp('/proposals');
    const table = within(await screen.findByRole('table', { name: 'Liste des propositions' }));
    expect(table.getByRole('link', { name: '3 opérations bancaires à catégoriser' })).toBeInTheDocument();
  });
});
