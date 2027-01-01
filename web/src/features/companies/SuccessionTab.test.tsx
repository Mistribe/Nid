import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { CompanyDetail, Succession } from '@/api/companies';
import { expectNoAxeViolations } from '@/test/axe';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ALICE, BOB, COMPANY, companyDetail, PART_BOB, PART_PAUL, PEOPLE } from './testData';

type Heir = Succession['scenarios'][number]['heirs'][number];
const LEA = '01926b9e-0000-7000-8000-00000000000c';
const heir = (over: Partial<Heir>): Heir => ({
  link: 'child', personId: null, name: null, full: '1/2', bare: null, use: null, received: '97950.00', allowance: '100000.00', giftsCounted: '0.00', taxable: '0.00', duties: '0.00', brackets: [], ...over,
});
const none = (reason: string): Succession => ({ id: COMPANY, reason, estate: null, assets: [], lifeInsurance: null, partnerAge: null, usufructPercent: null, scenarios: [], warnings: [] });

/** The succession spec's second example, with Alice's past gift. */
const PAUL: Succession = {
  ...none(''), reason: null, warnings: ['gifts_unequal', 'a_later_code'],
  estate: { sharesValue: '38000.00', owed: '0.00', otherAssets: '350000.00', otherAssetsTyped: true, furniture: '19400.00', funeral: '1500.00', net: '405900.00' },
  scenarios: [{ option: 'only', duties: '49568.00',
    heirs: [
      heir({ personId: ALICE, received: '202950.00', giftsCounted: '60000.00', taxable: '162950.00', duties: '30784.00', brackets: [{ ratePercent: '5', amount: '8072.00', duties: '403.60' }] }),
      heir({ name: 'Marc', received: '202950.00', taxable: '102950.00', duties: '18784.00' }),
    ],
    split: [{ personId: ALICE, name: null, shares: 500, bare: 0, useOf: 0 }, { personId: BOB, name: null, shares: 400, bare: 0, useOf: 0 }, { personId: null, name: 'Marc', shares: 100, bare: 0, useOf: 0 }] }],
};
/** The fourth: Bob, married to Alice, one child, Léa. */
const BOBS: Succession = {
  ...none(''), reason: null, warnings: ['couple_assets', 'valuation_stale'], lifeInsurance: '40000.00', partnerAge: 45, usufructPercent: '60',
  estate: { sharesValue: '38000.00', owed: '2500.00', otherAssets: '100000.00', otherAssetsTyped: false, furniture: '6900.00', funeral: '1500.00', net: '143400.00' },
  assets: [{ id: 'x1', module: 'investments', name: 'Livret', amount: '100000.00' }, { id: 'x2', module: 'investments', name: 'Compte-titres', amount: null }],
  scenarios: [
    { option: 'usufruct', duties: '0.00', heirs: [heir({ link: 'partner', personId: ALICE, full: null, use: '1', allowance: '0.00' }), heir({ personId: LEA, full: null, bare: '1', received: '57360.00' })],
      split: [{ personId: ALICE, name: null, shares: 600, bare: 0, useOf: 200 }, { personId: LEA, name: null, shares: 200, bare: 200, useOf: 0 }, { personId: null, name: 'Paul', shares: 200, bare: 0, useOf: 0 }] },
    { option: 'quarter', duties: '378.00', heirs: [heir({ link: 'partner', personId: ALICE, full: '1/4', allowance: '0.00' }), heir({ personId: LEA, full: '3/4', duties: '378.00' })],
      split: [{ personId: ALICE, name: null, shares: 650, bare: 0, useOf: 0 }] },
  ],
};

async function open(answer: Succession, partner = PART_PAUL, over: Partial<CompanyDetail> = {}) {
  server.use(
    http.get('*/api/v1/core/persons', () => HttpResponse.json([...PEOPLE, { id: LEA, kind: 'dependent', displayName: 'Léa', email: null }])),
    http.get('*/api/v1/realestate/companies/:id', () => HttpResponse.json(companyDetail(over))),
    http.get('*/api/v1/realestate/companies/:id/partners/:partner/succession', ({ params }) => HttpResponse.json(params.partner === partner ? answer : none('estate.situation_missing'))),
  );
  const app = await renderApp(`/companies/${COMPANY}?tab=succession&partner=${partner}`);
  await screen.findByText('Cette estimation ne remplace pas un notaire.');
  return app;
}
const text = (element: HTMLElement) => element.textContent.replace(/\s/g, ' ');

