import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApi } from '@/api/ApiProvider';
import { COMPANY, invalidateCompanies, type CompanyDetail } from '@/api/companies';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { directionOf } from '@/lib/amount';
import { CompanyDialog, DialogButtons, DialogProblem, type CompanyFormProps } from './CompanyDialog';
import { checkPartners, partnerPath, partnerRows, partnersBody, partnersShape, type PartnersValues } from './companyForm';
import { usePartnerName } from './names';
import { PartnersFields } from './PartnersFields';
import '@/locales/companies';

/** The partners and their shares; the split applies to the whole history. */
export function PartnersDialog({ company, onClose, onDone }: { company: CompanyDetail; onClose: () => void; onDone: (message: string) => void }) {
  const { t } = useTranslation();
  return (
    <CompanyDialog company={company} title={t('companies.edit_partners')} onClose={onClose} onDone={onDone}>{(props) => <Form {...props} />}</CompanyDialog>
  );
}

function Form({ company, titleId, done, reload }: CompanyFormProps) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const nameOf = usePartnerName();
  const form = useForm<PartnersValues>({
    resolver: zodResolver(z.object(partnersShape).superRefine((v, ctx) => checkPartners(v, ctx, t))), defaultValues: { partners: partnerRows(company) },
  });
  const errors = useSubmitErrors(form.setError, partnerPath);
  const save = $api.useMutation('patch', COMPANY);
  const owes = (statement: CompanyDetail['statements'][number] | undefined, partner: string) =>
    statement?.owed.some((o) => o.partnerId === partner && directionOf(o.amount) !== 'flat') === true;
  const kept = new Set(form.watch('partners').map((p) => p.partnerId));
  const removed = company.partners.filter((p) => !kept.has(p.id));
  const losing = removed.filter((p) => company.statements.some((s) => owes(s, p.id)));
  const names = (partners: typeof removed) => new Intl.ListFormat('fr-FR').format(partners.map((p) => nameOf(p)));

  const submit = form.handleSubmit(({ partners }) => {
    errors.clear();
    save.mutate(
      { params: { path: { id: company.id } }, body: { version: company.version, name: company.name, houseLabel: company.houseLabel, note: company.note ?? null, partners: partnersBody(partners) } },
      { onSuccess: () => { void invalidateCompanies(queryClient); done(t('company_form.saved')); }, onError: errors.onError },
    );
  });

  return (
    <FormProvider {...form}>
      <form aria-labelledby={titleId} noValidate onSubmit={(ev) => { ev.stopPropagation(); void submit(ev); }} className="space-y-4">
        <DialogProblem problem={errors.problem} error={save.error} reload={reload} />
        <PartnersFields recorded={company.partners.map((p) => p.id)} blocked={(row) => (owes(company.statements[0], row.partnerId) ? t('company_form.still_owed') : undefined)} />
        <div role="status" className="space-y-1 text-sm text-status-warning-text">
          {losing.length > 0 ? <p>{t('company_form.sums_lost', { names: names(losing) })}</p> : null}
          {removed.length > 0 ? <p>{t('company_form.family_lost', { names: names(removed) })}</p> : null}
        </div>
        <DialogButtons pending={save.isPending} onCancel={() => done()} />
      </form>
    </FormProvider>
  );
}
