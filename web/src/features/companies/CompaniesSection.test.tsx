import { screen, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, beforeEach, describe, expect, it } from 'vitest';
import type { CompanySummary } from '@/api/companies';
import { itemRoute } from '@/components/ItemLink';
import { propertyList, propertySummary } from '@/features/properties/testData';
import { expectNoAxeViolations } from '@/test/axe';
import { expectOnePrimary } from '@/test/headerActions';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { COMPANY, companySummary, PEOPLE } from './testData';

const serve = (companies: CompanySummary[], properties = [propertySummary()]) => server.use(
  http.get('*/api/v1/core/persons', () => HttpResponse.json(PEOPLE)),
  http.get('*/api/v1/realestate/properties', () => HttpResponse.json(propertyList(properties))),
  http.get('*/api/v1/realestate/companies', ({ request }) => HttpResponse.json({ companies: new URL(request.url).searchParams.get('scope') === 'household' ? companies : [] })),
);

describe('CompaniesSection', () => {
  beforeAll(async () => { await import('../properties/PropertiesPage'); }, 30_000);
  beforeEach(() => serve([companySummary()]));

  it('lists each SCI with its owners, the household part and the date, under the properties', async () => {
    const { container } = await renderApp('/properties?tab=list');

    const table = await screen.findByRole('table', { name: 'Liste des SCI' });
    expect(within(table).getAllByRole('columnheader').map((h) => h.textContent)).toEqual(['Nom', 'Propriétaire', 'Part du foyer', 'Situation au']);
    const row = within(table).getAllByRole('row')[1]!;
    expect(within(row).getByRole('link', { name: /SCI Les Tilleuls/ })).toHaveAttribute('href', `/companies/${COMPANY}`);
    expect(await within(row).findByText('Alice')).toBeInTheDocument();
    expect(row).toHaveTextContent('162 000,00 €');
    expect(row).toHaveTextContent('30 décembre 2025');
    expect(row).not.toHaveTextContent('À mettre à jour');
    expect(screen.getByRole('link', { name: 'Ajouter une SCI' })).toHaveAttribute('href', '/companies/new');
    await expectNoAxeViolations(container);
  });

  it('says in words that a statement is old or an SCI archived', async () => {
    serve([companySummary({ stale: true, archived: true })]);
    await renderApp('/properties?tab=list');

    const row = within(await screen.findByRole('table', { name: 'Liste des SCI' })).getAllByRole('row')[1]!;
    expect(row).toHaveTextContent('À mettre à jour');
    expect(row).toHaveTextContent('Archivée');
  });

  it('offers to add one when there is none, even in a household without a property', async () => {
    serve([], []);
    const { container } = await renderApp('/properties?tab=list');

    expect(await screen.findByText(/Une maison détenue par une société civile immobilière/)).toBeInTheDocument();
    expect(screen.getByRole('link', { name: 'Ajouter une SCI' })).toBeInTheDocument();
    expect(await screen.findByRole('heading', { name: 'Aucun bien pour l’instant' })).toBeInTheDocument();
    expectOnePrimary(container);
  });

  it('links a dashboard line of the module to the SCI, not to an investment', () => {
    expect(itemRoute('companies', COMPANY)).toEqual({ to: '/companies/$id', params: { id: COMPANY } });
  });
});
