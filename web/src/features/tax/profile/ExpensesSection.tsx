import { useTranslation } from 'react-i18next';
import { Section } from '@/components/page/Section';
import { Field } from '@/components/form/Field';
import { Input } from '@/components/ui/input';
import { eur } from '../ResultTable';
import { AmountField, errorText, type SectionProps } from './fields';
import '@/locales/tax';

/** The 2025 aid donations have two boxes: 7UD until 13 October, 7UQ from 14 October (loi de finances pour 2026, art. 28). */
const SPLIT_AID_YEAR = 2025;
/** The aid donations' 75 % cap: 1 000 € before the 2025 revenues. */
export const aidCap = (year: number) => (year < SPLIT_AID_YEAR ? '1 000' : '2 000');

/** The year's expenses that open a credit or a reduction, with their 2042 boxes. */
export function ExpensesSection({ estimate, draft }: SectionProps) {
  const split = estimate.year === SPLIT_AID_YEAR;
  const { t } = useTranslation();
  // The months tracked in Nid replace these two fields: the hint says what the estimate counts instead (the server's figure).
  const hint = (text: string, codes: readonly string[], counted: string) => {
    const tracked = estimate.notices.filter((n) => codes.includes(n.code));
    if (!tracked.length) return text;
    const key = tracked.some((n) => n.monthsEstimated) ? 'tax.profile.tracked_estimated' : 'tax.profile.tracked';
    return `${text} ${t(key, { amount: eur(counted) })}`;
  };
  return (
    <Section id="depenses" title={t('tax.profile.expenses')}>
      <div className="grid gap-3 sm:grid-cols-2">
        <AmountField draft={draft} name="childcareOutsideHome"
          hint={hint(t('tax.profile.childcare_hint'), ['childcare_from_statements', 'childcare_estimated'], estimate.inputs.childcareOutsideHome)} badge="7GA" />
        <AmountField draft={draft} name="homeEmployment"
          hint={hint(t('tax.profile.home_hint'), ['home_employment_from_months'], estimate.inputs.homeEmployment)} badge="7DB" />
        <AmountField draft={draft} name="donations" badge="7UF" />
        <AmountField draft={draft} name="donationsAid" hint={split ? t('tax.profile.aid_hint_early') : t('tax.profile.aid_hint', { cap: aidCap(estimate.year) })} badge="7UD" />
        {split && <AmountField draft={draft} name="donationsAidLate" hint={t('tax.profile.aid_hint_late')} badge="7UQ" />}
        <AmountField draft={draft} name="alimonyPaid" hint={t('tax.profile.alimony_hint')} badge="6GP" />
        <AmountField draft={draft} name="alimonyAdultChildren" hint={t('tax.profile.alimony_children_hint')} badge="6GI" />
        <Field label={t('tax.profile.alimony_children')} error={errorText(t, draft.errors, 'alimonyChildren')}>
          {(c) => <Input inputMode="numeric" {...c} value={draft.value.alimonyChildren} onChange={(e) => draft.set({ alimonyChildren: e.target.value })} />}
        </Field>
      </div>
    </Section>
  );
}
