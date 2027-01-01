import { useQueryClient } from '@tanstack/react-query';
import { zodResolver } from '@hookform/resolvers/zod';
import { Controller, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApi } from '@/api/ApiProvider';
import { DateField } from '@/components/form/DateField';
import { Field } from '@/components/form/Field';
import { pastDate } from '@/components/form/pastDate';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { FormDialog } from '@/components/FormDialog';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { presentConflict } from '@/components/form/fieldErrors';
import { todayIso } from '@/lib/today';
import { invalidateArchived, LOAN_ARCHIVE, PROPERTY_ARCHIVE } from './Archived';
import '@/locales/archiving';

type Item = { kind: 'property' | 'loan'; id: string; name: string; /** The running loans financing a property, ticked at first. */ loans?: { id: string; name: string }[] };
type Values = { on: string; loans: string[] };

/** Archives a property, with the loans left ticked, or a loan: the first day it no longer counts is asked, today by default. */
export function ArchiveDialog({ item, onClose, onDone }: { item: Item; onClose: () => void; onDone: (message: string) => void }) {
  const { t } = useTranslation();
  return (
    <FormDialog title={t('archiving.title', { name: item.name })} onClose={onClose} onDone={onDone}>
      {({ titleId, done }) => <Form item={item} titleId={titleId} done={done} />}
    </FormDialog>
  );
}

function Form({ item, titleId, done }: { item: Item; titleId: string; done: (message?: string) => void }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const linked = item.loans ?? [];
  const form = useForm<Values>({
    resolver: zodResolver(z.object({ on: pastDate(t), loans: z.array(z.string()) })),
    defaultValues: { on: todayIso(), loans: linked.map((l) => l.id) },
  });
  // `loans[i]` is the i-th loan sent: its refusal names it under the list.
  const errors = useSubmitErrors<Values>(form.setError, (path) => (path === 'on' ? 'on' : path.startsWith('loans') ? 'loans' : undefined), (field) => {
    const index = /^loans\[(\d+)\]$/.exec(field.path)?.[1];
    if (index === undefined) return undefined;
    const id = form.getValues('loans')[Number(index)];
    return t('archiving.loan_refused', {
      name: linked.find((l) => l.id === id)?.name ?? '',
      reason: t(field.code === 'realestate.archive_too_early' ? 'archiving.loan_too_early' : 'archiving.loan_not_writable'),
    });
  });
  const property = $api.useMutation('post', PROPERTY_ARCHIVE);
  const loan = $api.useMutation('post', LOAN_ARCHIVE);
  const active = item.kind === 'loan' ? loan : property;

  const submit = form.handleSubmit(({ on, loans }) => {
    errors.clear();
    const params = { path: { id: item.id } };
    const outcome = {
      onSuccess: () => { void invalidateArchived(queryClient); done(t(item.kind === 'loan' ? 'archiving.done_loan' : 'archiving.done')); },
      onError: errors.onError,
    };
    if (item.kind === 'loan') loan.mutate({ params, body: { on } }, outcome);
    else property.mutate({ params, body: { on, loans } }, outcome);
  });
  const { errors: shown } = form.formState;

  return (
    <form aria-labelledby={titleId} noValidate onSubmit={(ev) => { ev.stopPropagation(); void submit(ev); }} className="space-y-4">
      {errors.problem ? <ProblemMessage problem={presentConflict(t, active.error)} /> : null}
      <p className="text-sm text-muted-foreground">{t('archiving.explain')}</p>
      <Controller control={form.control} name="on" render={({ field }) => (
        <Field label={t('archiving.on')} hint={t('archiving.on_hint')} error={shown.on?.message}>
          {(c) => <DateField {...c} value={field.value} onChange={field.onChange} max={todayIso()} />}
        </Field>
      )} />
      {linked.length > 0 ? (
        <Controller control={form.control} name="loans" render={({ field }) => (
          <fieldset className="space-y-2">
            <legend className="text-sm">{t('archiving.loans')}</legend>
            {linked.map((l) => (
              <label key={l.id} className="flex items-center gap-2 text-sm">
                <Checkbox checked={field.value.includes(l.id)}
                  onCheckedChange={(on) => field.onChange(linked.map((x) => x.id).filter((id) => (id === l.id ? on === true : field.value.includes(id))))} />
                {l.name}
              </label>
            ))}
            <p className="text-sm text-muted-foreground">{t('archiving.loans_hint')}</p>
            {shown.loans?.message ? <p role="alert" className="text-sm text-destructive">{shown.loans.message}</p> : null}
          </fieldset>
        )} />
      ) : null}
      <div className="flex justify-end gap-2">
        <Button type="button" variant="outline" onClick={() => done()}>{t('common.cancel')}</Button>
        <Button type="submit" disabled={active.isPending}>{t('archiving.confirm')}</Button>
      </div>
    </form>
  );
}
