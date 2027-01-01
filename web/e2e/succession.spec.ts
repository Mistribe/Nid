import { expect, test, type Page } from '@playwright/test';
import { pick, toasts } from './controls';
import { signIn } from './session';

/** Alice 400 shares, Bob 400, Paul 200 outside the household; 300 000 € of house, 100 000 € of loan, 10 000 € lent by Alice. */
async function createCompany(page: Page, name: string): Promise<void> {
  await page.goto('/companies/new');
  await page.getByLabel('Nom de la SCI').fill(name);
  await page.getByLabel('Nom de la maison').fill('Maison de famille');
  await page.getByRole('radio', { name: 'Partagé' }).click();
  await page.getByRole('button', { name: 'Continuer' }).click();
  const partner = (n: number) => page.getByRole('group', { name: `Associé ${n}` });
  await partner(1).getByLabel('Nombre de parts').fill('400');
  await page.getByRole('button', { name: 'Ajouter un associé' }).click();
  await pick(partner(2), 'Personne', /^Bob/);
  await partner(2).getByLabel('Nombre de parts').fill('400');
  await page.getByRole('button', { name: 'Ajouter un associé' }).click();
  await partner(3).getByRole('radio', { name: 'Un proche hors du foyer' }).click();
  await partner(3).getByLabel('Nom', { exact: true }).fill('Paul');
  await partner(3).getByLabel('Nombre de parts').fill('200');
  await page.getByRole('button', { name: 'Continuer' }).click();
  await page.getByLabel('Valeur de la maison').fill('300000');
  await page.getByRole('textbox', { name: 'Crédit restant' }).fill('100000');
  await page.getByLabel(/^Prêté par Alice/).fill('10000');
  await page.getByRole('button', { name: 'Créer la SCI' }).click();
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
}

test('alice records the family situation of a partner outside the household, reads the estimate, then corrects it', async ({ page }) => {
  await signIn(page, 'alice', '/properties');
  await createCompany(page, `SCI ${Date.now()}`);

  await page.getByRole('tab', { name: 'Succession' }).click();
  await pick(page, 'Si cette personne décédait aujourd’hui', /^Paul/);
  await page.getByRole('link', { name: 'Renseigner sa situation' }).click();
  const next = () => page.getByRole('button', { name: 'Continuer' }).click();
  await page.getByRole('radio', { name: 'Ni mariage ni PACS' }).click();
  await next();
  const child = (n: number) => page.getByRole('group', { name: `Enfant ${n}` });
  await page.getByRole('button', { name: 'Ajouter un enfant' }).click();
  await pick(child(1), 'Qui est-ce ?', /^Alice/);
  await page.getByRole('button', { name: 'Ajouter un enfant' }).click();
  await pick(child(2), 'Qui est-ce ?', 'Quelqu’un d’autre');
  await child(2).getByLabel('Nom', { exact: true }).fill('Marc');
  await next();
  await next();
  await page.getByLabel('Autres biens, en euros').fill('150000');
  await page.getByRole('button', { name: 'Enregistrer' }).click();

  // 38 000 + 150 000 + 9 400 − 1 500, half each, under the 100 000 € allowance.
  await expect(toasts(page)).toContainText('Situation familiale enregistrée.');
  const estate = page.getByRole('region', { name: 'Succession de Paul' });
  await expect(estate).toContainText(/195\s900,00/);
  await expect(page.getByRole('row', { name: /^Marc/ })).toContainText(/97\s950,00/);
  await expect(page.getByText('Total des droits :')).toContainText('0,00');
  const after = page.getByRole('list', { name: 'La SCI après' }).getByRole('listitem');
  await expect(after).toHaveText([/^Alice.* : 500$/, /^Bob.* : 400$/, 'Marc : 100']);
  await expect(page.getByText('Cette estimation ne remplace pas un notaire.')).toBeVisible();

  await page.getByRole('link', { name: 'Modifier sa situation' }).click();
  await next();
  await expect(child(2).getByLabel('Nom', { exact: true })).toHaveValue('Marc');
  await next();
  await next();
  await page.getByLabel('Autres biens, en euros').fill('350000');
  await page.getByRole('button', { name: 'Enregistrer' }).click();
  await expect(estate).toContainText(/405\s900,00/);
  await expect(page.getByRole('row', { name: /^Marc/ })).toContainText(/18\s784,00/);
});
