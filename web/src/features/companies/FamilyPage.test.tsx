import { screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { FamilyBody, FamilyView } from '@/api/companies';
import { expectNoAxeViolations } from '@/test/axe';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ALICE, BOB, COMPANY, companyDetail, familyView, PART_BOB, PART_PAUL, PAULS_RELATIVES, PEOPLE } from './testData';

const next = (user: UserEvent) => user.click(screen.getByRole('button', { name: 'Continuer' }));
const group = (name: string) => within(screen.getByRole('group', { name }));
const answer = (user: UserEvent, question: string, text: string) => user.click(within(screen.getByRole('radiogroup', { name: question })).getByRole('radio', { name: text }));

async function who(user: UserEvent, legend: string, name: string) {
  await user.click(group(legend).getByRole('combobox', { name: 'Qui est-ce ?' }));
  await user.click(await screen.findByRole('option', { name }));
}

let sent: FamilyBody | undefined;
async function open(partner: string, view: Partial<FamilyView> = {}) {
  server.use(http.get('*/api/v1/realestate/companies/:id/partners/:partner/family', () => HttpResponse.json(familyView(view))));
  const app = await renderApp(`/companies/${COMPANY}/partners/${partner}/family`);
  await screen.findByRole('heading', { name: /^Situation familiale/ });
  return app;
}

