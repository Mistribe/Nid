import { Controller, useFormContext } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { DateField } from '@/components/form/DateField';
import { Field } from '@/components/form/Field';
import { InfoTip } from '@/components/InfoTip';
import { Input } from '@/components/ui/input';
import { Textarea } from '@/components/ui/textarea';
import { todayIso } from '@/lib/today';
import type { StatementValues } from './companyForm';
import { usePartnerName } from './names';
import '@/locales/companies';

/** A statement's date and figures, in the form around it: the house, the loan, and what each partner lent the SCI. */
export function StatementFields() {
  const { t } = useTranslation();
  const nameOf = usePartnerName();
  const { control, register, watch, formState: { errors } } = useFormContext<StatementValues>();
  const e = errors.statement;
  return (
    <>
      <div className="grid gap-3 sm:grid-cols-3">
        <Controller control={control} name="statement.asOf" render={({ field }) => (
          <Field label={t('company_form.date')} error={e?.asOf?.message}>{(c) => <DateField {...c} value={field.value} onChange={field.onChange} max={todayIso()} />}</Field>
        )} />
        <Field label={t('company_form.house_value')} error={e?.houseValue?.message}>{(c) => <Input inputMode="decimal" {...c} {...register('statement.houseValue')} />}</Field>
        <Field label={t('companies.loan')} hint={t('company_form.loan_hint')} error={e?.loanBalance?.message}
          tip={<InfoTip label={t('companies.loan')}>{t('companies.loan_tip')}</InfoTip>}>
          {(c) => <Input inputMode="decimal" {...c} {...register('statement.loanBalance')} />}
        </Field>
      </div>
      <fieldset className="space-y-2">
        <legend className="flex items-center gap-1.5 text-sm font-medium">{t('company_form.owed_title')}<InfoTip label={t('company_form.owed_title')}>{t('companies.owed_tip')}</InfoTip></legend>
        <div className="grid gap-3 sm:grid-cols-3">
          {watch('partners').map((p) => (
            <Field key={p.partnerId} label={t('company_form.owed_by', { name: nameOf(p.kind === 'person' ? { personId: p.personId } : { name: p.name }) })} error={e?.owed?.[p.partnerId]?.message}>
              {(c) => <Input inputMode="decimal" {...c} {...register(`statement.owed.${p.partnerId}`)} />}
            </Field>
          ))}
        </div>
      </fieldset>
      <Field label={t('company_form.note')} error={e?.note?.message}>{(c) => <Textarea {...c} {...register('statement.note')} />}</Field>
    </>
  );
}
