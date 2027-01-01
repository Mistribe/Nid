import { expect, test, type Page } from '@playwright/test';
import { fillDate, pick, toasts } from './controls';
import { signIn } from './session';

const day = (ago: number) => new Date(Date.now() - ago * 86_400_000).toISOString().slice(0, 10);

/** The net worth panel's table, item by item, where the SCI has its line. */
async function netWorthLines(page: Page) {
  await page.goto('/dashboard');
  const worth = page.getByRole('button', { name: /Patrimoine net/ });
  await expect(worth).toContainText('€');
  await worth.click();
  return page.getByRole('dialog', { name: 'Patrimoine net' }).getByRole('table', { name: 'Valeur de chaque élément' });
}

test('alice records an SCI held with bob and a relative outside the household, updates it, and deletes it: only the household’s part counts', async ({ page }) => {
  const name = `SCI ${Date.now()}`;
  await signIn(page, 'alice', '/properties');
  await page.goto('/companies/new');
  await page.getByLabel('Nom de la SCI').fill(name);
  await page.getByLabel('Nom de la maison').fill('Maison de famille');
  await page.getByRole('radio', { name: 'Partagé' }).click();
  await page.getByRole('button', { name: 'Continuer' }).click();

  const partner = (n: number) => page.getByRole('group', { name: `Associé ${n}` });
  // The person who fills the form is the first partner.
  await partner(1).getByLabel('Nombre de parts').fill('400');
  await page.getByRole('button', { name: 'Ajouter un associé' }).click();
  await pick(partner(2), 'Personne', /^Bob/);
  await partner(2).getByLabel('Nombre de parts').fill('400');
  await page.getByRole('button', { name: 'Ajouter un associé' }).click();
  await partner(3).getByRole('radio', { name: 'Un proche hors du foyer' }).click();
  await partner(3).getByLabel('Nom', { exact: true }).fill('Paul');
  await partner(3).getByLabel('Nombre de parts').fill('200');
  await page.getByRole('button', { name: 'Continuer' }).click();

  await fillDate(page, 'Date', day(3));
  await page.getByLabel('Valeur de la maison').fill('300000');
  await page.getByRole('textbox', { name: 'Crédit restant' }).fill('100000');
  await page.getByLabel(/^Prêté par Alice/).fill('10000');
  await page.getByRole('button', { name: 'Créer la SCI' }).click();

  // (300 000 − 100 000 − 10 000) × 80 % + the 10 000 the SCI owes Alice.
  await expect(page.getByRole('heading', { name, level: 1 })).toBeVisible();
  await expect(page.getByText('Compté dans le patrimoine du foyer')).toContainText('162 000,00 €');
  await expect(page.getByRole('row', { name: /Paul \(hors du foyer\)/ })).toContainText('38 000,00 €');
  const url = page.url();
  await expect((await netWorthLines(page)).getByRole('row', { name: new RegExp(name) })).toContainText(/162\s000/);

  await page.goto(url);
  await page.getByRole('button', { name: 'Mettre à jour' }).click();
  const update = page.getByRole('dialog', { name: 'Mettre à jour la SCI' });
  await fillDate(update, 'Date', day(2));
  await update.getByLabel('Valeur de la maison').fill('310000');
  await update.getByRole('button', { name: 'Enregistrer' }).click();
  await expect(toasts(page)).toContainText('Situation enregistrée.');
  await expect(page.getByText('Compté dans le patrimoine du foyer')).toContainText('170 000,00 €');
  await expect((await netWorthLines(page)).getByRole('row', { name: new RegExp(name) })).toContainText(/170\s000/);

  await page.goto(url);
  await page.getByRole('button', { name: 'Autres actions' }).click();
  await page.getByRole('menuitem', { name: 'Supprimer' }).click();
  await page.getByRole('alertdialog').or(page.getByRole('dialog')).getByRole('textbox').fill(name);
  await page.getByRole('button', { name: 'Supprimer définitivement' }).click();
  await expect(page).toHaveURL(/\/properties/);
  await page.goto('/properties?tab=list');
  await expect(page.getByRole('link', { name: 'Ajouter une SCI' })).toBeVisible();
  await expect(page.getByRole('link', { name })).toHaveCount(0);
  await expect((await netWorthLines(page)).getByRole('row', { name: new RegExp(name) })).toHaveCount(0);
});
