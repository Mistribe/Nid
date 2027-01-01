import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from 'vitest';
import { expectNoAxeViolations } from '@/test/axe';
import { expectHeaderActionRule } from '@/test/headerActions';
import { renderApp } from '@/test/renderApp';
import { pick, pickYear } from '@/test/controls';
import { server } from '@/test/server';
import type { Rental2044, TaxEstimate } from '@/api/tax';
import { jointAssessment, soloAssessment } from './assessments/testData';
import { ADULT, estimate, result } from './taxTestData';

// The fixtures' current year is 2026: the page opens on the year of today's date.
beforeEach(() => { vi.useFakeTimers({ toFake: ['Date'] }); vi.setSystemTime(new Date(2026, 9, 12, 12)); });
afterEach(() => { vi.useRealTimers(); });

/** An estimate whose household rents a property out: the Déclarations tab then offers the 2044. */
const rentalEstimate = (): TaxEstimate => ({ ...estimate(), rentalProperties: [{ id: 'p1', name: 'Studio', acquiredIn: 2020 }] });

describe('TaxPage', () => {
  beforeAll(async () => { await import('./TaxPage'); }, 30_000);

  it('a cold load shows the overview’s skeleton, not a grey block', async () => {
    server.use(http.get('*/api/v1/tax', () => new Promise(() => {})));
    const { container } = await renderApp('/tax');

    const status = await screen.findByRole('status', { name: 'Calcul de l’impôt' });
    expect(container.querySelector('[data-slot="skeleton"]')).not.toBeNull();
    expect(status.querySelector('[class*="rounded-[22px]"]')).not.toBeNull();
  });

  it('the Évolution tab loads with a card skeleton', async () => {
    server.use(
      http.get('*/api/v1/tax/assessments', () => HttpResponse.json({ items: [{ ...soloAssessment({ year: 2019 }), netTax: undefined }] })),
      http.get('*/api/v1/tax', () => new Promise(() => {})),
    );
    const { container } = await renderApp('/tax?tab=evolution&year=2019');

    await screen.findByRole('tab', { name: 'Évolution' });
    expect(screen.getByRole('status', { name: 'Calcul de l’impôt' })).toBeInTheDocument();
    expect(container.querySelector('[data-slot="skeleton"]')).not.toBeNull();
  });

  it('the 2044 loads with a card skeleton', async () => {
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(rentalEstimate())),
      http.get('*/api/v1/tax/2044', () => new Promise(() => {})),
    );
    await renderApp('/tax?tab=declarations&form=2044');

    await screen.findByRole('radiogroup', { name: /formulaire/i });
    const status = screen.getByRole('status', { name: 'Calcul de l’impôt' });
    expect(status).toBeInTheDocument();
    expect(status.querySelector('[data-slot="skeleton"]')).not.toBeNull();
  });

  it('says where each person’s taxable salary comes from, and lists the payments behind it', async () => {
    const detail = (over: Partial<TaxEstimate['salaryDetail'][number]>): TaxEstimate['salaryDetail'][number] => ({
      person: ADULT, item: 'i1', name: 'Salaire Alice', on: '2026-01-31', note: 'Janvier', category: 'entered', amount: '4400.00', ...over,
    });
    const loaded = estimate();
    loaded.result.declarants[0]!.method = 'mixed';
    loaded.result.declarants[0]!.person = ADULT;
    loaded.salaryDetail = [
      detail({}),
      detail({ on: '2026-02-28', note: null, category: 'gross', amount: '4400.00' }),
      detail({ on: '2026-03-31', note: 'Mars', category: 'net', amount: '3900.00' }),
    ];
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    const { user, container } = await renderApp('/tax?tab=detail');

    const people = await screen.findByRole('table', { name: 'Revenus par déclarant' });
    const row = within(people).getByRole('row', { name: /Salaires nets imposables/ });
    expect(row).toHaveTextContent('mixte');
    await user.click(within(row).getByRole('button', { name: /Voir les versements/ }));
    const payments = within(row).getAllByRole('listitem').map((li) => li.textContent?.replace(/\s/g, ' '));
    expect(payments).toEqual([
      expect.stringContaining('31 janvier 2026'), expect.stringContaining('28 février 2026'), expect.stringContaining('31 mars 2026'),
    ]);
    expect(payments[0]).toContain('Janvier');
    expect(payments[0]).toContain('4 400,00 €');
    expect(payments[0]).toContain('saisi');
    expect(payments[1]).toContain('estimé');
    expect(payments[2]).toContain('estimé');
    await expectNoAxeViolations(container);
  });

  it('lists each person’s own payments by id when two adults share a display name', async () => {
    const OTHER = '0192f0aa-0000-7000-8000-0000000000a2';
    const loaded = estimate();
    loaded.adults = [{ id: ADULT, displayName: 'Alice' }, { id: OTHER, displayName: 'Alice' }];
    const base = loaded.result.declarants[0]!;
    loaded.result.declarants = [{ ...base, person: ADULT, method: 'entered' }, { ...base, person: OTHER, method: 'entered' }];
    const pay = (person: string, item: string, name: string, amount: string): TaxEstimate['salaryDetail'][number] =>
      ({ person, item, name, on: '2026-01-31', note: null, category: 'entered', amount });
    loaded.salaryDetail = [pay(ADULT, 'i1', 'Salaire premier', '1111.00'), pay(OTHER, 'i2', 'Salaire second', '2222.00')];
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    const { user } = await renderApp('/tax?tab=detail');

    const people = await screen.findByRole('table', { name: 'Revenus par déclarant' });
    const row = within(people).getByRole('row', { name: /Salaires nets imposables/ });
    const [first, second] = within(row).getAllByRole('cell');
    await user.click(within(first!).getByRole('button', { name: /Voir les versements/ }));
    await user.click(within(second!).getByRole('button', { name: /Voir les versements/ }));
    expect(first).toHaveTextContent('1 111,00 €');
    expect(first).not.toHaveTextContent('2 222,00 €');
    expect(second).toHaveTextContent('2 222,00 €');
    expect(second).not.toHaveTextContent('1 111,00 €');
  });

  it.each([['entered', 'saisi'], ['estimated', 'estimé']] as const)('marks a salary that is %s', async (method, pill) => {
    const loaded = estimate();
    loaded.result.declarants[0]!.method = method;
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    await renderApp('/tax?tab=detail');

    const people = await screen.findByRole('table', { name: 'Revenus par déclarant' });
    expect(within(people).getByRole('row', { name: /Salaires nets imposables/ })).toHaveTextContent(pill);
  });

  it('offers the rate seen on the payslips and shows the status’s rate as the default', async () => {
    const loaded = estimate();
    loaded.observedRates = { [ADULT]: '22.85' };
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    const { user } = await renderApp('/tax?tab=profile');

    const rate = await screen.findByRole('textbox', { name: 'Taux de cotisations (%) Alice' });
    expect(rate).toHaveAttribute('placeholder', '22 · celui du statut');
    expect(screen.getByText('Constaté sur vos bulletins : 22,85 %')).toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: 'Utiliser' }));
    expect(rate).toHaveValue('22,85');
    await pick(user, 'Statut Alice', 'Salarié cadre');
    expect(rate).toHaveAttribute('placeholder', '25 · celui du statut');
    expect(screen.getByRole('textbox', { name: 'Frais réels Alice' })).toHaveAttribute('placeholder', 'Abattement de 10 %');
  });

  it('shows where the PER ceiling comes from', async () => {
    const per = (source: string) => ({ ceiling: '3980.00', source, expiring: '0.00', contributions: '0.00', deducted: '0.00', excess: '0.00', remaining: '3980.00', minimum: '0.00', minimumEstimated: false });
    const loaded = estimate();
    loaded.result = result({ declarants: [{ ...result().declarants[0]!, person: ADULT, per: per('estimated') }] });
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    await renderApp('/tax?tab=profile');

    expect(await screen.findByRole('textbox', { name: 'Plafond épargne retraite (avis) Alice' })).toHaveAttribute('placeholder', expect.stringMatching(/^Estimé : 3\s980\s€$/));
    expect(screen.getByText('Estimé par Nid : saisissez celui de l’avis')).toBeInTheDocument();
  });

  it('says a ceiling was typed from the notice', async () => {
    const loaded = estimate();
    loaded.profile.perCeilings = { [ADULT]: '4637.00' };
    loaded.result = result({ declarants: [{ ...result().declarants[0]!, person: ADULT, per: { ceiling: '4637.00', source: 'notice', expiring: '0.00', contributions: '0.00', deducted: '0.00', excess: '0.00', remaining: '4637.00', minimum: '0.00', minimumEstimated: false } }] });
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    await renderApp('/tax?tab=profile');

    expect(await screen.findByText('Saisi depuis l’avis')).toBeInTheDocument();
  });

  it('explains the rental regime chosen and lists the Pinel commitments', async () => {
    const loaded = estimate();
    loaded.rentalProperties = [{ id: 'p1', name: 'Studio', acquiredIn: 2021 }];
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    const { user } = await renderApp('/tax?tab=profile');

    expect(await screen.findByText('Micro-foncier si les loyers du foyer ne dépassent pas 15 000 €, sinon réel.')).toBeInTheDocument();
    await user.click(screen.getByRole('radio', { name: 'réel' }));
    expect(screen.getByText('Loyers moins intérêts, assurance d’emprunt et charges.')).toBeInTheDocument();
    const pinel = screen.getByRole('table', { name: 'Réductions Pinel' });
    expect(within(pinel).getByRole('row', { name: /Studio 2021/ })).toHaveTextContent('Sans objet');
  });

  it('lists the profile’s sections and what to review in a profile carried over', async () => {
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json({ ...estimate(), profileFrom: 2025 })));
    await renderApp('/tax?tab=profile');

    const nav = await screen.findByRole('navigation', { name: 'Rubriques du profil' });
    expect(within(nav).getAllByRole('link').map((l) => l.getAttribute('href'))).toEqual(['#foyer', '#activite', '#retraite', '#depenses', '#placements', '#exoneres']);
    expect(within(nav).getByRole('link', { name: /Dépenses de l’année/ })).toHaveTextContent('à revoir');
    expect(within(nav).getByRole('link', { name: /Foyer/ })).not.toHaveTextContent('à revoir');
    expect(screen.getByRole('region', { name: 'Profil repris d’une autre année' })).toHaveTextContent(/Repris du profil de 2025/);
  });

  it('sends nothing and focuses the first invalid field on save', async () => {
    const sent: unknown[] = [];
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(estimate())),
      http.put('*/api/v1/tax/profile/:year', () => { sent.push(1); return HttpResponse.json(estimate()); }),
    );
    const { user } = await renderApp('/tax?tab=profile');

    await user.click(await screen.findByRole('button', { name: /Revenus exonérés \(heures supplémentaires/ }));
    await user.type(screen.getByLabelText('Revenus exonérés d’Alice'), 'abc');
    await user.click(screen.getByRole('button', { name: 'Enregistrer le profil' }));

    expect(screen.getByLabelText('Revenus exonérés d’Alice')).toHaveFocus();
    expect(sent).toEqual([]);
  });

  it('keeps the unused ceiling’s field while a saved value is cleared, and focuses it when asked for', async () => {
    const loaded = estimate();
    loaded.profile.perUnusedCeilings = { [ADULT]: '4000.00' };
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(loaded)));
    const { user } = await renderApp('/tax?tab=profile');

    const unused = await screen.findByRole('textbox', { name: 'Plafonds non utilisés Alice' });
    await user.clear(unused);
    expect(screen.getByRole('textbox', { name: 'Plafonds non utilisés Alice' })).toHaveFocus();
  });

  it('focuses the unused ceiling’s field once « + Saisir » is pressed', async () => {
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
    const { user } = await renderApp('/tax?tab=profile');

    await user.click(await screen.findByRole('button', { name: '+ Saisir les plafonds non utilisés' }));
    expect(screen.getByRole('textbox', { name: 'Plafonds non utilisés Alice' })).toHaveFocus();
  });

  it('leaves a refused save’s message behind on another year already loaded', async () => {
    server.use(
      http.get('*/api/v1/tax', ({ request }) => HttpResponse.json({ ...estimate(), year: Number(new URL(request.url).searchParams.get('year')) })),
      http.put('*/api/v1/tax/profile/:year', () => HttpResponse.json({ status: 400, detail: 'Profil refusé' }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })),
    );
    const { user } = await renderApp('/tax?tab=profile');

    await screen.findByLabelText('Emploi à domicile');
    await pickYear(user, '2025');
    await screen.findByLabelText('Emploi à domicile');
    await pickYear(user, '2026');
    await user.click(await screen.findByRole('button', { name: 'Enregistrer le profil' }));
    expect(await screen.findByText(/Profil refusé/)).toBeInTheDocument();
    await pickYear(user, '2025');

    expect(await screen.findByLabelText('Emploi à domicile')).toBeInTheDocument();
    expect(screen.queryByText(/Profil refusé/)).not.toBeInTheDocument();
  });

  it('folds the exempt incomes again on a year already loaded that has none', async () => {
    server.use(http.get('*/api/v1/tax', ({ request }) => {
      const year = Number(new URL(request.url).searchParams.get('year'));
      const loaded = { ...estimate(), year };
      if (year === 2026) loaded.profile = { ...loaded.profile, exemptIncomes: { [ADULT]: '1200.00' } };
      return HttpResponse.json(loaded);
    }));
    const { user } = await renderApp('/tax?tab=profile&year=2025');

    await screen.findByLabelText('Emploi à domicile');
    expect(screen.queryByLabelText('Revenus exonérés d’Alice')).not.toBeInTheDocument();
    await pickYear(user, '2026');
    expect(await screen.findByLabelText('Revenus exonérés d’Alice')).toBeInTheDocument();
    await pickYear(user, '2025');

    await screen.findByLabelText('Emploi à domicile');
    expect(screen.queryByLabelText('Revenus exonérés d’Alice')).not.toBeInTheDocument();
  });

  describe('profile fields a notice supplies', () => {
    const carried = () => {
      const loaded = estimate();
      loaded.rentalProperties = [{ id: 'p1', name: 'Studio', acquiredIn: 2020 }];
      loaded.profile = { ...loaded.profile, perCeilings: { [ADULT]: '1111.00' }, perUnusedCeilings: { [ADULT]: '222.00' }, rentalDeficitCarried: '33.00' };
      loaded.carriedFrom = { year: 2025, perCeilings: { [ADULT]: '5843.13' }, perCeilingsExpiring: {}, perUnusedCeilings: { [ADULT]: '3500.00' }, rentalDeficitCarried: '800.00' };
      return loaded;
    };

    it('Locks_only_the_fields_the_notice_supplies', async () => {
      server.use(http.get('*/api/v1/tax', () => HttpResponse.json(carried())));
      await renderApp('/tax?tab=profile');

      const ceiling = await screen.findByRole('textbox', { name: 'Plafond épargne retraite (avis) Alice' });
      expect(ceiling).toBeDisabled();
      expect(ceiling).toHaveValue('5843,13');
      expect(screen.getAllByText('Avis 2025')).toHaveLength(2);
      expect(screen.getByRole('textbox', { name: 'dont perdu au 31 décembre Alice' })).toBeEnabled();
      expect(screen.getByRole('textbox', { name: 'Plafonds non utilisés Alice' })).toBeDisabled();
      expect(screen.getByRole('textbox', { name: 'Plafonds non utilisés Alice' })).toHaveValue('3500,00');
      expect(screen.getByLabelText('Déficits fonciers antérieurs à reporter')).toBeEnabled();
      expect(screen.getByLabelText('Emploi à domicile')).toBeEnabled();
    });

    it('Saving_the_profile_keeps_the_stored_values_behind_locked_fields', async () => {
      const sent: unknown[] = [];
      server.use(
        http.get('*/api/v1/tax', () => HttpResponse.json(carried())),
        http.put('*/api/v1/tax/profile/:year', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json(carried()); }),
      );
      const { user } = await renderApp('/tax?tab=profile');

      await user.click(await screen.findByRole('button', { name: 'Enregistrer le profil' }));
      await screen.findByText('Profil enregistré.');
      expect(sent[0]).toMatchObject({ perCeilings: { [ADULT]: '1111.00' }, perUnusedCeilings: { [ADULT]: '222.00' }, rentalDeficitCarried: '33.00' });
    });

    it('The_notice_4BD_pre_fills_an_empty_field_and_is_saved_as_edited', async () => {
      const sent: unknown[] = [];
      const loaded = carried();
      loaded.profile = { ...loaded.profile, rentalDeficitCarried: '0.00' };
      server.use(
        http.get('*/api/v1/tax', () => HttpResponse.json(loaded)),
        http.put('*/api/v1/tax/profile/:year', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json(loaded); }),
      );
      const { user } = await renderApp('/tax?tab=profile');

      const field = await screen.findByLabelText('Déficits fonciers antérieurs à reporter');
      expect(field).toBeEnabled();
      expect(field).toHaveValue('800,00');
      expect(screen.getByText('D’après l’avis 2025, à ajuster')).toBeInTheDocument();
      await user.clear(field);
      await user.type(field, '650');
      await user.click(screen.getByRole('button', { name: 'Enregistrer le profil' }));
      await screen.findByText('Profil enregistré.');
      expect(sent[0]).toMatchObject({ rentalDeficitCarried: '650' });
    });

    it('does not suggest the 4BD of a household without rental property', async () => {
      const sent: unknown[] = [];
      const loaded = { ...carried(), rentalProperties: [] };
      loaded.profile = { ...loaded.profile, rentalDeficitCarried: '0.00' };
      server.use(
        http.get('*/api/v1/tax', () => HttpResponse.json(loaded)),
        http.put('*/api/v1/tax/profile/:year', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json(loaded); }),
      );
      const { user } = await renderApp('/tax?tab=profile');

      await user.click(await screen.findByRole('button', { name: 'Enregistrer le profil' }));
      await screen.findByText('Profil enregistré.');
      expect(screen.queryByLabelText('Déficits fonciers antérieurs à reporter')).not.toBeInTheDocument();
      expect(sent[0]).toMatchObject({ rentalDeficitCarried: '0.00' });
    });

    it('locks nothing without a carried notice', async () => {
      server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      await renderApp('/tax?tab=profile');

      expect(await screen.findByRole('textbox', { name: 'Plafond épargne retraite (avis) Alice' })).toBeEnabled();
    });
  });

  it('sends back the version of the profile it read', async () => {
    const sent: unknown[] = [];
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json({ ...estimate(), profileVersion: 7 })),
      http.put('*/api/v1/tax/profile/:year', async ({ request }) => { sent.push(await request.json()); return HttpResponse.json(estimate()); }),
    );
    const { user } = await renderApp('/tax?tab=profile');

    await user.click(await screen.findByRole('button', { name: 'Enregistrer le profil' }));
    await screen.findByText('Profil enregistré.');
    expect(sent[0]).toMatchObject({ version: 7 });
  });

  it('saves the profile for the year', async () => {
    const sent: unknown[] = [];
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(estimate())),
      http.put('*/api/v1/tax/profile/:year', async ({ request, params }) => {
        sent.push({ year: params.year, body: await request.json() });
        return HttpResponse.json(estimate());
      }),
    );
    const { user, container } = await renderApp('/tax?tab=profile');

    const home = await screen.findByLabelText('Emploi à domicile');
    await user.clear(home);
    await user.type(home, '9000');
    await user.type(screen.getByRole('textbox', { name: 'Taux de cotisations (%) Alice' }), '23,5');
    // A fallback for a missing tax notice: folded until asked for.
    expect(screen.queryByRole('textbox', { name: 'Plafonds non utilisés Alice' })).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: '+ Saisir les plafonds non utilisés' }));
    await user.type(screen.getByRole('textbox', { name: 'Plafonds non utilisés Alice' }), '4000');
    expect(screen.queryByLabelText('Revenus exonérés d’Alice')).not.toBeInTheDocument();
    await user.click(screen.getByRole('button', { name: /Revenus exonérés \(heures supplémentaires/ }));
    await user.type(screen.getByLabelText('Revenus exonérés d’Alice'), '2400,50');
    expect(screen.getByText('4 modifications non enregistrées')).toBeInTheDocument();
    // Beside the tab list, outside the form it submits.
    expect(within(screen.getByRole('form', { name: 'Profil fiscal' })).queryByRole('button', { name: 'Enregistrer le profil' })).not.toBeInTheDocument();
    await expectNoAxeViolations(container);
    await user.click(screen.getByRole('button', { name: 'Enregistrer le profil' }));

    expect(await screen.findByText('Profil enregistré.')).toBeInTheDocument();
    expect(sent[0]).toMatchObject({ year: '2026', body: {
      homeEmployment: '9000', childrenUnder6: 2, dependents: null, statuses: { [ADULT]: 'non_executive' },
      contributionRates: { [ADULT]: '23.5' }, actualExpenses: {}, perUnusedCeilings: { [ADULT]: '4000' },
      exemptIncomes: { [ADULT]: '2400.50' },
    } });
  });

  it('keeps the profile draft across tabs and resets it on another year', async () => {
    server.use(http.get('*/api/v1/tax', ({ request }) => HttpResponse.json({ ...estimate(), year: Number(new URL(request.url).searchParams.get('year')) })));
    const { user } = await renderApp('/tax?tab=profile');

    const home = await screen.findByLabelText('Emploi à domicile');
    await user.clear(home);
    await user.type(home, '9000');
    await user.click(screen.getByRole('tab', { name: 'Calcul' }));
    await user.click(screen.getByRole('tab', { name: 'Profil fiscal' }));

    expect(await screen.findByLabelText('Emploi à domicile')).toHaveValue('9000');
    expect(screen.getByText('1 modification non enregistrée')).toBeInTheDocument();
    await pickYear(user, '2025');
    expect(await screen.findByLabelText('Emploi à domicile')).toHaveValue('0,00');
    expect(screen.queryByText(/non enregistrée/)).not.toBeInTheDocument();
  });

  it('keeps the draft when the server refuses the profile', async () => {
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(estimate())),
      http.put('*/api/v1/tax/profile/:year', () => HttpResponse.json({ status: 400, detail: 'Profil refusé' }, { status: 400, headers: { 'Content-Type': 'application/problem+json' } })),
    );
    const { user } = await renderApp('/tax?tab=profile');

    const home = await screen.findByLabelText('Emploi à domicile');
    await user.clear(home);
    await user.type(home, '9000');
    await user.click(screen.getByRole('button', { name: 'Enregistrer le profil' }));

    expect(await screen.findByText(/Profil refusé/)).toBeInTheDocument();
    expect(screen.getByLabelText('Emploi à domicile')).toHaveValue('9000');
    expect(screen.getByText('1 modification non enregistrée')).toBeInTheDocument();
  });

  it('offers to pool the PER ceilings only to a couple', async () => {
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
    await renderApp('/tax?tab=profile');
    await screen.findByLabelText('Emploi à domicile');
    expect(screen.queryByRole('checkbox', { name: /Mutualiser/ })).not.toBeInTheDocument();
  });

  it('shows one column per declarant and the pooling of a couple', async () => {
    const couple = estimate();
    couple.adults = [...couple.adults, { id: 'b', displayName: 'Bob' }];
    server.use(http.get('*/api/v1/tax', () => HttpResponse.json(couple)));
    await renderApp('/tax?tab=profile');

    expect(await screen.findByRole('textbox', { name: 'Taux de cotisations (%) Bob' })).toBeInTheDocument();
    expect(screen.getByRole('checkbox', { name: /Mutualiser les plafonds des deux déclarants/ })).toBeInTheDocument();
  });

  it('marks every read of the profile stale once saved: the estimate, the 2044, the dashboard and the goals', async () => {
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(estimate())),
      http.put('*/api/v1/tax/profile/:year', () => HttpResponse.json(estimate())),
    );
    const { user, queryClient } = await renderApp('/tax?tab=profile');
    const invalidate = vi.spyOn(queryClient, 'invalidateQueries');

    await user.click(await screen.findByRole('button', { name: 'Enregistrer le profil' }));

    expect(await screen.findByText('Profil enregistré.')).toBeInTheDocument();
    expect(invalidate.mock.calls.map(([filters]) => filters?.queryKey)).toEqual(expect.arrayContaining([
      ['get', '/api/v1/tax'], ['get', '/api/v1/tax/2044'], ['get', '/api/v1/dashboard'],
      ['get', '/api/v1/goals'], ['get', '/api/v1/goals/{id}'],
    ]));
  });
});

