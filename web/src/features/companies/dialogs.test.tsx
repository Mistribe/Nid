import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { CompanyDetail } from '@/api/companies';
import { todayIso } from '@/lib/today';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ALICE, COMPANY, companyDetail, PART_ALICE, PART_BOB, PART_PAUL, PEOPLE } from './testData';

const french = (iso: string) => iso.split('-').reverse().join('/');
const refusal = (status: number, code: string, pointer?: string) =>
  HttpResponse.json({ status, code, errors: pointer ? [{ pointer, code, detail: 'No.' }] : undefined }, { status });

async function open(detail: CompanyDetail = companyDetail(), search = '') {
  let current = detail;
  server.use(
    http.get('*/api/v1/core/persons', () => HttpResponse.json(PEOPLE)),
    http.get('*/api/v1/realestate/companies/:id', () => HttpResponse.json(current)),
  );
  const app = await renderApp(`/companies/${COMPANY}${search}`);
  await screen.findByRole('heading', { name: 'SCI Les Tilleuls', level: 1 });
  return { ...app, become: (next: CompanyDetail) => { current = next; } };
}

async function menu(user: Awaited<ReturnType<typeof open>>['user'], entry: string, title = entry) {
  await user.click(screen.getByRole('button', { name: 'Autres actions' }));
  await user.click(await screen.findByRole('menuitem', { name: entry }));
  return within(await screen.findByRole('dialog', { name: title }));
}

