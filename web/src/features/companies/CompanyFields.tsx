import { useId } from 'react';
import { Controller, useFormContext } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { Field } from '@/components/form/Field';
import { Segmented } from '@/components/form/Segmented';
import { Input } from '@/components/ui/input';
import { Textarea } from '@/components/ui/textarea';
import '@/locales/companies';
import '@/locales/forms';

export type CompanyFieldsValues = { name: string; houseLabel: string; note: string; visibility: 'shared' | 'private' };

/** The SCI's name, its house's, a note, and who sees it (`withVisibility`: its partners' to change). `asks`: « Privé » goes to the other adult first. */
export function CompanyFields({ withVisibility, asks = false }: { withVisibility: boolean; asks?: boolean }) {
  const { t } = useTranslation();
  const [label, effect] = [useId(), useId()];
  const { control, register, watch, formState: { errors: e } } = useFormContext<CompanyFieldsValues>();
  const visibility = watch('visibility');
  return (
    <>
      <div className="grid gap-3 sm:grid-cols-2">
        <Field label={t('company_form.name')} error={e.name?.message}>{(c) => <Input {...c} {...register('name')} />}</Field>
        <Field label={t('company_form.house_label')} error={e.houseLabel?.message}>{(c) => <Input {...c} {...register('houseLabel')} />}</Field>
      </div>
      {withVisibility ? (
        <div className="space-y-1">
          <span id={label} className="block text-sm">{t('wizard.visibility')}</span>
          <Controller control={control} name="visibility" render={({ field }) => (
            <Segmented aria-labelledby={label} aria-describedby={effect} aria-invalid={e.visibility ? true : undefined} value={field.value ?? ''} onValueChange={field.onChange}
              options={(['shared', 'private'] as const).map((v) => ({ value: v, label: t(`wizard.${v}`) }))} />
          )} />
          <p id={effect} className={e.visibility ? 'text-sm text-destructive' : 'text-sm text-muted-foreground'}>
            {e.visibility?.message ?? (visibility === 'shared' ? t('wizard.shared_effect') : visibility === 'private' ? t(asks ? 'sharing.private_ask_effect' : 'company_form.private_effect') : null)}
          </p>
        </div>
      ) : null}
      <Field label={t('company_form.note')} error={e.note?.message}>{(c) => <Textarea {...c} {...register('note')} />}</Field>
    </>
  );
}
