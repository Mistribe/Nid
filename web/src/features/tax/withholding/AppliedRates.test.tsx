import { screen, waitFor, within } from '@testing-library/react';
import { http, HttpResponse } from 'msw/http';
import { beforeAll, describe, expect, it } from 'vitest';
import type { WithholdingRateChange } from '@/api/tax';
import { expectNoAxeViolations } from '@/test/axe';
import { pick } from '@/test/controls';
import { renderApp } from '@/test/renderApp';
import { server } from '@/test/server';
import { ADULT, estimate } from '../taxTestData';

const BOB = '0192f0aa-0000-7000-8000-0000000000b2';
const may: WithholdingRateChange = { fromMonth: 5, origin: 'modulation', rates: { [ADULT]: '6.0', [BOB]: '8.5' }, rentalMonthly: null };

/** The tab over a fake server that keeps what is sent; `answer` refuses the write instead. */
async function open({ changes = [] as WithholdingRateChange[], rentals = false, renewalDue = false, answer }: {
  changes?: WithholdingRateChange[]; rentals?: boolean; renewalDue?: boolean; answer?: () => Response;
} = {}) {
  const sent: unknown[] = [];
  const loaded = estimate();
  loaded.adults = [{ id: ADULT, displayName: 'Alice' }, { id: BOB, displayName: 'Bob' }];
  loaded.appliedRates = { changes, version: changes.length ? 7 : null, renewalDue };
  if (rentals) loaded.result.withholding.rentalDeclared = '6000.00';
  server.use(
    http.get('*/api/v1/tax', () => HttpResponse.json(loaded)),
    http.put('*/api/v1/tax/withholding/2026', async ({ request }) => {
      const body = await request.json() as { changes: WithholdingRateChange[] };
      sent.push(body);
      if (answer) return answer();
      loaded.appliedRates = { changes: [...body.changes].sort((a, b) => a.fromMonth - b.fromMonth), version: 8, renewalDue };
      return HttpResponse.json(loaded);
    }),
  );
  const view = await renderApp('/tax?tab=withholding&year=2026');
  const card = await screen.findByRole('region', { name: 'Taux appliqués en 2026' });
  return { ...view, card, sent };
}

describe('AppliedRates', () => {
  beforeAll(async () => { await import('../TaxPage'); }, 30_000);

  it('invites to enter a rate when there is none, then records a modulation', async () => {
    const { user, card, sent } = await open();
    expect(card).toHaveTextContent('Sans saisie, Nid prend le taux du foyer qu’il calcule.');

    await user.click(within(card).getByRole('button', { name: 'Ajouter un taux' }));
    const dialog = await screen.findByRole('dialog', { name: 'Ajouter un taux' });
    expect(within(dialog).getByRole('radio', { name: 'Modulation' })).toBeChecked();
    expect(within(dialog).queryByLabelText(/Acompte foncier/)).toBeNull();
    await pick(user, 'À partir de', 'mai');
    await user.type(within(dialog).getByLabelText('Taux de Alice (%)'), '6,5');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual([{ changes: [{ fromMonth: 5, origin: 'modulation', rates: { [ADULT]: '6.5' }, rentalMonthly: null }], version: null }]));
    const row = await within(card).findByRole('row', { name: /^mai/ });
    expect(row.textContent.replace(/\s/g, ' ')).toContain('6,5 %—Modulation');
    expect(screen.queryByRole('dialog')).toBeNull();
  });

  it('corrects a rate, the others and the version going along', async () => {
    const january: WithholdingRateChange = { fromMonth: 1, origin: 'administration', rates: { [ADULT]: '8.2' }, rentalMonthly: null };
    const { user, card, sent } = await open({ changes: [january, may] });
    await user.click(within(card).getByRole('button', { name: 'Actions du taux de mai' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Modifier' }));
    const dialog = await screen.findByRole('dialog', { name: 'Modifier le taux' });
    // A month already taken is not offered.
    await user.click(within(dialog).getByRole('combobox', { name: 'À partir de' }));
    expect(screen.queryByRole('option', { name: 'janvier' })).toBeNull();
    await user.click(await screen.findByRole('option', { name: 'juin' }));
    await user.clear(within(dialog).getByLabelText('Taux de Bob (%)'));
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));

    await waitFor(() => expect(sent).toEqual([{ changes: [january, { ...may, fromMonth: 6, rates: { [ADULT]: '6.0' } }], version: 7 }]));
  });

  it('removes a rate after asking', async () => {
    const { user, card, sent } = await open({ changes: [may] });
    await user.click(within(card).getByRole('button', { name: 'Actions du taux de mai' }));
    await user.click(await screen.findByRole('menuitem', { name: 'Supprimer' }));
    await user.click(within(await screen.findByRole('alertdialog')).getByRole('button', { name: 'Supprimer' }));

    await waitFor(() => expect(sent).toEqual([{ changes: [], version: 7 }]));
    expect(await within(card).findByText(/Sans saisie/)).toBeInTheDocument();
  });

  it('refuses a rate out of bounds and an empty form before sending', async () => {
    const { user, card, sent } = await open();
    await user.click(within(card).getByRole('button', { name: 'Ajouter un taux' }));
    const dialog = await screen.findByRole('dialog');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));
    expect(within(dialog).getByText('Indiquez au moins un taux.')).toBeInTheDocument();
    for (const wrong of ['61', '8,25', 'abc']) {
      await user.clear(within(dialog).getByLabelText('Taux de Alice (%)'));
      await user.type(within(dialog).getByLabelText('Taux de Alice (%)'), wrong);
      await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));
      expect(within(dialog).getByText(/Un pourcentage de 0 à 60/)).toBeInTheDocument();
    }
    expect(sent).toEqual([]);
  });

  it('asks for the rental instalment only with rents', async () => {
    const { user, card, sent } = await open({ rentals: true });
    await user.click(within(card).getByRole('button', { name: 'Ajouter un taux' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText(/^Acompte foncier d’impôt/), '45,50');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));
    await waitFor(() => expect(sent).toMatchObject([{ changes: [{ rates: {}, rentalMonthly: '45.50' }] }]));
    expect(await within(card).findByRole('columnheader', { name: 'Acompte foncier' })).toBeInTheDocument();
  });

  it('keeps the dialog open when the other adult saved meanwhile', async () => {
    const { user, card } = await open({ changes: [may], answer: () => HttpResponse.json({ status: 409, code: 'tax.withholding_conflict' }, { status: 409 }) });
    await user.click(within(card).getByRole('button', { name: 'Ajouter un taux' }));
    const dialog = await screen.findByRole('dialog');
    await user.type(within(dialog).getByLabelText('Taux de Bob (%)'), '4');
    await user.click(within(dialog).getByRole('button', { name: 'Enregistrer' }));
    expect(await within(dialog).findByRole('alert')).toHaveTextContent(/a changé entre-temps/);
  });

  it('says what the months before take, and reminds in December that a modulation stops', async () => {
    const { card, container } = await open({ changes: [may], renewalDue: true });
    expect(card).toHaveTextContent('Avant mai, Nid prend le taux du foyer qu’il calcule.');
    expect(card).toHaveTextContent('Votre modulation s’arrête au 31 décembre.');
    expect(card).toHaveTextContent('pour 2027');
    await expectNoAxeViolations(container);
  });
});