describe('FamilyPage', () => {
  beforeAll(async () => { await import('./FamilyPage'); await import('@/components/form/ComboboxList'); }, 30_000);
  beforeEach(() => {
    sent = undefined;
    server.use(
      http.get('*/api/v1/core/persons', () => HttpResponse.json(PEOPLE)),
      http.get('*/api/v1/realestate/companies/:id', () => HttpResponse.json(companyDetail())),
      http.put('*/api/v1/realestate/companies/:id/partners/:partner/family', async ({ request }) => { sent = (await request.json()) as FamilyBody; return HttpResponse.json({ id: COMPANY }); }),
    );
  });

  it('asks an outside partner who would inherit, a gift and an amount, 0 included, then sends it all at once', async () => {
    const { user, container, router } = await open(PART_PAUL);

    expect(screen.getByText('Les personnes qui voient cette SCI voient aussi ces réponses.')).toBeInTheDocument();
    await next(user);
    expect(await screen.findByText('Ce champ est obligatoire.')).toBeInTheDocument();
    await answer(user, 'Situation de Paul', 'Ni mariage ni PACS');
    await next(user);

    // Without a child, parents and siblings are asked; with one, they are not.
    expect(await screen.findByRole('region', { name: 'Parents en vie' })).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Ajouter un enfant' }));
    expect(screen.queryByRole('region', { name: 'Parents en vie' })).not.toBeInTheDocument();
    expect(screen.queryByText('Enfant du couple ?')).not.toBeInTheDocument();
    await who(user, 'Enfant 1', 'Alice');
    await user.click(screen.getByRole('button', { name: 'Ajouter un enfant' }));
    await who(user, 'Enfant 2', 'Quelqu’un d’autre');
    await user.type(group('Enfant 2').getByLabelText('Nom'), 'Marc');
    await expectNoAxeViolations(container);
    await next(user);

    await user.click(await screen.findByRole('button', { name: 'Ajouter une donation' }));
    await pick(user, 'À qui', 'Marc');
    await user.type(group('Donation 1').getByLabelText('Date'), '15/01/2020');
    await user.type(group('Donation 1').getByLabelText('Montant'), '5000,50');
    await expectNoAxeViolations(container);
    await next(user);

    expect(screen.queryByRole('radiogroup', { name: 'Ses autres biens' })).not.toBeInTheDocument();
    await user.click(await screen.findByRole('button', { name: 'Enregistrer' }));
    expect(await screen.findByText('Un montant, 0 compris, avec deux décimales au plus.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Autres biens, en euros'), '0');
    await user.click(screen.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(router.state.location.pathname).toBe(`/companies/${COMPANY}`));
    expect(router.state.location.search).toEqual({ tab: 'succession', partner: PART_PAUL });
    expect(sent).toEqual({
      version: 7, union: 'none', regime: null, sharesOfCouple: false, partnerSharesOfCouple: false, giftBetweenSpouses: false, otherAssets: '0',
      relatives: [
        { link: 'child', personId: ALICE, ofCouple: false, gifts: [] },
        { link: 'child', name: 'Marc', ofCouple: false, gifts: [{ on: '2020-01-15', amount: '5000.50', exempt: false }] },
      ],
    });
  }, 30_000);

  it('asks a married partner whose the shares are, the spouse’s too only when the spouse is a partner', async () => {
    const { user } = await open(PART_BOB, { knownAssets: '100000.00' });

    await answer(user, 'Situation de Bob', 'PACS');
    expect(screen.queryByRole('radiogroup', { name: 'Contrat de mariage' })).not.toBeInTheDocument();
    await answer(user, 'Situation de Bob', 'Mariage');
    await answer(user, 'Contrat de mariage', 'Autre contrat');
    expect(screen.getByText(/il n’y aura pas d’estimation/)).toBeInTheDocument();
    await answer(user, 'Contrat de mariage', 'Sans contrat');
    await answer(user, 'À qui sont les parts de Bob ?', 'Au couple');
    await who(user, 'Mariage avec', 'Quelqu’un d’autre');
    expect(screen.queryByRole('radiogroup', { name: /l’autre membre du couple/ })).not.toBeInTheDocument();
    await who(user, 'Mariage avec', 'Alice');
    expect(group('Mariage avec').getByText('Laissez vide si elle est déjà dans Nid.')).toBeInTheDocument();
    await answer(user, 'À qui sont les parts de l’autre membre du couple ?', 'À cette personne seulement');
    await next(user);

    await user.click(await screen.findByRole('button', { name: 'Ajouter un enfant' }));
    await who(user, 'Enfant 1', 'Quelqu’un d’autre');
    await user.type(group('Enfant 1').getByLabelText('Nom'), 'Léa');
    await user.click(group('Enfant 1').getByRole('radio', { name: 'Oui' }));
    await next(user);

    // Who will read it comes before the will's own fields.
    const notice = await screen.findByText('Cette SCI est partagée : l’autre adulte du foyer verra aussi ce testament.');
    expect(notice.compareDocumentPosition(screen.getByRole('radiogroup', { name: 'Y a-t-il un testament ?' }))).toBe(Node.DOCUMENT_POSITION_FOLLOWING);
    await answer(user, 'Y a-t-il un testament ?', 'Oui');
    await pick(user, 'En faveur de', 'Quelqu’un d’autre');
    await who(user, 'Cette personne', 'Paul (associé de la SCI)');
    expect(screen.getByText('Nid ne sait pas calculer les droits d’un petit-enfant ou d’un grand-parent : ne les indiquez pas ici.')).toBeInTheDocument();
    await pick(user, 'Son lien avec Bob', 'frère ou sœur');
    await user.type(screen.getByLabelText('Part de la succession, en %'), '12,5');
    await next(user);

    // Nid's own amount, unless another is typed.
    expect((await screen.findByRole('radio', { name: /^Selon Nid : 100\s000,00\s€$/ }))).toBeChecked();
    await user.click(screen.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual({
      version: 7, union: 'married', regime: 'community', sharesOfCouple: true, partnerSharesOfCouple: false, giftBetweenSpouses: false, otherAssets: null,
      relatives: [
        { link: 'partner', personId: ALICE, ofCouple: false, gifts: [] },
        { link: 'child', name: 'Léa', ofCouple: true, gifts: [] },
        { link: 'sibling', partnerId: PART_PAUL, ofCouple: false, gifts: [], willPercent: '12.5' },
      ],
    }));
  }, 30_000);

  it('starts an edit from what is recorded and sends the same back', async () => {
    const { user } = await open(PART_PAUL, { set: true, union: 'pacs', otherAssets: '150000.00', relatives: [
      { link: 'partner', personId: BOB, partnerId: null, name: null, birthDate: null, ofCouple: false, gifts: [], willPercent: '10' }, ...PAULS_RELATIVES] });

    expect(screen.getByRole('radio', { name: 'PACS' })).toBeChecked();
    await next(user);
    expect(await screen.findByDisplayValue('Marc')).toBeInTheDocument();
    await next(user);
    expect(await screen.findByDisplayValue('15/01/2020')).toBeInTheDocument();
    await next(user);
    expect(await screen.findByLabelText('Autres biens, en euros')).toHaveValue('150000,00');
    await user.click(screen.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent?.relatives).toEqual([
      { link: 'partner', personId: BOB, ofCouple: false, gifts: [], willPercent: '10' },
      { link: 'child', personId: ALICE, ofCouple: false, gifts: [] },
      { link: 'child', name: 'Marc', ofCouple: false, gifts: [{ on: '2020-01-15', amount: '5000.00', exempt: false }] },
    ]));
    expect(sent?.otherAssets).toBe('150000.00');
  }, 30_000);

  it('reopens on what was just saved, with the version to correct it', async () => {
    let view = familyView({ set: true, otherAssets: '150000.00', relatives: PAULS_RELATIVES });
    const { user, router } = await open(PART_PAUL);
    server.use(
      http.get('*/api/v1/realestate/companies/:id/partners/:partner/family', () => HttpResponse.json(view)),
      http.get('*/api/v1/realestate/companies/:id/partners/:partner/succession', () => new HttpResponse(null, { status: 404 })),
      http.put('*/api/v1/realestate/companies/:id/partners/:partner/family', async ({ request }) => {
        sent = (await request.json()) as FamilyBody;
        view = { ...view, version: view.version + 1, otherAssets: '350000.00' };
        return HttpResponse.json({ id: COMPANY });
      }),
    );
    await answer(user, 'Situation de Paul', 'Ni mariage ni PACS');
    for (let step = 0; step < 3; step++) await next(user);
    await user.type(await screen.findByLabelText('Autres biens, en euros'), '350000');
    await user.click(screen.getByRole('button', { name: 'Enregistrer' }));
    await waitFor(() => expect(router.state.location.pathname).toBe(`/companies/${COMPANY}`));

    await router.navigate({ to: '/companies/$id/partners/$partnerId/family', params: { id: COMPANY, partnerId: PART_PAUL } });
    expect(await screen.findByRole('radio', { name: 'Ni mariage ni PACS' })).toBeChecked();
    for (let step = 0; step < 3; step++) await next(user);
    expect(await screen.findByLabelText('Autres biens, en euros')).toHaveValue('350000,00');
    await user.click(screen.getByRole('button', { name: 'Enregistrer' }));
    await waitFor(() => expect(sent?.version).toBe(8));
  }, 30_000);

  it('leaves blank the questions the recorded answers never asked', async () => {
    const { user } = await open(PART_PAUL, { set: true, union: 'pacs', otherAssets: '0.00', relatives: [
      { link: 'partner', personId: BOB, partnerId: null, name: null, birthDate: null, ofCouple: false, gifts: [], willPercent: null }, ...PAULS_RELATIVES] });
    await answer(user, 'Situation de Paul', 'Mariage');
    await answer(user, 'Contrat de mariage', 'Sans contrat');
    for (const question of ['À qui sont les parts de Paul ?', 'À qui sont les parts de l’autre membre du couple ?'])
      for (const radio of within(screen.getByRole('radiogroup', { name: question })).getAllByRole('radio')) expect(radio).not.toBeChecked();
    await answer(user, 'À qui sont les parts de Paul ?', 'Au couple');
    await answer(user, 'À qui sont les parts de l’autre membre du couple ?', 'Au couple');
    await next(user);
    await screen.findByDisplayValue('Marc');
    for (const name of ['Oui', 'Non']) expect(group('Enfant 1').getByRole('radio', { name })).not.toBeChecked();
  }, 30_000);

  it('refuses the same person twice, and a server refusal opens the step that holds the field', async () => {
    server.use(http.put('*/api/v1/realestate/companies/:id/partners/:partner/family', () => HttpResponse.json(
      { status: 422, code: 'realestate.invalid_family_field', errors: [{ pointer: '#/relatives/1/gifts/0/on', code: 'realestate.invalid_family_field', detail: 'No.' }] }, { status: 422 })));
    const { user } = await open(PART_PAUL, { set: true, otherAssets: '0.00', relatives: PAULS_RELATIVES });
    await next(user);
    await user.click(await screen.findByRole('button', { name: 'Ajouter un enfant' }));
    await who(user, 'Enfant 3', 'Alice');
    await next(user);
    expect(await group('Enfant 3').findByText('Cette personne est déjà citée.')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Retirer : Enfant 3' }));
    await next(user);
    await screen.findByDisplayValue('15/01/2020');
    await next(user);
    await user.click(await screen.findByRole('button', { name: 'Enregistrer' }));

    expect(await group('Donation 1').findByText('Cette valeur n’est pas acceptée.')).toBeInTheDocument();
  }, 30_000);

  it('tells a reader who may fill it in', async () => {
    await open(PART_PAUL, { canEdit: false });
    expect(await screen.findByText(/^Seules les personnes du foyer associées/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Continuer' })).not.toBeInTheDocument();
  });
});
