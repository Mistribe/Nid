import { screen, waitFor, within } from '@testing-library/react';
import type { UserEvent } from '@testing-library/user-event';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { components } from '@/api/schema';
import { expectNoAxeViolations } from '@/test/axe';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ALICE, BOB, COMPANY, companyDetail, PEOPLE } from './testData';

type Body = components['schemas']['CreateCompanyBody'];

const next = (user: UserEvent) => user.click(screen.getByRole('button', { name: 'Continuer' }));
const partner = (n: number) => within(screen.getByRole('group', { name: `Associé ${n}` }));

async function person(user: UserEvent, n: number, name: string) {
  await user.click(partner(n).getByRole('combobox', { name: 'Personne' }));
  await user.click(await screen.findByRole('option', { name }));
}

async function toPartners() {
  const app = await renderApp('/companies/new');
  await app.user.type(await screen.findByLabelText('Nom de la SCI'), 'SCI Les Tilleuls');
  await app.user.type(screen.getByLabelText('Nom de la maison'), 'Maison de famille');
  await app.user.click(screen.getByRole('radio', { name: 'Partagé' }));
  await next(app.user);
  await screen.findByRole('group', { name: 'Associé 1' });
  return app;
}

describe('NewCompany', () => {
  beforeAll(async () => { await import('./NewCompany'); }, 30_000);
  beforeEach(() => server.use(
    http.get('*/api/v1/core/persons', () => HttpResponse.json(PEOPLE)),
    http.get('*/api/v1/realestate/companies/:id', () => HttpResponse.json(companyDetail())),
  ));

  it('says not to record the house twice, then sends the SCI, its partners and the first statement in one request', async () => {
    let body: Body | undefined;
    server.use(http.post('*/api/v1/realestate/companies', async ({ request }) => { body = (await request.json()) as Body; return HttpResponse.json({ id: COMPANY }, { status: 201 }); }));
    const { user, container, router } = await renderApp('/companies/new');

    expect(await screen.findByText(/N’enregistrez pas cette maison ni son crédit dans Biens ou Crédits/)).toHaveTextContent(/archivez-les à la date de la première situation.*leur historique est gardé/);
    await user.type(screen.getByLabelText('Nom de la SCI'), 'SCI Les Tilleuls');
    await user.type(screen.getByLabelText('Nom de la maison'), 'Maison de famille');
    await user.click(screen.getByRole('radio', { name: 'Partagé' }));
    await next(user);

    // The person who fills the form is the first partner.
    await user.type((await screen.findByRole('group', { name: 'Associé 1' })).querySelector<HTMLElement>('input[inputmode=numeric]')!, '400');
    await user.click(screen.getByRole('button', { name: 'Ajouter un associé' }));
    await person(user, 2, 'Bob');
    await user.type(partner(2).getByLabelText('Nombre de parts'), '400');
    await user.click(screen.getByRole('button', { name: 'Ajouter un associé' }));
    await user.click(partner(3).getByRole('radio', { name: 'Un proche hors du foyer' }));
    await user.type(partner(3).getByLabelText('Nom'), 'Paul');
    await user.type(partner(3).getByLabelText('Nombre de parts'), '200');
    expect(screen.getByText('1 000 parts en tout')).toBeInTheDocument();
    await expectNoAxeViolations(container);
    await next(user);

    await user.type(await screen.findByLabelText('Valeur de la maison'), '300000');
    await user.type(screen.getByLabelText('Crédit restant'), '100000');
    await user.type(screen.getByLabelText('Prêté par Alice'), '10000');
    expect(screen.getByLabelText('Prêté par Paul')).toHaveValue('');
    await user.click(screen.getByRole('button', { name: 'Créer la SCI' }));

    await waitFor(() => expect(router.state.location.pathname).toBe(`/companies/${COMPANY}`));
    expect(body).toMatchObject({
      name: 'SCI Les Tilleuls', houseLabel: 'Maison de famille', visibility: 'shared',
      partners: [{ personId: ALICE, shares: 400 }, { personId: BOB, shares: 400 }, { name: 'Paul', shares: 200 }],
      statement: { houseValue: '300000', loanBalance: '100000', owed: [{ partnerId: body!.partners![0]!.id, amount: '10000' }] },
    });
    expect(new Set(body!.partners!.map((p) => p.id)).size).toBe(3);
  }, 30_000);

  it('does not go on without a person of the household among the partners', async () => {
    const { user } = await toPartners();

    await user.click(partner(1).getByRole('radio', { name: 'Un proche hors du foyer' }));
    await user.type(partner(1).getByLabelText('Nom'), 'Paul');
    await user.type(partner(1).getByLabelText('Nombre de parts'), '200');
    await next(user);

    expect(await screen.findByText('Au moins un associé est une personne du foyer.')).toBeInTheDocument();
    expect(screen.queryByLabelText('Valeur de la maison')).not.toBeInTheDocument();
  });

  it('refuses the same person twice and a part of a share', async () => {
    const { user } = await toPartners();

    await user.type(partner(1).getByLabelText('Nombre de parts'), '1,5');
    await user.click(screen.getByRole('button', { name: 'Ajouter un associé' }));
    await person(user, 2, 'Alice');
    await user.type(partner(2).getByLabelText('Nombre de parts'), '10');
    await next(user);

    expect(await partner(1).findByText('Un nombre entier, à partir de 1.')).toBeInTheDocument();
    expect(partner(2).getByText('Cette personne est déjà associée.')).toBeInTheDocument();
  });

  it('goes back to the step that holds a field the server refused', async () => {
    server.use(http.post('*/api/v1/realestate/companies', () => HttpResponse.json(
      { status: 422, code: 'realestate.invalid_company_field', errors: [{ pointer: '#/partners/0/shares', code: 'realestate.invalid_company_field', detail: 'No.' }] }, { status: 422 })));
    const { user } = await toPartners();
    await user.type(partner(1).getByLabelText('Nombre de parts'), '400');
    await next(user);
    await user.type(await screen.findByLabelText('Valeur de la maison'), '300000');
    await user.type(screen.getByLabelText('Crédit restant'), '0');
    await user.click(screen.getByRole('button', { name: 'Créer la SCI' }));

    expect(await partner(1).findByText('Cette valeur n’est pas acceptée.')).toBeInTheDocument();
  });
});
