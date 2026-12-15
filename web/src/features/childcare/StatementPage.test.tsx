import { cleanup, screen, waitFor, within, fireEvent } from '@testing-library/react';
import { delay, http, HttpResponse } from 'msw';
import { beforeAll, describe, expect, it, vi } from 'vitest';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { expectTrailBack } from '@/test/trail';
import { server } from '@/test/server';
import type { Statement } from './api';
import { list } from '../documents/testData';
import { ARRANGEMENT_ID, detail, september, statement, statements } from './testData';

const url = `/childcare/${ARRANGEMENT_ID}/statements/2025-09`;
type Write = { method: string; path: string; body: unknown };

function serve(body: Statement, writes: Write[] = [], answer: () => Response = () => HttpResponse.json(body)) {
  const record = async ({ request }: { request: Request }) => {
    writes.push({ method: request.method, path: new URL(request.url).pathname, body: await request.json().catch(() => null) });
    return answer();
  };
  server.use(
    http.get('*/api/v1/childcare/:id/statements/:month', () => HttpResponse.json(body)),
    http.put('*/api/v1/childcare/:id/statements/:month', record),
    http.delete('*/api/v1/childcare/:id/statements/:month', record),
    http.post('*/api/v1/childcare/:id/statements/:month/validate', record),
    http.post('*/api/v1/childcare/:id/statements/:month/reopen', record),
  );
}

beforeAll(async () => { await import('./StatementPage'); }, 30_000);