const view2044 = (over: Partial<Rental2044> = {}): Rental2044 => ({
  year: 2025, regime: 'real', provisional: false,
  properties: [
    { id: 'a', name: 'Studio', lines: [{ line: '211', amount: '6000.00' }, { line: '263', amount: '4500.00' }] },
    { id: 'b', name: 'Loft', lines: [{ line: '211', amount: '1200.00' }] },
  ],
  totals: {
    receipts: '7200.00', charges: '1500.00', interest: '0.00', result: '5700.00', interestDeficit: '0.00', chargesDeficit: '0.00',
    globalDeficit: '0.00', carriedDeficit: '0.00', box4BA: '5700.00', box4BB: '0.00', box4BC: '0.00', box4BE: '0.00',
  },
  toCheck: [], notices: [],
  ...over,
});

describe('TaxPage, Déclaration 2044 tab', () => {
  beforeAll(async () => { await import('./TaxPage'); }, 30_000);

  it('asks last year, shows each property’s lines, the figures, the to-check list and the provisional mark', async () => {
    const asked: string[] = [];
    const loaded = view2044({
      provisional: true,
      toCheck: [{ property: 'a', name: 'Studio', occurredOn: '2025-04-02', category: 'works', note: 'Salle de bain', amount: '3000.00' }],
      notices: [{ code: 'rental_charges_removed', item: 'a', name: 'Studio', amount: '600.00' }],
    });
    server.use(
      http.get('*/api/v1/tax', ({ request }) => { asked.push(`tax ${new URL(request.url).searchParams.get('year')}`); return HttpResponse.json(rentalEstimate()); }),
      http.get('*/api/v1/tax/2044', ({ request }) => { asked.push(`2044 ${new URL(request.url).searchParams.get('year')}`); return HttpResponse.json(loaded); }),
    );
    const { container } = await renderApp('/tax?tab=2044');

    const studio = await screen.findByRole('region', { name: 'Studio' });
    expect(within(studio).getByText('211')).toBeInTheDocument();
    expect(within(studio).getByText('Loyers bruts')).toBeInTheDocument();
    expect(within(studio).getByText('6 000,00 €')).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Loft' })).toBeInTheDocument();
    expect(screen.getByText('Provisoire : l’année n’est pas terminée.')).toBeInTheDocument();
    expect(screen.getByText('Recettes')).toBeInTheDocument();
    expect(screen.getAllByText('5 700,00 €').length).toBeGreaterThan(0);
    const check = screen.getByRole('region', { name: 'À vérifier' });
    expect(within(check).getByRole('link', { name: 'Studio' })).toHaveAttribute('href', '/properties/a?tab=expenses');
    expect(within(check).getByText('Travaux')).toBeInTheDocument();
    expect(within(screen.getByRole('region', { name: 'À savoir' })).getByText('600,00 €')).toBeInTheDocument();
    expect(asked).toContain('2044 2025');
    expect(asked).toContain('tax 2025');
    await expectNoAxeViolations(container);
  });

  it('keeps the page while last year’s estimate loads: the menu does not vanish under the pointer', async () => {
    let release = () => {};
    const lastYear = new Promise<void>((resolve) => { release = resolve; });
    server.use(
      http.get('*/api/v1/tax', async ({ request }) => {
        if (new URL(request.url).searchParams.get('year') !== String(new Date().getFullYear())) await lastYear;
        return HttpResponse.json(rentalEstimate());
      }),
      http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())),
    );
    const { user } = await renderApp('/tax');

    await user.click(await screen.findByRole('tab', { name: 'Déclarations' }));
    await user.click(screen.getByRole('radio', { name: '2044' }));
    expect(screen.getByRole('tab', { name: 'Déclarations', selected: true })).toBeInTheDocument();
    expect(screen.queryByLabelText('Calcul de l’impôt')).not.toBeInTheDocument();
    release();
    expect(await screen.findByRole('region', { name: 'Studio' })).toBeInTheDocument();
  });

  it('holds the 2042 while last year’s estimate loads: this year’s would export under the wrong year', async () => {
    let release = () => {};
    const lastYear = new Promise<void>((resolve) => { release = resolve; });
    server.use(http.get('*/api/v1/tax', async ({ request }) => {
      const year = Number(new URL(request.url).searchParams.get('year'));
      if (year !== new Date().getFullYear()) await lastYear;
      return HttpResponse.json({ ...estimate(), year });
    }));
    const { user } = await renderApp('/tax');

    await user.click(await screen.findByRole('tab', { name: 'Déclarations' }));
    expect(screen.getByRole('status', { name: 'Calcul de l’impôt' })).toBeInTheDocument();
    expect(screen.queryByText('Cases remplies par Nid')).not.toBeInTheDocument();
    release();
    expect(await screen.findByText('Cases remplies par Nid')).toBeInTheDocument();
  });

  it('shows case 4BE and no form to fill under the micro-foncier', async () => {
    // The server always sends the columns; under micro none is shown, nor the to-check list.
    const micro = view2044({
      regime: 'micro', totals: { ...view2044().totals, box4BE: '7200.00' },
      toCheck: [{ property: 'a', name: 'Studio', occurredOn: '2025-04-02', category: 'works', note: null, amount: '3000.00' }],
    });
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(rentalEstimate())),
      http.get('*/api/v1/tax/2044', () => HttpResponse.json(micro)),
    );
    await renderApp('/tax?tab=2044');

    expect(await screen.findByText('Pas de 2044 à remplir au micro-foncier')).toBeInTheDocument();
    expect(screen.getByText('4BE')).toBeInTheDocument();
    expect(screen.getByText('7 200,00 €')).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Studio' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'Loft' })).not.toBeInTheDocument();
    expect(screen.queryByRole('region', { name: 'À vérifier' })).not.toBeInTheDocument();
    expect(screen.queryByText('211')).not.toBeInTheDocument();
  });

  it('numbers the deficit lines 435 and 438 when the interest exceeds the rents, 440 and 441 otherwise', async () => {
    const totals = { ...view2044().totals, result: '-500.00', globalDeficit: '500.00', carriedDeficit: '100.00' };
    const answer = (interestDeficit: string) => server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(rentalEstimate())),
      http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044({ totals: { ...totals, interestDeficit } }))),
    );
    answer('300.00');
    const first = await renderApp('/tax?tab=2044');
    expect(await screen.findByText('435')).toBeInTheDocument();
    expect(screen.getByText('438')).toBeInTheDocument();
    expect(screen.queryByText('440')).not.toBeInTheDocument();
    first.unmount();
    answer('0.00');
    await renderApp('/tax?tab=2044');
    expect(await screen.findByText('440')).toBeInTheDocument();
    expect(screen.getByText('441')).toBeInTheDocument();
    expect(screen.queryByText('435')).not.toBeInTheDocument();
  });

  it('falls back to last year when ?year= is not one of the offered years', async () => {
    const asked: string[] = [];
    server.use(
      http.get('*/api/v1/tax', ({ request }) => { asked.push(`tax ${new URL(request.url).searchParams.get('year')}`); return HttpResponse.json(rentalEstimate()); }),
      http.get('*/api/v1/tax/2044', ({ request }) => { asked.push(`2044 ${new URL(request.url).searchParams.get('year')}`); return HttpResponse.json(view2044()); }),
    );
    await renderApp('/tax?tab=2044&year=2019');

    await screen.findByRole('region', { name: 'Studio' });
    expect(asked).not.toContain('2044 2019');
    expect(asked).not.toContain('tax 2019');
  });

  it('says so when the year has no rental income', async () => {
    server.use(
      http.get('*/api/v1/tax', () => HttpResponse.json(rentalEstimate())),
      http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044({ properties: [] }))),
    );
    await renderApp('/tax?tab=2044');

    expect(await screen.findByText('Aucun revenu foncier cette année-là')).toBeInTheDocument();
  });

  describe('past notices', () => {
    const notices = (...items: ReturnType<typeof jointAssessment>[]) => http.get('*/api/v1/tax/assessments', () => HttpResponse.json({ items }));
    const taxCalls = () => {
      const years: (string | null)[] = [];
      server.use(http.get('*/api/v1/tax', ({ request }) => { years.push(new URL(request.url).searchParams.get('year')); return HttpResponse.json(estimate()); }));
      return years;
    };

    it('offers the years that have a notice', async () => {
      server.use(notices(soloAssessment({ year: 2016 }), jointAssessment({ year: 2018 })), http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      const { user } = await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      await user.click(screen.getByRole('button', { name: '2026, changer d’année' }));
      const grid = await screen.findByRole('dialog', { name: 'Année des revenus' });
      await waitFor(() => expect(within(grid).getAllByRole('button').map((b) => b.textContent)).toEqual(['2016 Avis', '2018 Avis', '2025 Estimation', '2026 Estimation']));
    });

    // The estimate's own history stops at the year it estimates; the page's list reads the whole one.
    const row = (year: number) => ({ year, source: 'estimate', tax: '1000.00', netTaxable: '30000.00', averageRate: '3.3' });
    const withHistory = (...years: number[]) => [
      http.get('*/api/v1/tax', ({ request }) => {
        const asked = Number(new URL(request.url).searchParams.get('year'));
        return HttpResponse.json({ ...estimate(), year: asked, history: years.filter((y) => y <= asked).map(row) });
      }),
      http.get('*/api/v1/tax/history', () => HttpResponse.json({ years: years.map(row) })),
    ];

    it('offers a past year Nid holds data for', async () => {
      server.use(notices(), ...withHistory(2022, 2025, 2026));
      const { user } = await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      await user.click(screen.getByRole('button', { name: '2026, changer d’année' }));
      const grid = await screen.findByRole('dialog', { name: 'Année des revenus' });
      await waitFor(() => expect(within(grid).getAllByRole('button').map((b) => b.textContent)).toEqual(['2022 Estimation', '2025 Estimation', '2026 Estimation']));
    });

    it('does not offer a year without data between two that have some', async () => {
      server.use(notices(), ...withHistory(2021, 2023, 2025, 2026));
      const { user } = await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      await user.click(screen.getByRole('button', { name: '2026, changer d’année' }));
      const grid = await screen.findByRole('dialog', { name: 'Année des revenus' });
      await waitFor(() => expect(within(grid).getAllByRole('button').map((b) => b.textContent)).toEqual(['2021 Estimation', '2023 Estimation', '2025 Estimation', '2026 Estimation']));
    });

    it('keeps offering the later years with data once an earlier one is open', async () => {
      server.use(notices(), ...withHistory(2021, 2022, 2023, 2025, 2026));
      const { user } = await renderApp('/tax?year=2021');

      await screen.findByRole('tab', { name: 'Calcul' });
      await user.click(screen.getByRole('button', { name: '2021, changer d’année' }));
      const grid = await screen.findByRole('dialog', { name: 'Année des revenus' });
      await waitFor(() => expect(within(grid).getAllByRole('button').map((b) => b.textContent)).toEqual(
        ['2021 Estimation', '2022 Estimation', '2023 Estimation', '2025 Estimation', '2026 Estimation']));
    });

    it('opens a past year of the rules from the URL and estimates it', async () => {
      server.use(notices());
      const years = taxCalls();
      await renderApp('/tax?year=2022');

      await screen.findByRole('tab', { name: 'Calcul' });
      expect(years).toEqual(['2022']);
      expect(screen.getByRole('button', { name: '2022, changer d’année' })).toBeInTheDocument();
    });

    it('marks a year with both a notice and an estimate', async () => {
      server.use(notices(jointAssessment({ year: 2025 })), http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      const { user } = await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      await user.click(screen.getByRole('button', { name: '2026, changer d’année' }));
      const grid = await screen.findByRole('dialog');
      await waitFor(() => expect(within(grid).getByRole('button', { name: /^2025/ })).toHaveTextContent('2025 Avis + estimation'));
    });

    it('puts the year in the header, not in a filter row', async () => {
      server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      const { container } = await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      const header = container.querySelector<HTMLElement>('[data-page-header]')!;
      expect(within(header).getByRole('group', { name: 'Année des revenus' })).toBeInTheDocument();
      expect(screen.queryByRole('group', { name: 'Filtres' })).toBeNull();
    });

    it('shows a past year’s notices without calling the estimate', async () => {
      const years = taxCalls();
      server.use(notices(jointAssessment({ year: 2018 })));
      await renderApp('/tax?year=2018');

      expect(await screen.findByRole('region', { name: 'Avis 2018' })).toBeInTheDocument();
      expect(years).toEqual([]);
    });

    it('has an Avis tab beside the estimate of a year that has a notice', async () => {
      server.use(notices(jointAssessment({ year: 2025 })), http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      const { user } = await renderApp('/tax?year=2025');

      await user.click(await screen.findByRole('tab', { name: 'Avis' }));
      expect(await screen.findByRole('region', { name: 'Avis 2025' })).toBeInTheDocument();
    });

    it('falls back to the overview when the year switched to has no notice', async () => {
      server.use(notices(jointAssessment({ year: 2025 })), http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      const { user } = await renderApp('/tax?year=2025&tab=assessment');

      await screen.findByRole('region', { name: 'Avis 2025' });
      await pickYear(user, '2026');
      expect(await screen.findByRole('tab', { name: 'Vue d’ensemble', selected: true })).toBeInTheDocument();
      expect(screen.getByRole('region', { name: /^Impôt total/ })).toBeInTheDocument();
    });

    it('has no Avis tab when the year has no notice', async () => {
      server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      await renderApp('/tax');

      await screen.findByRole('tab', { name: 'Calcul' });
      expect(screen.queryByRole('tab', { name: 'Avis' })).not.toBeInTheDocument();
    });

    it('does not offer a year without a readable notice', async () => {
      const years = taxCalls();
      await renderApp('/tax?year=2018');

      await screen.findByRole('tab', { name: 'Calcul' });
      expect(years).toEqual(['2026']);
    });

    it('shows the solo notices of « Moi »', async () => {
      server.use(
        http.get('*/api/v1/tax/assessments', ({ request }) => HttpResponse.json({ items: new URL(request.url).searchParams.get('scope') === 'me' ? [soloAssessment({ year: 2019 })] : [] })),
        http.get('*/api/v1/tax', () => HttpResponse.json(estimate())),
      );
      await renderApp('/tax?scope=me&year=2019');

      expect(await screen.findByRole('region', { name: 'Avis 2019' })).toBeInTheDocument();
    });

    it('adds a notice from the header', async () => {
      server.use(http.get('*/api/v1/tax', () => HttpResponse.json(estimate())));
      await renderApp('/tax');

      expect(await screen.findByRole('link', { name: 'Ajouter un avis' })).toHaveAttribute('href', '/tax/assessments/new');
    });
  });
});

describe('TaxPage, page grammar', () => {
  beforeAll(async () => { await import('./TaxPage'); }, 30_000);

  const follows = (a: Element, b: Element) => expect(a.compareDocumentPosition(b) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  const figures = () => screen.getByRole('region', { name: /^Impôt total/ });
  const notices = (...items: ReturnType<typeof jointAssessment>[]) => http.get('*/api/v1/tax/assessments', () => HttpResponse.json({ items }));
  const tax = () => http.get('*/api/v1/tax', () => HttpResponse.json(rentalEstimate()));

  it('the header holds the year, then « Ajouter un avis »', async () => {
    server.use(tax());
    const { container } = await renderApp('/tax');
    await screen.findByRole('tab', { name: 'Calcul' });

    expectHeaderActionRule(container);
    const header = container.querySelector<HTMLElement>('header[data-page-header]')!;
    expect([...header.querySelectorAll('[data-page-actions] :is(button, a[href])')].map((el) => el.getAttribute('aria-label') ?? el.textContent))
      .toEqual(['Année précédente', '2026, changer d’année', 'Année suivante', 'Ajouter un avis']);
    expect(within(header).queryByRole('combobox')).not.toBeInTheDocument();
  });

  it('the year sits in the header, above the tabs, the hero inside the first tab', async () => {
    server.use(tax());
    const { container } = await renderApp('/tax');
    await screen.findByRole('tab', { name: 'Calcul' });

    const year = screen.getByRole('group', { name: 'Année des revenus' });
    expect(year.closest('[data-page-actions]')).not.toBeNull();
    expect(screen.queryByRole('group', { name: 'Filtres' })).toBeNull();
    follows(year, screen.getByRole('tablist'));
    follows(screen.getByRole('tablist'), figures());
    expect(within(screen.getByRole('tabpanel', { name: 'Vue d’ensemble' })).getByRole('region', { name: /^Impôt total/ })).toBe(figures());
    expect(container.querySelector('.text-3xl')).toBeNull();
  });

  it('the year stays arrows and a grid past six years', async () => {
    server.use(tax(), notices(...[2019, 2020, 2021, 2022, 2023].map((year) => soloAssessment({ id: `0192f0aa-0000-7000-8000-00000000${year}`, year }))));
    const { user } = await renderApp('/tax');

    await screen.findByRole('tab', { name: 'Calcul' });
    expect(screen.queryByRole('combobox', { name: 'Année des revenus' })).toBeNull();
    await user.click(screen.getByRole('button', { name: '2026, changer d’année' }));
    const grid = await screen.findByRole('dialog');
    await waitFor(() => expect(within(grid).getAllByRole('button')).toHaveLength(7));
  });

  it('the tabs, in order', async () => {
    server.use(tax(), notices(jointAssessment({ year: 2025 })));
    await renderApp('/tax?year=2025');

    await screen.findByRole('tab', { name: 'Avis' });
    expect(screen.getAllByRole('tab').map((tab) => tab.textContent))
      .toEqual(['Vue d’ensemble', 'Calcul', 'Prélèvement', 'Avis', 'Évolution', 'Simuler', 'Profil fiscal', 'Déclarations']);
  });

  it('the profile is an ordinary tab', async () => {
    server.use(tax());
    const { user } = await renderApp('/tax');

    await user.click(await screen.findByRole('tab', { name: 'Profil fiscal' }));
    expect(await screen.findByRole('form', { name: 'Profil fiscal' })).toBeInTheDocument();
  });

  it.each([['detail', 'Calcul'], ['withholding', 'Prélèvement'], ['evolution', 'Évolution'], ['simulation', 'Simuler'], ['profile', 'Profil fiscal'], ['declarations', 'Déclarations']])(
    '?tab=%s opens its tab and shows no hero', async (id, label) => {
      server.use(tax(), http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())));
      await renderApp(`/tax?tab=${id}`);

      expect(await screen.findByRole('tab', { name: label, selected: true })).toBeInTheDocument();
      expect(screen.queryByRole('region', { name: /^Impôt total/ })).not.toBeInTheDocument();
    });

  it.each([['2042', '2042'], ['2044', '2044'], ['%222044%22', '2044']])('?tab=%s lands on Déclarations with its form', async (id, form) => {
    server.use(tax(), http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())));
    const { user, router } = await renderApp(`/tax?tab=${id}`);

    expect(await screen.findByRole('tab', { name: 'Déclarations', selected: true })).toBeInTheDocument();
    expect(screen.getByRole('radio', { name: form, checked: true })).toBeInTheDocument();
    expect(router.state.location.href).not.toContain('%22');
    if (form === '2044') expect(router.state.location.href).toContain('form=2044');
    await user.click(screen.getByRole('tab', { name: 'Calcul' }));
    expect(router.state.location.href).toContain('tab=detail');
    expect(router.state.location.href).not.toContain('%22');
  });

  it('the 2044 is chosen with a plain number in the URL, and an alias names its own form', async () => {
    server.use(tax(), http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())));
    const { user, router } = await renderApp('/tax?tab=2042&form=2044');

    await screen.findByRole('radio', { name: '2044' });
    expect(screen.getByRole('radio', { name: '2042', checked: true })).toBeInTheDocument();
    await user.click(screen.getByRole('radio', { name: '2044' }));
    await waitFor(() => expect(router.state.location.href).toContain('form=2044'));
    expect(router.state.location.href).not.toContain('%22');
    await user.click(screen.getByRole('radio', { name: '2042' }));
    await waitFor(() => expect(router.state.location.href).not.toContain('form='));
  });

  it('an old 2044 link to a past year lands on Avis', async () => {
    server.use(notices(jointAssessment({ year: 2018 })));
    await renderApp('/tax?tab=2044&year=2018');

    expect(await screen.findByRole('tab', { name: 'Avis', selected: true })).toBeInTheDocument();
    expect(screen.getByRole('region', { name: 'Avis 2018' })).toBeInTheDocument();
  });

  const history = (asked: string[] = []) => http.get('*/api/v1/tax/history', ({ request }) => {
    asked.push(new URL(request.url).search);
    return HttpResponse.json({ years: [{ year: 2018, source: 'assessment', tax: '2100.00', netTaxable: null, averageRate: null }] });
  });

  it('a past year offers Avis then Évolution', async () => {
    server.use(notices(jointAssessment({ year: 2018 })), history());
    const { user, router } = await renderApp('/tax?year=2018');

    expect(await screen.findByRole('tab', { name: 'Avis', selected: true })).toBeInTheDocument();
    expect(screen.getAllByRole('tab').map((tab) => tab.textContent)).toEqual(['Avis', 'Évolution']);
    expect(screen.getByRole('region', { name: 'Avis 2018' })).toBeInTheDocument();
    expect(within(screen.getByRole('group', { name: 'Année des revenus' })).getByRole('button', { name: '2018, changer d’année' })).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Évolution' }));
    expect(await screen.findByRole('tab', { name: 'Évolution', selected: true })).toBeInTheDocument();
    await user.click(screen.getByRole('tab', { name: 'Avis' }));
    expect(await screen.findByRole('tab', { name: 'Avis', selected: true })).toBeInTheDocument();
    expect((router.state.location.search as { tab?: string }).tab).toBeUndefined();
  });

  it('a past year’s Évolution reads the history only', async () => {
    const asked: string[] = [];
    server.use(notices(jointAssessment({ year: 2018 })), history(asked));
    await renderApp('/tax?year=2018&tab=evolution');

    const chart = await screen.findByRole('region', { name: 'Impôt année par année' });
    expect(chart).toBeInTheDocument();
    expect(asked).toEqual(['?scope=household']);
  });

  it('« Moi » asks the history of « Moi »', async () => {
    const asked: string[] = [];
    server.use(notices(soloAssessment({ year: 2018 })), history(asked));
    await renderApp('/tax?year=2018&tab=evolution&scope=me');

    await screen.findByRole('region', { name: 'Impôt année par année' });
    expect(asked).toEqual(['?scope=me']);
  });

  it('a cold load of a past year shows no hero skeleton', async () => {
    server.use(notices(jointAssessment({ year: 2018 })), http.get('*/api/v1/tax', () => new Promise(() => {})));
    const { container } = await renderApp('/tax?year=2018&tab=assessment');

    await screen.findByRole('tab', { name: 'Avis', selected: true });
    expect(container.querySelector('[class*="rounded-[22px]"]')).toBeNull();
  });

  it('opening the overview from last year’s tab shows its skeleton, not last year’s hero', async () => {
    let release = () => {};
    const gate = new Promise<void>((resolve) => { release = resolve; });
    server.use(
      http.get('*/api/v1/tax', async ({ request }) => {
        const year = Number(new URL(request.url).searchParams.get('year'));
        if (year === 2026) await gate;
        return HttpResponse.json({ ...rentalEstimate(), year, result: { ...result(), year } });
      }),
      http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())),
    );
    const { user } = await renderApp('/tax?tab=declarations');

    await screen.findByRole('radiogroup', { name: 'Formulaire' });
    await user.click(screen.getByRole('tab', { name: 'Vue d’ensemble' }));
    expect(await screen.findByRole('status', { name: 'Calcul de l’impôt' })).toBeInTheDocument();
    expect(screen.queryByRole('region', { name: /^Impôt total 2025/ })).not.toBeInTheDocument();
    release();
    expect(await screen.findByRole('region', { name: 'Impôt total 2026 · estimation' })).toBeInTheDocument();
  });

  it('the hero stays on this year after visiting Déclarations', async () => {
    server.use(tax(), http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())));
    const { user } = await renderApp('/tax');

    await user.click(await screen.findByRole('tab', { name: 'Déclarations' }));
    await user.click(screen.getByRole('tab', { name: 'Vue d’ensemble' }));
    expect(await screen.findByRole('region', { name: 'Impôt total 2026 · estimation' })).toBeInTheDocument();
  });

  it('Calcul holds the steps and nothing of the overview', async () => {
    server.use(tax());
    await renderApp('/tax?tab=detail');

    const panel = await screen.findByRole('tabpanel', { name: 'Calcul' });
    expect(await within(panel).findByRole('region', { name: 'Du revenu à l’impôt' })).toBeInTheDocument();
    expect(within(panel).queryByRole('region', { name: 'Où vont vos revenus' })).not.toBeInTheDocument();
    expect(within(panel).queryByRole('region', { name: 'À savoir' })).not.toBeInTheDocument();
    follows(screen.getByRole('tablist'), panel);
  });

  it('prints the hero with the overview', async () => {
    server.use(tax());
    await renderApp('/tax');

    expect(await screen.findByRole('region', { name: /^Impôt total/ })).toBeInTheDocument();
    expect(figures().parentElement).not.toHaveClass('print:hidden');
  });

  it('printing a declaration prints the form only', async () => {
    server.use(tax(), http.get('*/api/v1/tax/2044', () => HttpResponse.json(view2044())));
    await renderApp('/tax?tab=declarations&form=2044');

    await screen.findByRole('region', { name: 'Studio' });
    expect(screen.queryByRole('region', { name: /^Impôt total/ })).not.toBeInTheDocument();
    expect(screen.getByRole('group', { name: 'Année des revenus', hidden: true }).closest('header')!.parentElement).toHaveClass('print:hidden');
    expect(screen.getByRole('radiogroup', { name: 'Formulaire' }).parentElement).toHaveClass('print:hidden');
    expect(screen.getByRole('heading', { level: 2, name: 'Déclaration 2044 — revenus 2025', hidden: true })).toHaveClass('print:block');
  });
});
