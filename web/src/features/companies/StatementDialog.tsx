import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApi } from '@/api/ApiProvider';
import { COMPANY_STATEMENT, COMPANY_STATEMENTS, invalidateCompanies, type CompanyDetail, type CompanyStatement } from '@/api/companies';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { CompanyDialog, DialogButtons, DialogProblem, type CompanyFormProps } from './CompanyDialog';
import { checkOwed, partnerRows, partnersShape, statementBody, statementPath, statementShape, statementValues, type StatementValues } from './companyForm';
import { StatementFields } from './StatementFields';
import '@/locales/companies';

/** « Mettre à jour » (a new statement, from the last one's figures, on today's date) or the correction of one. */
export function StatementDialog({ company, editing, onClose, onDone }: {
  company: CompanyDetail; editing?: CompanyStatement; onClose: () => void; onDone: (message: string) => void;
}) {
  const { t } = useTranslation();
  return (
    <CompanyDialog company={company} title={t(editing ? 'company_form.edit_statement' : 'company_form.update_title')} onClose={onClose} onDone={onDone}>
      {(props) => <Form {...props} editing={editing?.id} />}
    </CompanyDialog>
  );
}

function Form({ company, editing, titleId, done, reload }: CompanyFormProps & { editing?: string }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const from = editing ? company.statements.find((s) => s.id === editing) : company.statements[0];
  const form = useForm<StatementValues>({
    resolver: zodResolver(z.object({ ...partnersShape, ...statementShape(t) }).superRefine((v, ctx) => checkOwed(v, ctx, t))),
    defaultValues: { partners: partnerRows(company), statement: statementValues(from, editing !== undefined) },
  });
  const errors = useSubmitErrors(form.setError, statementPath);
  const add = $api.useMutation('post', COMPANY_STATEMENTS);
  const correct = $api.useMutation('put', COMPANY_STATEMENT);
  const outcome = { onSuccess: () => { void invalidateCompanies(queryClient); done(t('company_form.statement_saved')); }, onError: errors.onError };

  const submit = form.handleSubmit((values) => {
    errors.clear();
    const body = { ...statementBody(values), version: company.version };
    if (editing) correct.mutate({ params: { path: { id: company.id, statementId: editing } }, body }, outcome);
    else add.mutate({ params: { path: { id: company.id } }, body }, outcome);
  });

  return (
    <FormProvider {...form}>
      <form aria-labelledby={titleId} noValidate onSubmit={(ev) => { ev.stopPropagation(); void submit(ev); }} className="space-y-4">
        <DialogProblem problem={errors.problem} error={add.error ?? correct.error} reload={reload} />
        <StatementFields />
        <DialogButtons pending={add.isPending || correct.isPending} onCancel={() => done()} />
      </form>
    </FormProvider>
  );
}
