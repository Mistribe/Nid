import { render, screen } from '@testing-library/react';
import { describe, expect, it } from 'vitest';
import type { TaxEstimate } from '@/api/tax';
import { expectNoAxeViolations } from '@/test/axe';
import { estimate } from '../taxTestData';
import { initialDraft } from './draft';
import { ExpensesSection } from './ExpensesSection';

function show(notices: TaxEstimate['notices'], inputs: Partial<TaxEstimate['inputs']> = {}) {
  const base = estimate();
  const shown: TaxEstimate = { ...base, notices, inputs: { ...base.inputs, ...inputs } };
  const value = initialDraft(shown);
  return render(<ExpensesSection estimate={shown} draft={{
    key: '2026-household', value, saved: value, set: () => {}, errors: {}, changes: 0, submit: () => true, pending: false, problem: null,
  }} />);
}
const notice = (code: string, monthsValidated: number, monthsEstimated: number) => ({ code, item: 'c1', name: 'Garde de Léa', amount: '1200.00', monthsValidated, monthsEstimated });
const childcare = () => screen.getByRole('textbox', { name: 'Garde hors du domicile' });
const home = () => screen.getByRole('textbox', { name: 'Emploi à domicile' });

describe('ExpensesSection', () => {
  it('says nothing more when no month is tracked', () => {
    show([]);

    expect(childcare()).not.toHaveAccessibleDescription(/L’estimation compte/);
    expect(home()).not.toHaveAccessibleDescription(/L’estimation compte/);
  });

  it('shows the childcare counted from the validated months instead of the field', async () => {
    const { container } = show([notice('childcare_from_statements', 12, 0)], { childcareOutsideHome: '1200.00' });

    expect(childcare()).toHaveAccessibleDescription(/L’estimation compte 1\s200,00\s€, d’après les mois enregistrés dans Nid, à la place de ce champ\./);
    expect(home()).not.toHaveAccessibleDescription(/L’estimation compte/);
    await expectNoAxeViolations(container);
  });

  it.each([['childcare_from_statements', 7, 5], ['childcare_estimated', 0, 12]])('says when months are estimated (%s)', (code, validated, estimated) => {
    show([notice(code, validated, estimated)], { childcareOutsideHome: '1200.00' });

    expect(childcare()).toHaveAccessibleDescription(/1\s200,00\s€.*estimés/);
  });

  it('shows the home employment counted from the tracked months', () => {
    show([notice('home_employment_from_months', 12, 0)], { homeEmployment: '3500.00' });

    expect(home()).toHaveAccessibleDescription(/L’estimation compte 3\s500,00\s€/);
    expect(childcare()).not.toHaveAccessibleDescription(/L’estimation compte/);
  });
});
