import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { LoanDetail } from '@/api/loans';
import type { PropertyDetail } from '@/api/properties';
import { expectNoAxeViolations } from '@/test/axe';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { toasts } from '@/test/toasts';
import { todayIso } from '@/lib/today';
import { list, LOAN, loanDetail, schedule, summary } from '@/features/loans/testData';
import { PROPERTY, propertyDetail, propertyList, propertySummary } from '@/features/properties/testData';

const OTHER = '0192f0aa-0000-7000-8000-00000000d009';
const GARAGE = '0192f0bb-0000-7000-8000-00000000e009';
type Body = { on: string; loans?: string[] };

function serveProperty(initial: PropertyDetail, sent: Body[] = [], refuse?: () => Response | undefined) {
  let current = initial;
  server.use(
    http.get('*/api/v1/realestate/properties/:id', () => HttpResponse.json(current)),
    http.post('*/api/v1/realestate/properties/:id/archive', async ({ request }) => {
      const body = (await request.json()) as Body;
      sent.push(body);
      const refused = refuse?.();
      if (refused) return refused;
      current = { ...current, archivedOn: body.on, canWrite: false };
      return HttpResponse.json({ id: PROPERTY });
    }),
    http.post('*/api/v1/realestate/properties/:id/unarchive', () => { current = { ...current, archivedOn: null, canWrite: true }; return HttpResponse.json({ id: PROPERTY }); }),
  );
}

const twoLoans = () => propertyDetail({ loans: [...propertyDetail().loans, { id: OTHER, name: 'Prêt travaux', currency: 'EUR', balance: '1000.00', balanceConverted: '1000.00' }] });

type User = Awaited<ReturnType<typeof renderApp>>['user'];
async function menu(user: User, entry: string) {
  await user.click(await screen.findByRole('button', { name: 'Autres actions' }));
  await user.click(await screen.findByRole('menuitem', { name: entry }));
}