describe('StatementPage', () => {

  it('loading and error states show no inline back link: the bar leads back to the arrangement, named once read', async () => {
    server.use(http.get('*/api/v1/childcare/:id/statements/:month', async () => { await delay('infinite'); return HttpResponse.json({}); }));
    await renderApp(url);
    expect(await screen.findByLabelText('Chargement du relevé')).toBeInTheDocument();
    await waitFor(() => expectTrailBack('Cette garde', `/childcare/${ARRANGEMENT_ID}`));
    expectTrailBack('Garde', '/childcare');
    cleanup();

    // Coming from the arrangement, its name is already in the cache: no request names it.
    server.use(
      http.get('*/api/v1/childcare/:id', () => HttpResponse.json(detail())),
      http.get('*/api/v1/childcare/:id/statements', () => HttpResponse.json(statements())),
      http.get('*/api/v1/documents', () => HttpResponse.json(list([]))),
      http.get('*/api/v1/childcare/:id/statements/:month', () => HttpResponse.json({ status: 404, code: null, detail: 'Not found' }, { status: 404 })),
    );
    const { router } = await renderApp(`/childcare/${ARRANGEMENT_ID}`);
    await screen.findByRole('heading', { level: 1, name: 'Garde de Léa' });
    await router.navigate({ to: '/childcare/$id/statements/$month', params: { id: ARRANGEMENT_ID, month: '2025-09' } });
    expect(await screen.findByRole('heading', { level: 1, name: 'Page introuvable' })).toBeInTheDocument();
    await waitFor(() => expectTrailBack('Garde de Léa', `/childcare/${ARRANGEMENT_ID}`));
    expectTrailBack('Garde', '/childcare');
  });
  it("the arrows by the title lead to the contract's neighbouring months, disabled at either end", async () => {
    serve(statement());
    server.use(http.get('*/api/v1/childcare/:id/statements', () => HttpResponse.json(statements())));
    await renderApp(url);
    const next = await screen.findByRole('link', { name: 'Mois suivant : octobre 2025' });
    expect(next).toHaveAttribute('href', `/childcare/${ARRANGEMENT_ID}/statements/2025-10`);
    expect(screen.getByRole('button', { name: 'Pas de mois précédent' })).toBeDisabled();
  });
  it("shows the server's declaration", async () => {
    serve(statement());
    await renderApp(url);
    const declaration = await screen.findByRole('region', { name: 'Déclaration Pajemploi' });
    // Nid's figure and the value used, the same while nothing is typed by hand.
    expect(within(declaration).getAllByText('626,37')).toHaveLength(2);
    expect(within(declaration).getAllByText('146')).toHaveLength(2);
    expect(within(declaration).queryByText('≠ Nid')).not.toBeInTheDocument();
    // Pajemploi asks these as Oui / Non; none this month, no paid leave outside June.
    expect(within(declaration).getByText('Congés payés versés ?').nextSibling).toHaveTextContent('Non');
    expect(within(declaration).getByText('Heures majorées effectuées ?').nextSibling).toHaveTextContent('Non');
    expect(screen.getByRole('region', { name: 'Chiffres du mois' })).toHaveTextContent('avant CMG');
    expect(screen.getByRole('region', { name: 'Chiffres du mois' })).toHaveTextContent('Salaire net626,37 €');
  });

  it('a month after a revaluation the terms miss warns and links to the contract', async () => {
    serve(statement({ belowMinimums: [{ code: 'childcare.below_minimum_net_rate', since: '2026-06-01', minimum: '3.28', value: '3.10' }] }));
    await renderApp(url);
    const warning = await screen.findByRole('status', { name: 'Le contrat est sous un minimum légal' });
    expect(warning).toHaveTextContent('Le salaire horaire net (3,10 €) est sous le minimum conventionnel de 3,28 € net par heure, à compter du 1 juin 2026.');
    expect(within(warning).getByRole('link', { name: 'Ouvrir le contrat pour le réviser' })).toHaveAttribute('href', `/childcare/${ARRANGEMENT_ID}`);
  });

  it('names the week type next to the date', async () => {
    const days = september();
    days[0] = { ...days[0]!, weekType: 'Semaine courte' };
    serve(statement({ days }));
    await renderApp(url);
    expect(await screen.findByText('Semaine courte')).toBeInTheDocument();
  });

  it('a day cut short can carry a reason', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Modifier le lundi 8 septembre' }));
    const dialog = await screen.findByRole('dialog');
    fireEvent.change(within(dialog).getByLabelText('Départ'), { target: { value: '12:00' } });
    await pick(user, 'Motif de la journée écourtée', 'Enfant malade');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer le jour' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect((writes[0]!.body as { days: unknown[] }).days[7]).toMatchObject({ present: true, departure: '12:00', absence: 'child_sick' });
  });

  it('marking a day absent sends the month with the reason', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Modifier le lundi 8 septembre' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('radio', { name: 'Absent' }));
    await pick(user, "Motif de l’absence", 'Enfant malade');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer le jour' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    const body = writes[0]!.body as { days: { date: string }[]; version: number; cmg: string | null };
    expect(body.version).toBe(3);
    expect(body.days).toHaveLength(30);
    expect(body.days[7]).toEqual({ date: '2025-09-08', present: false, arrival: null, departure: null, lunch: false, snack: false, absence: 'child_sick', confirmed: true });
  });

  it('a past day is confirmed in one click', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Confirmer le mardi 2 septembre' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    const days = (writes[0]!.body as { days: { confirmed: boolean }[] }).days;
    expect(days[1]!.confirmed).toBe(true);
    expect(days.filter((d) => d.confirmed)).toHaveLength(1);
  });

  it('a day still to come offers no confirm button, a confirmed one says so', async () => {
    const days = september();
    days[0] = { ...days[0]!, confirmed: true };
    serve(statement({ days, confirmedDays: 1 }));
    await renderApp(url);
    expect(await screen.findByRole('button', { name: 'Confirmer le lundi 15 septembre' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Confirmer le mardi 16 septembre' })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Confirmer le lundi 1 septembre' })).toBeNull();
    expect(screen.getByText('Confirmé')).toBeInTheDocument();
    expect(screen.getByText('1 sur 18')).toBeInTheDocument();
  });

  it('confirm up to today confirms every past day planned or worked', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Tout confirmer jusqu’à aujourd’hui' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    const days = (writes[0]!.body as { days: { date: string; confirmed: boolean }[] }).days;
    expect(days.filter((d) => d.confirmed).map((d) => d.date.slice(8))).toEqual(['01', '02', '04', '05', '08', '09', '11', '12', '15']);
  });

  it('the days are split by week', async () => {
    serve(statement());
    await renderApp(url);
    const headings = (await screen.findAllByText(/^Semaine du /)).map((h) => h.textContent);
    expect(headings).toEqual(['Semaine du 1 septembre', 'Semaine du 8 septembre', 'Semaine du 15 septembre', 'Semaine du 22 septembre', 'Semaine du 29 septembre']);
  });

  it('hiding the weekend keeps a worked Saturday, and the choice stays', async () => {
    localStorage.removeItem('nid.childcare.weekend');
    const days = september();
    days[5] = { ...days[5]!, present: true, arrival: '09:00', departure: '12:00' };
    serve(statement({ days }));
    const { user } = await renderApp(url);
    expect(await screen.findByRole('button', { name: 'Modifier le dimanche 7 septembre' })).toBeInTheDocument();
    await user.click(screen.getByRole('switch', { name: 'Samedi et dimanche' }));
    expect(screen.getByRole('button', { name: 'Modifier le samedi 6 septembre' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Modifier le dimanche 7 septembre' })).toBeNull();
    expect(localStorage.getItem('nid.childcare.weekend')).toBe('hidden');
    cleanup();
    await renderApp(url);
    expect(await screen.findByRole('button', { name: 'Modifier le samedi 6 septembre' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Modifier le dimanche 7 septembre' })).toBeNull();
    localStorage.removeItem('nid.childcare.weekend');
  });

  it('hiding the weekend keeps a weekend day with a problem', async () => {
    localStorage.setItem('nid.childcare.weekend', 'hidden');
    const days = september();
    days[6] = { ...days[6]!, absence: 'family' };
    serve(statement({ days, problems: [{ field: 'days[6].absence', code: 'childcare.absence_not_allowed' }] }));
    await renderApp(url);
    expect(await screen.findByRole('button', { name: 'Modifier le dimanche 7 septembre' })).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Modifier le samedi 13 septembre' })).toBeNull();
    localStorage.removeItem('nid.childcare.weekend');
  });

  it('each week heading is a header of its rows', async () => {
    serve(statement());
    await renderApp(url);
    expect(await screen.findByRole('columnheader', { name: 'Semaine du 8 septembre' })).toBeInTheDocument();
  });

  it('the confirmed count stays while the figures are withheld', async () => {
    serve(statement({ figures: null, confirmedDays: 2 }));
    await renderApp(url);
    expect(await screen.findByText('2 sur 18')).toBeInTheDocument();
  });

  it('confirming a day does not fail on a cost field being typed', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.type(await screen.findByLabelText('Indemnités kilométriques (€)'), 'abc');
    await user.click(screen.getByRole('button', { name: 'Confirmer le mardi 2 septembre' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    const body = writes[0]!.body as { mileage: string; days: { confirmed: boolean }[] };
    expect(body.mileage).toBe('0.00');
    expect(body.days[1]!.confirmed).toBe(true);
  });

  it('a month starting mid-week titles its first week from its first day', async () => {
    const days = Array.from({ length: 31 }, (_, i) => ({ ...september()[6]!, date: `2025-10-${String(i + 1).padStart(2, '0')}` }));
    serve(statement({ month: '2025-10', days }));
    await renderApp(`/childcare/${ARRANGEMENT_ID}/statements/2025-10`);
    const headings = (await screen.findAllByText(/^Semaine du /)).map((h) => h.textContent);
    expect(headings.slice(0, 2)).toEqual(['Semaine du 1 octobre', 'Semaine du 6 octobre']);
  });

  it('validating says how many days are not confirmed', async () => {
    serve(statement({ cmg: '0.00', confirmedDays: 2 }));
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Valider le relevé' }));
    expect(await screen.findByText(/16 jours ne sont pas confirmés/)).toBeInTheDocument();
  });

  it('the total of the month goes to the server with the days as they are', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Saisir le total du mois' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('Jours de garde'), '15');
    await user.type(within(dialog).getByLabelText('Heures du mois'), '120,5');
    await user.click(within(dialog).getByRole('button', { name: 'Répartir sur le mois' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect((writes[0]!.body as { summary: unknown }).summary).toEqual({ careDays: 15, hours: '120.5', absence: 'family' });
  });

  it('every field of the declaration can be typed in the second column, an empty one left to the server', async () => {
    const writes: Write[] = [];
    serve(statement(), writes);
    const { user } = await renderApp(url);
    const declaration = await screen.findByRole('region', { name: 'Déclaration Pajemploi' });
    expect(within(declaration).getAllByRole('textbox')).toHaveLength(9);
    await user.type(within(declaration).getByLabelText('Saisie : Salaire net'), '612,40');
    const [normalHours] = within(declaration).getAllByRole('textbox');
    await user.type(normalHours!, '120');
    await user.click(within(declaration).getByRole('button', { name: 'Enregistrer la saisie' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]!.body).toMatchObject({ declared: { netPay: '612.40', normalHours: 120, upkeep: null } });
  });

  it("keeps Nid's figure beside the one typed by hand and marks the difference", async () => {
    const base = statement();
    serve(statement({
      figures: { ...base.figures!, declaration: { ...base.figures!.declaration, normalHours: 120 } },
      computed: base.figures!.declaration,
      declared: { normalHours: 120, activityDays: null, paidLeaveDays: null, complementaryHours: null, overtimeHours: null, netPay: null, upkeep: null, meals: null },
    }));
    await renderApp(url);
    const declaration = await screen.findByRole('region', { name: 'Déclaration Pajemploi' });
    const row = within(declaration).getByText('Heures normales').parentElement!;
    expect(row).toHaveTextContent('Calculé par Nid146');
    expect(row).toHaveTextContent('Valeur retenue120≠ Nid');
    expect(within(declaration).getAllByText('≠ Nid')).toHaveLength(1);
  });

  it('copy puts the French value on the clipboard', async () => {
    serve(statement());
    const { user } = await renderApp(url);
    const writeText = vi.fn(() => Promise.resolve());
    Object.defineProperty(navigator, 'clipboard', { value: { writeText }, configurable: true });
    await user.click(await screen.findByRole('button', { name: 'Copier : Salaire net' }));
    expect(writeText).toHaveBeenCalledWith('626,37');
  });

  it('an empty CMG shows the estimate', async () => {
    serve(statement({ cmg: null, cmgEstimate: '120.33' }));
    await renderApp(url);
    expect(await screen.findByText('Estimé d’après les derniers mois : 120,33')).toBeInTheDocument();
  });

  it('the contributions left to the household go with the CMG and show beside it', async () => {
    const writes: Write[] = [];
    serve(statement({ cmg: '100.00', contributions: '25.50' }), writes);
    const { user } = await renderApp(url);
    expect(await screen.findByRole('region', { name: 'Chiffres du mois' })).toHaveTextContent('Cotisations à charge25,50 €');
    const field = screen.getByLabelText('Cotisations à votre charge (€)');
    await user.clear(field);
    await user.type(field, '30,10');
    await user.click(screen.getByRole('button', { name: 'Enregistrer les frais' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]!.body).toMatchObject({ cmg: '100.00', contributions: '30.10' });
  });

  it('the exemption on extra hours shows estimated, then goes with the costs once entered', async () => {
    const writes: Write[] = [];
    const base = statement({ cmg: '100.00' });
    serve({ ...base, figures: { ...base.figures!, exemption: { amount: '6.14', currency: 'EUR' } } }, writes);
    const { user } = await renderApp(url);
    expect(await screen.findByRole('region', { name: 'Chiffres du mois' })).toHaveTextContent('Exonération heures en plus6,14 €estimation');
    expect(screen.getByText('Vide : Nid l’estime à 6,14 €. Comptée dans le coût.')).toBeInTheDocument();
    await user.type(screen.getByLabelText('Exonération des heures en plus (€)'), '6,13');
    await user.click(screen.getByRole('button', { name: 'Enregistrer les frais' }));
    await waitFor(() => expect(writes).toHaveLength(1));
    expect(writes[0]!.body).toMatchObject({ cmg: '100.00', exemption: '6.13' });
  });

  it('a problem hides the declaration and blocks validation', async () => {
    serve(statement({ figures: null, cmg: '0.00', problems: [{ field: 'days[7].planned', code: 'childcare.day_replanned' }] }));
    await renderApp(url);
    const declaration = await screen.findByRole('region', { name: 'Déclaration Pajemploi' });
    expect(declaration).toHaveTextContent('La déclaration apparaît quand chaque jour est cohérent');
    expect(screen.getByText(/ont changé ce jour depuis l’enregistrement/)).toBeInTheDocument();
    expect(screen.getByRole('button', { name: 'Valider le relevé' })).toBeDisabled();
  });

  it('validate asks for confirmation then posts', async () => {
    const writes: Write[] = [];
    serve(statement({ cmg: '100.00' }), writes);
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Valider le relevé' }));
    const dialog = await screen.findByRole('alertdialog');
    await user.click(within(dialog).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(writes).toEqual([{ method: 'POST', path: `/api/v1/childcare/${ARRANGEMENT_ID}/statements/2025-09/validate`, body: { version: 3 } }]));
  });

  it('a validated month shows no editing', async () => {
    serve(statement({ state: 'validated', cmg: '100.00', canReopen: true }));
    await renderApp(url);
    expect(await screen.findByText('Ce relevé est validé : il se lit seulement.')).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Modifier le/ })).toBeNull();
    expect(screen.queryByRole('button', { name: 'Valider le relevé' })).toBeNull();
    expect(screen.getByRole('button', { name: 'Rouvrir' })).toBeInTheDocument();
  });

  it('reopen refused shows the server message', async () => {
    serve(statement({ state: 'validated', cmg: '100.00', canReopen: true }), [],
      () => HttpResponse.json({ type: 'about:blank', title: 'Conflict', status: 409, code: 'childcare.next_validated', detail: 'The next month is validated: reopen it first.' }, { status: 409 }));
    const { user } = await renderApp(url);
    await user.click(await screen.findByRole('button', { name: 'Rouvrir' }));
    expect(await screen.findByRole('alert')).toHaveTextContent('Le mois suivant est validé');
  });
});
