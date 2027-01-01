import { PlusIcon, XIcon } from 'lucide-react';
import { Controller, useFieldArray, useFormContext } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { PERSONS } from '@/api/persons';
import { Field } from '@/components/form/Field';
import { Segmented } from '@/components/form/Segmented';
import { SelectField } from '@/components/form/SelectField';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { newPartner, type PartnerRow, type PartnersValues } from './companyForm';
import { usePartnerName } from './names';
import '@/locales/companies';

/**
 * The partners of the form around it. `blocked` says why a partner cannot be removed, shown on its row instead of removing it.
 * `recorded`: the partners already saved. They stay who they are (a name may be corrected): giving one's place is removing and adding.
 * The total of shares is a count, not an amount: the browser may add it.
 */
export function PartnersFields({ blocked, recorded = [] }: { blocked?: (row: PartnerRow) => string | undefined; recorded?: readonly string[] }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const people = $api.useQuery('get', PERSONS).data ?? [];
  const nameOf = usePartnerName();
  const { control, register, watch, setError, formState: { errors } } = useFormContext<PartnersValues>();
  const { fields, append, remove } = useFieldArray({ control, name: 'partners' });
  const rows = watch('partners');
  const counts = rows.map((r) => r.shares.trim());
  const total = counts.every((c) => /^\d{1,9}$/.test(c)) ? counts.reduce((sum, c) => sum + Number(c), 0) : null;
  const listError = errors.partners?.message ?? errors.partners?.root?.message;
  const nameFor = (row: PartnerRow, i: number) => nameOf(row.kind === 'person' ? { personId: row.personId } : { name: row.name }) || t('company_form.unnamed', { n: i + 1 });

  return (
    <div className="space-y-4">
      {fields.map((field, i) => {
        const row = rows[i] ?? field;
        const e = errors.partners?.[i];
        const saved = recorded.includes(row.partnerId);
        return (
          <fieldset key={field.id} className="space-y-2 rounded-lg border p-3">
            <legend className="px-1 text-sm font-medium">{t('company_form.partner', { n: i + 1 })}</legend>
            {saved ? null : <Controller control={control} name={`partners.${i}.kind`} render={({ field: kind }) => (
              <Segmented aria-label={t('company_form.kind')} value={kind.value} onValueChange={kind.onChange}
                options={[{ value: 'person', label: t('company_form.kind_person') }, { value: 'outside', label: t('company_form.kind_outside') }]} />
            )} />}
            <div className="grid grid-cols-[minmax(0,1fr)_7rem_auto] items-start gap-2">
              {row.kind === 'person' ? (
                <Controller control={control} name={`partners.${i}.personId`} render={({ field: person }) => (
                  <Field label={t('company_form.person')} error={e?.personId?.message}>
                    {(c) => <SelectField {...c} value={person.value} onValueChange={person.onChange} disabled={saved} options={people.map((p) => ({ value: p.id, label: p.displayName }))} />}
                  </Field>
                )} />
              ) : (
                <Field label={t('company_form.partner_name')} error={e?.name?.message}>{(c) => <Input {...c} {...register(`partners.${i}.name`)} />}</Field>
              )}
              <Field label={t('company_form.shares')} error={e?.shares?.message}>{(c) => <Input inputMode="numeric" {...c} {...register(`partners.${i}.shares`)} />}</Field>
              {fields.length > 1 ? (
                <Button type="button" variant="ghost" size="icon" className="mt-6" aria-label={t('company_form.remove_partner', { name: nameFor(row, i) })}
                  onClick={() => { const why = blocked?.(row); if (why) setError(`partners.${i}.shares`, { type: 'blocked', message: why }); else remove(i); }}>
                  <XIcon aria-hidden="true" />
                </Button>
              ) : null}
            </div>
          </fieldset>
        );
      })}
      {listError ? <p role="alert" className="text-sm text-destructive">{listError}</p> : null}
      <div className="flex flex-wrap items-center justify-between gap-2">
        <Button type="button" variant="ghost" size="sm" onClick={() => append(newPartner())}><PlusIcon aria-hidden="true" />{t('company_form.add_partner')}</Button>
        {total ? <p className="text-sm text-muted-foreground">{t('company_form.total_shares', { count: total, shown: total.toLocaleString('fr-FR') })}</p> : null}
      </div>
    </div>
  );
}