describe('archiving a property or a loan', () => {
  beforeAll(async () => { await Promise.all([import('@/features/properties/PropertyDetailPage'), import('@/features/loans/LoanDetailPage'), import('@/features/properties/PropertiesPage'), import('./ArchiveDialog')]); }, 30_000);

  it('archives a property on a chosen day with the loans left ticked, then brings it back', async () => {
    const sent: Body[] = [];
    serveProperty(twoLoans(), sent);
    const { user } = await renderApp(`/properties/${PROPERTY}`);

    await menu(user, 'Archiver…');
    const dialog = await screen.findByRole('dialog', { name: 'Archiver Maison de Nantes' });
    expect(within(dialog).getByRole('checkbox', { name: 'Prêt maison' })).toBeChecked();
    await user.click(within(dialog).getByRole('checkbox', { name: 'Prêt travaux' }));
    const day = within(dialog).getByLabelText('Ne compte plus à partir du');
    await user.clear(day);
    await user.type(day, '01/09/2025');
    await expectNoAxeViolations(dialog);
    await user.click(within(dialog).getByRole('button', { name: 'Archiver' }));

    expect(await screen.findByText(/^Archivé le 1 septembre 2025 .*Désarchivez-le pour le modifier\.$/)).toBeInTheDocument();
    expect(sent).toEqual([{ on: '2025-09-01', loans: [LOAN] }]);
    expect(toasts()).toHaveTextContent('Bien archivé.');
    expect(screen.queryByRole('button', { name: 'Ajouter une estimation' })).not.toBeInTheDocument();
    expect(screen.queryByRole('tab', { name: 'Réglages' })).not.toBeInTheDocument();

    await menu(user, 'Désarchiver');
    await waitFor(() => expect(screen.queryByText(/^Archivé le/)).not.toBeInTheDocument());
    expect(screen.getByRole('tab', { name: 'Réglages' })).toBeInTheDocument();
  });

  it('names the loan the server refuses, and refuses a future day before sending', async () => {
    const sent: Body[] = [];
    serveProperty(twoLoans(), sent, () => HttpResponse.json(
      { status: 422, code: 'request.invalid', errors: [{ path: 'loans[1]', code: 'realestate.archive_too_early', message: 'x' }] }, { status: 422 }));
    const { user } = await renderApp(`/properties/${PROPERTY}`);
    await menu(user, 'Archiver…');
    const dialog = await screen.findByRole('dialog', { name: 'Archiver Maison de Nantes' });
    const day = within(dialog).getByLabelText('Ne compte plus à partir du');

    await user.clear(day);
    await user.type(day, '01/01/2090');
    await user.click(within(dialog).getByRole('button', { name: 'Archiver' }));
    expect(await within(dialog).findByText('Cette date est dans le futur.')).toBeInTheDocument();
    expect(sent).toEqual([]);

    await user.clear(day);
    await user.type(day, '01/09/2025');
    await user.click(within(dialog).getByRole('button', { name: 'Archiver' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent('Prêt travaux : la date doit venir après son déblocage');
  });

  it('a reader sees since when, without the way back', async () => {
    serveProperty(propertyDetail({ archivedOn: '2025-09-01', canWrite: false, canArchive: false }));
    await renderApp(`/properties/${PROPERTY}`);

    expect(await screen.findByText(/^Archivé le 1 septembre 2025 .*ceux de la veille\.$/)).toBeInTheDocument();
    expect(screen.queryByRole('button', { name: 'Autres actions' })).not.toBeInTheDocument();
  });

  it('archives a loan alone; an archived one has nothing to simulate', async () => {
    const sent: Body[] = [];
    let current: LoanDetail = loanDetail();
    server.use(
      http.get('*/api/v1/realestate/loans/:id', () => HttpResponse.json(current)),
      http.get('*/api/v1/realestate/loans/:id/schedule', () => HttpResponse.json(schedule())),
      http.post('*/api/v1/realestate/loans/:id/archive', async ({ request }) => {
        const body = (await request.json()) as Body;
        sent.push(body);
        current = { ...current, archivedOn: body.on, canWrite: false };
        return HttpResponse.json({ id: LOAN });
      }),
    );
    const { user } = await renderApp(`/loans/${LOAN}`);

    await menu(user, 'Archiver…');
    const dialog = await screen.findByRole('dialog', { name: 'Archiver Prêt maison' });
    expect(within(dialog).queryByRole('checkbox')).not.toBeInTheDocument();
    await user.click(within(dialog).getByRole('button', { name: 'Archiver' })); // today by default

    expect(await screen.findByText(/^Archivé le /)).toBeInTheDocument();
    expect(sent).toEqual([{ on: todayIso() }]);
    expect(screen.queryByRole('button', { name: 'Simuler un remboursement' })).not.toBeInTheDocument();
  });

  it('the lists show the archived ones on request, marked', async () => {
    const asked: (string | null)[] = [];
    server.use(
      http.get('*/api/v1/realestate/properties', ({ request }) => {
        const archived = new URL(request.url).searchParams.get('archived');
        asked.push(archived);
        return HttpResponse.json(propertyList([propertySummary({ id: GARAGE, name: 'Garage' }), ...(archived ? [propertySummary({ archivedOn: '2025-09-01' })] : [])]));
      }),
      http.get('*/api/v1/realestate/loans', () => HttpResponse.json(list([summary({ archivedOn: '2025-09-01' })]))),
    );
    const { user, router } = await renderApp('/properties?tab=list');

    expect(await screen.findAllByText('Garage')).not.toHaveLength(0);
    expect(screen.queryByText('Archivé')).not.toBeInTheDocument();
    await user.click(screen.getByRole('switch', { name: 'Afficher les biens archivés' }));
    expect((await screen.findAllByText('Archivé')).length).toBeGreaterThan(0);
    expect(asked).toContain('true');
    expect(router.state.location.search).toMatchObject({ archived: 1 });

    await router.navigate({ to: '/loans', search: { tab: 'list', ended: 1 } });
    expect((await screen.findAllByText('Prêt maison')).length).toBeGreaterThan(0);
    expect(screen.getAllByText('Archivé').length).toBeGreaterThan(0);
  });
});