describe('SuccessionTab', () => {
  beforeAll(async () => { await import('./CompanyDetailPage'); await import('./SuccessionTab'); }, 30_000);

  it('explains what is missing and offers to fill it in, to the owners only', async () => {
    const { unmount } = await open(none('estate.situation_missing'));
    expect(await screen.findByText(/^Pour savoir qui recevrait les parts de Paul/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Renseigner sa situation' })).toHaveAttribute('href', `/companies/${COMPANY}/partners/${PART_PAUL}/family`);
    unmount();

    await open(none('estate.situation_missing'), PART_PAUL, { canChangePartners: false });
    expect(await screen.findByText(/^Seules les personnes du foyer associées/)).toBeInTheDocument();
    expect(screen.queryByRole('link', { name: 'Renseigner sa situation' })).not.toBeInTheDocument();
  });

  it('shows the estate, who receives what, the SCI afterwards and the steps, as the server sent them', async () => {
    const { user, container } = await open(PAUL);

    const estate = await screen.findByRole('region', { name: 'Succession de Paul' });
    for (const figure of ['38 000,00 €', '350 000,00 €', '19 400,00 €', '-1 500,00 €', '405 900,00 €']) expect(text(estate)).toContain(figure);
    expect(text(estate)).not.toContain('Dû par la SCI');
    const rows = within(screen.getByRole('table', { name: 'Qui reçoit quoi' })).getAllByRole('row').slice(1);
    await waitFor(() => expect(rows.map((r) => within(r).getAllByRole('cell').map(text))).toEqual([
      ['Aliceenfant', '1/2', '202 950,00 €', '100 000,00 €', '30 784,00 €'],
      ['Marcenfant', '1/2', '202 950,00 €', '100 000,00 €', '18 784,00 €'],
    ]));
    expect(within(screen.getByRole('list', { name: 'La SCI après' })).getAllByRole('listitem').map(text)).toEqual(['Alice : 500', 'Bob : 400', 'Marc : 100']);

    // The notes come before the figures; a code without a sentence is left out.
    const notes = screen.getByRole('list', { name: 'À savoir' });
    expect(notes.compareDocumentPosition(estate)).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    expect(within(notes).getAllByRole('listitem')).toHaveLength(2);
    expect(notes).toHaveTextContent('Des donations inégales');
    expect(notes).not.toHaveTextContent('a_later_code');

    await user.click(screen.getByRole('button', { name: 'Voir le calcul' }));
    expect(text(container)).toContain('Donations de moins de 15 ans60 000,00 €');
    expect(text(container)).toContain('5 % de 8 072,00 €403,60 €');
    await expectNoAxeViolations(container);
  });

  it('writes every percentage of a part with a comma', async () => {
    const [first, ...others] = BOBS.scenarios;
    await open({ ...BOBS, scenarios: [{ ...first!, heirs: first!.heirs.map((h) => ({ ...h, full: '10.5%', bare: '44.75%', use: null })) }, ...others] }, PART_BOB);
    expect((await screen.findAllByText('10,5% + 44,75% en nue-propriété')).length).toBeGreaterThan(0);
  });

  it('tells a typed amount from Nid’s own, even when Nid knows of nothing', async () => {
    const nothing = { ...BOBS, warnings: [], assets: [], estate: { ...BOBS.estate!, otherAssets: '0.00' } };
    const { unmount } = await open(nothing, PART_BOB);
    expect(await screen.findByText('Selon Nid')).toBeInTheDocument();
    expect(screen.queryByText('Montant saisi')).not.toBeInTheDocument();
    expect(screen.getByText('Seuls les biens que vous voyez dans Nid sont comptés.')).toBeInTheDocument();
    unmount();

    await open({ ...nothing, estate: { ...nothing.estate, otherAssetsTyped: true } }, PART_BOB);
    expect(await screen.findByText('Montant saisi')).toBeInTheDocument();
    expect(screen.queryByText('Seuls les biens que vous voyez dans Nid sont comptés.')).not.toBeInTheDocument();
  });

  it('shows the spouse’s two options without recommending one, and life insurance apart', async () => {
    const { container, user } = await open(BOBS, PART_BOB);

    const [use, quarter] = [await screen.findByRole('region', { name: 'L’usufruit de tout' }), screen.getByRole('region', { name: 'Un quart en pleine propriété' })];
    expect(screen.getByText(/Nid n’en conseille aucune/)).toBeInTheDocument();
    expect(text(use)).toContain('À 45 ans, l’usufruit compte pour 60 %');
    expect(text(quarter)).not.toContain('À 45 ans');
    await waitFor(() => expect(within(within(use).getByRole('list', { name: 'La SCI après' })).getAllByRole('listitem').map(text)).toEqual(['Alice : 600 + l’usufruit de 200 parts', 'Léa : 200 parts en nue-propriété', 'Paul : 200']));
    expect(text(within(use).getByRole('table'))).toContain('usufruit de tout');
    expect(text(within(use).getByRole('table'))).toContain('nue-propriété de tout');
    expect(text(within(use).getByRole('table'))).toContain('Exonération');
    expect(text(quarter)).toContain('Total des droits : 378,00 €');
    expect(screen.getByText(/^Assurances-vie : 40\s000,00\s€, hors succession/)).toBeInTheDocument();
    const notes = screen.getByRole('list', { name: 'À savoir' });
    expect(notes).toHaveTextContent('date du 30 décembre 2025');
    expect(notes).toHaveTextContent('Seuls les biens que vous voyez dans Nid sont comptés.');
    await user.click(screen.getByRole('button', { name: 'Voir les autres biens' }));
    expect(within(screen.getByRole('list', { name: 'Autres biens' })).getAllByRole('listitem').map(text)).toEqual(['Livret100 000,00 €', 'Compte-titresSans valeur']);
    await expectNoAxeViolations(container);
  });

  it.each([
    ['estate.contract_unsupported', /ne sait pas calculer avec ce contrat/],
    ['estate.no_heir', /un notaire doit chercher les héritiers/],
    ['estate.partner_birth_date_missing', /il manque la date de naissance/],
    ['estate.something_new', /Pas d’estimation avec ces réponses/],
  ])('says why there is no estimate (%s) and lets the owner correct it', async (reason, sentence) => {
    await open(none(reason));
    expect(await screen.findByText(sentence)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Modifier sa situation' })).toBeInTheDocument();
  });

  it('keeps the partner picked in the address, and erases a situation once confirmed', async () => {
    let erased: string | undefined;
    server.use(http.delete('*/api/v1/realestate/companies/:id/partners/:partner/family', ({ request }) => { erased = new URL(request.url).search; return new HttpResponse(null, { status: 204 }); }));
    const { user, router } = await open(PAUL);

    await user.click(await screen.findByRole('button', { name: 'Effacer sa situation' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(erased).toBe('?version=7'));

    await pick(user, 'Si cette personne décédait aujourd’hui', 'Bob');
    await waitFor(() => expect(router.state.location.search).toEqual({ tab: 'succession', partner: PART_BOB }));
  });
});
