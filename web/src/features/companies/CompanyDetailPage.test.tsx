import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { CompanyDetail } from '@/api/companies';
import { expectNoAxeViolations } from '@/test/axe';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { COMPANY, companyDetail, PEOPLE } from './testData';

async function open(detail: CompanyDetail = companyDetail(), search = '') {
  server.use(
    http.get('*/api/v1/core/persons', () => HttpResponse.json(PEOPLE)),
    http.get('*/api/v1/realestate/companies/:id', () => HttpResponse.json(detail)),
  );
  const app = await renderApp(`/companies/${COMPANY}${search}`);
  await screen.findByRole('heading', { name: 'SCI Les Tilleuls', level: 1 });
  return app;
}

describe('CompanyDetailPage', () => {
  beforeAll(async () => { await import('./CompanyDetailPage'); }, 30_000);

  it('shows the figures and each partner as the server sent them', async () => {
    const { container } = await open();

    const figures = screen.getByRole('region', { name: 'Chiffres de la SCI' });
    for (const text of ['300 000,00 €', 'Maison de famille', '100 000,00 €', '10 000,00 €', '190 000,00 €', '30 décembre 2025']) expect(figures).toHaveTextContent(text);
    const table = screen.getByRole('table', { name: 'Associés de la SCI' });
    await waitFor(() => expect(within(table).getAllByRole('row').slice(1).map((r) => within(r).getAllByRole('cell').map((c) => c.textContent.replace(/\s/g, ' ')))).toEqual([
      ['Alice', '400', '40 %', '76 000,00 €', '10 000,00 €', '86 000,00 €'],
      ['Bob', '400', '40 %', '76 000,00 €', '0,00 €', '76 000,00 €'],
      ['Paul (hors du foyer)', '200', '20 %', '38 000,00 €', '0,00 €', '38 000,00 €'],
    ]));
    expect(screen.getByText(/Compté dans le patrimoine du foyer/)).toHaveTextContent('162 000,00 €');
    expect(screen.getByText(/Le crédit est payé par la SCI/)).toHaveTextContent('n’apparaît pas dans les engagements du foyer');
    for (const name of ['Crédit restant', 'Dû aux associés', 'Valeur des parts']) expect(within(figures).getByRole('button', { name: `À propos : ${name}` })).toBeInTheDocument();
    expect(screen.queryByRole('list', { name: 'Points à vérifier' })).not.toBeInTheDocument();
    await expectNoAxeViolations(container);
  });

  it('warns that the partners answer for the debts of an SCI worth less than it owes, and that a statement is old', async () => {
    await open(companyDetail({ warnings: ['company_negative', 'valuation_stale'] }));

    const warnings = screen.getByRole('list', { name: 'Points à vérifier' });
    expect(warnings).toHaveTextContent('Les associés répondent des dettes de la SCI.');
    expect(warnings).toHaveTextContent('30 décembre 2025');
  });

  it('opens on « Associés » and lists the statements, newest first, under « Historique »', async () => {
    const { user } = await open();

    expect(screen.getAllByRole('tab').map((x) => x.textContent)).toEqual(['Associés', 'Historique', 'Succession']);
    expect(screen.getByRole('tab', { name: 'Associés' })).toHaveAttribute('aria-selected', 'true');
    await user.click(screen.getByRole('tab', { name: 'Historique' }));
    const rows = within(await screen.findByRole('table', { name: 'Situations de la SCI' })).getAllByRole('row').slice(1);
    expect(rows[0]).toHaveTextContent('30 décembre 2025');
    expect(rows[0]).toHaveTextContent('Alice : 10 000,00 €');
    expect(rows[1]).toHaveTextContent('Paul : 2 500,00 €');
    expect(rows[1]).toHaveTextContent('Relevé de la banque');
  });

  it('shows no action to who cannot change the SCI', async () => {
    await open(companyDetail({ canWrite: false, canChangePartners: false }), '?tab=history');

    await screen.findByRole('table', { name: 'Situations de la SCI' });
    expect(screen.queryByRole('button', { name: 'Mettre à jour' })).not.toBeInTheDocument();
    expect(screen.queryByRole('button', { name: /^Actions sur la situation/ })).not.toBeInTheDocument();
    expect(screen.getByText('Vous pouvez consulter cette SCI, pas la modifier.')).toBeInTheDocument();
  });

  it('keeps the partners’ entry for its partners', async () => {
    const { user } = await open(companyDetail({ canChangePartners: false }));

    await user.click(screen.getByRole('button', { name: 'Autres actions' }));
    expect(await screen.findByRole('menuitem', { name: 'Modifier la SCI' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Modifier les associés' })).not.toBeInTheDocument();
  });

  it('archives, and deletes a statement with the version read but never the last one', async () => {
    const calls: string[] = [];
    server.use(
      http.post('*/api/v1/realestate/companies/:id/archive', () => { calls.push('archive'); return HttpResponse.json({ id: COMPANY }); }),
      http.delete('*/api/v1/realestate/companies/:id/statements/:s', ({ request, params }) => { calls.push(`${String(params.s)}${new URL(request.url).search}`); return new HttpResponse(null, { status: 204 }); }),
    );
    const { user } = await open(undefined, '?tab=history');

    await user.click(screen.getByRole('button', { name: 'Autres actions' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Archiver' }));
    await user.click(screen.getByRole('button', { name: 'Actions sur la situation du 31 décembre 2024' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Supprimer' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Confirmer' }));
    await waitFor(() => expect(calls).toEqual(['archive', 's1?version=7']));
  });

  it('offers no deletion of the only statement', async () => {
    const one = companyDetail();
    const { user } = await open({ ...one, statements: one.statements.slice(0, 1) }, '?tab=history');

    await user.click(await screen.findByRole('button', { name: 'Actions sur la situation du 30 décembre 2025' }));
    expect(await screen.findByRole('menuitem', { name: 'Modifier' })).toBeInTheDocument();
    expect(screen.queryByRole('menuitem', { name: 'Supprimer' })).not.toBeInTheDocument();
  });
});