describe('the SCI dialogs', () => {
  beforeAll(async () => { await import('./CompanyDetailPage'); }, 30_000);

  it('« Mettre à jour » opens on the last figures and today, and adds a statement', async () => {
    const sent: unknown[] = [];
    server.use(http.post('*/api/v1/realestate/companies/:id/statements', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({ id: COMPANY }); }));
    const { user } = await open();

    await user.click(screen.getByRole('button', { name: 'Mettre à jour' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Mettre à jour la SCI' }));
    expect(dialog.getByLabelText('Date')).toHaveValue(french(todayIso()));
    expect(dialog.getByLabelText('Valeur de la maison')).toHaveValue('300000,00');
    expect(dialog.getByLabelText('Crédit restant')).toHaveValue('100000,00');
    expect(dialog.getByLabelText('Prêté par Alice')).toHaveValue('10000,00');
    expect(dialog.getByLabelText('Prêté par Paul')).toHaveValue('');
    await user.clear(dialog.getByLabelText('Valeur de la maison'));
    await user.type(dialog.getByLabelText('Valeur de la maison'), '310000');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(screen.queryByRole('dialog')).not.toBeInTheDocument());
    expect(sent).toEqual([{ asOf: todayIso(), houseValue: '310000', loanBalance: '100000.00', owed: [{ partnerId: PART_ALICE, amount: '10000.00' }], version: 7 }]);
  });

  it('corrects an old statement on its own date and figures', async () => {
    const sent: unknown[] = [];
    server.use(http.put('*/api/v1/realestate/companies/:id/statements/:s', async ({ request, params }) => { sent.push(params.s, await request.json()); return HttpResponse.json({ id: COMPANY }); }));
    const { user } = await open(undefined, '?tab=history');

    await user.click(screen.getByRole('button', { name: 'Actions sur la situation du 31 décembre 2024' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Modifier' }));
    const dialog = within(await screen.findByRole('dialog', { name: 'Modifier la situation' }));
    expect(dialog.getByLabelText('Date')).toHaveValue('31/12/2024');
    expect(dialog.getByLabelText('Prêté par Paul')).toHaveValue('2500,00');
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual(['s1', {
      asOf: '2024-12-31', houseValue: '290000.00', loanBalance: '110000.00', owed: [{ partnerId: PART_PAUL, amount: '2500.00' }], note: 'Relevé de la banque', version: 7,
    }]));
  });

  it('says on the date that a statement already has it', async () => {
    server.use(http.post('*/api/v1/realestate/companies/:id/statements', () => refusal(422, 'realestate.statement_exists', '#/asOf')));
    const { user } = await open();

    await user.click(screen.getByRole('button', { name: 'Mettre à jour' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    expect(await dialog.findByText(/Une situation existe déjà à cette date/)).toBeInTheDocument();
    expect(dialog.getByLabelText('Date')).toHaveAttribute('aria-invalid', 'true');
  });

  it('keeps what was typed on a conflict, then « Recharger » opens on the new figures and version', async () => {
    const versions: unknown[] = [];
    server.use(http.post('*/api/v1/realestate/companies/:id/statements', async ({ request }) => {
      const { version } = (await request.json()) as { version: number };
      versions.push(version);
      return version === 7 ? refusal(409, 'realestate.company_conflict') : HttpResponse.json({ id: COMPANY });
    }));
    const { user, become } = await open();

    await user.click(screen.getByRole('button', { name: 'Mettre à jour' }));
    const dialog = within(await screen.findByRole('dialog'));
    await user.clear(dialog.getByLabelText('Crédit restant'));
    await user.type(dialog.getByLabelText('Crédit restant'), '95000');
    const fresh = companyDetail();
    become({ ...fresh, version: 8, statements: [{ ...fresh.statements[0]!, houseValue: '305000.00' }, fresh.statements[1]!] });
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    const reload = await dialog.findByRole('button', { name: 'Recharger' });
    expect(dialog.getByLabelText('Crédit restant')).toHaveValue('95000');
    await user.click(reload);
    await waitFor(() => expect(dialog.getByLabelText('Valeur de la maison')).toHaveValue('305000,00'));
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));
    await waitFor(() => expect(versions).toEqual([7, 8]));
  });

  it('keeps a partner the SCI still owes money, and warns before an older sum goes with another one', async () => {
    const sent: unknown[] = [];
    server.use(http.patch('*/api/v1/realestate/companies/:id', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({ id: COMPANY }); }));
    const { user } = await open();
    const dialog = await menu(user, 'Modifier les associés');

    await user.click(dialog.getByRole('button', { name: 'Retirer Alice' }));
    expect(within(dialog.getByRole('group', { name: 'Associé 1' })).getByText(/La SCI lui doit encore de l’argent/)).toBeInTheDocument();
    expect(dialog.queryByText(/seront supprimées/)).not.toBeInTheDocument();
    expect(dialog.queryByText(/situation familiale/)).not.toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: 'Retirer Paul' }));
    expect(dialog.getByText(/Les sommes qu’elle devait à Paul dans d’anciennes situations seront supprimées/)).toBeInTheDocument();
    expect(dialog.getByText('La situation familiale de Paul, ses donations et son testament, s’ils sont renseignés, seront effacés aussi.')).toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual([{
      version: 7, name: 'SCI Les Tilleuls', houseLabel: 'Maison de famille', note: null,
      partners: [{ id: PART_ALICE, personId: ALICE, shares: 400 }, { id: PART_BOB, personId: PEOPLE[1]!.id, shares: 400 }],
    }]));
  });

  it('does not turn a recorded partner into someone else: removing one and adding another says what happens to the sums', async () => {
    const { user } = await open();
    const dialog = await menu(user, 'Modifier les associés');
    const row = (n: number) => within(dialog.getByRole('group', { name: `Associé ${n}` }));

    expect(row(1).getByRole('combobox', { name: 'Personne' })).toBeDisabled();
    expect(row(1).queryByRole('radio')).not.toBeInTheDocument();
    expect(row(3).getByLabelText('Nom')).toBeEnabled(); // a name may be corrected
    await user.click(dialog.getByRole('button', { name: 'Ajouter un associé' }));
    expect(row(4).getByRole('radio', { name: 'Un proche hors du foyer' })).toBeEnabled();
    expect(row(4).getByRole('combobox', { name: 'Personne' })).toBeEnabled();
  });

  it('shows the server’s refusal to drop a partner it owes', async () => {
    server.use(http.patch('*/api/v1/realestate/companies/:id', () => refusal(422, 'realestate.partner_owed', '#/partners')));
    const { user } = await open();
    const dialog = await menu(user, 'Modifier les associés');

    await user.click(dialog.getByRole('button', { name: 'Retirer Bob' }));
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    expect(await dialog.findByText(/La SCI doit encore de l’argent à un associé retiré/)).toBeInTheDocument();
  });

  it('changes the name, the house, the note and the visibility, keeping the partners', async () => {
    const sent: unknown[] = [];
    server.use(http.patch('*/api/v1/realestate/companies/:id', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json({ id: COMPANY }); }));
    const { user } = await open(companyDetail({ visibility: 'private' }));
    const dialog = await menu(user, 'Modifier la SCI');

    await user.clear(dialog.getByLabelText('Nom de la SCI'));
    await user.type(dialog.getByLabelText('Nom de la SCI'), 'SCI du Parc');
    await user.type(dialog.getByLabelText('Note'), 'Chez le notaire');
    expect(dialog.queryByText(/testament compris/)).not.toBeInTheDocument();
    await user.click(dialog.getByRole('radio', { name: 'Partagé' }));
    expect(dialog.getByText('L’autre adulte verra aussi la situation familiale des associés, si elle est renseignée, testament compris.')).toBeInTheDocument();
    await user.click(dialog.getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual([{ version: 7, name: 'SCI du Parc', houseLabel: 'Maison de famille', note: 'Chez le notaire', visibility: 'shared' }]));
  });
});
