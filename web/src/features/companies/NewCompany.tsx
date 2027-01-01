import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate } from '@tanstack/react-router';
import { useState } from 'react';
import { FormProvider, useForm, type Path } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApi } from '@/api/ApiProvider';
import { COMPANIES, invalidateCompanies } from '@/api/companies';
import { useSession } from '@/app/Providers';
import { fieldErrorsOf } from '@/components/form/fieldErrors';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { FormPage } from '@/components/page/FormPage';
import { StepForm } from '@/components/page/StepForm';
import { ProblemMessage } from '@/components/ProblemMessage';
import { presentRefusal } from '@/features/loans/refusal';
import { CompanyFields, type CompanyFieldsValues } from './CompanyFields';
import { checkOwed, checkPartners, companyShape, newPartner, partnerPath, partnersBody, partnersShape, statementBody, statementPath, statementShape, statementValues, type StatementValues } from './companyForm';
import { PartnersFields } from './PartnersFields';
import { StatementFields } from './StatementFields';
import '@/locales/companies';
import '@/locales/loans';

type Values = CompanyFieldsValues & StatementValues;

const companyPath = (path: string): Path<Values> | undefined =>
  path === 'name' || path === 'houseLabel' || path === 'note' || path === 'visibility' ? path : partnerPath(path) ?? statementPath(path);
const STEPS = { company: ['name', 'houseLabel', 'note', 'visibility'], partners: ['partners'], statement: ['statement'] } as const;

/** SCI spec, « Creation »: the SCI and its house, the partners and their shares, the first statement; one request. */
export function NewCompany() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const { session } = useSession();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const form = useForm<Values>({
    resolver: zodResolver(z.object({
      ...companyShape(t), ...partnersShape, ...statementShape(t),
      // Not aborting: an aborting issue would skip the refinement below and hide its checks until a second submit.
      visibility: z.custom<'shared' | 'private'>((x) => x === 'shared' || x === 'private', { error: t('loan_form.visibility_required'), abort: false }),
    }).superRefine((v, ctx) => {
      checkPartners(v, ctx, t);
      checkOwed(v, ctx, t);
      if (v.visibility === 'private' && v.partners.filter((p) => p.kind === 'person').length > 1)
        ctx.addIssue({ code: 'custom', path: ['partners'], message: t('company_form.private_partners') });
    })),
    // `visibility` is left out on purpose: neither answer is checked until the person picks one.
    defaultValues: { name: '', houseLabel: '', note: '', partners: [newPartner(session.person.id)], statement: statementValues(undefined, false) },
  });
  const [reveal, setReveal] = useState<{ step: string } | null>(null);
  const errors = useSubmitErrors(form.setError, companyPath);
  const create = $api.useMutation('post', COMPANIES, {
    onSuccess: ({ id }) => { void invalidateCompanies(queryClient); void navigate({ to: '/companies/$id', params: { id } }); },
    onError: (error) => {
      errors.onError(error);
      // The refusal lands on the last step: go back to the first step that holds a field it names.
      const roots = fieldErrorsOf(error).map((f) => companyPath(f.path)?.split('.')[0]);
      const step = (Object.keys(STEPS) as (keyof typeof STEPS)[]).find((id) => roots.some((r) => (STEPS[id] as readonly (string | undefined)[]).includes(r)));
      setReveal(step ? { step } : null);
    },
  });

  return (
    <FormPage crumbs={[{ label: t('nav.properties'), to: '/properties' }]} title={t('company_form.title')}>
      {errors.problem ? <ProblemMessage problem={presentRefusal(t, create.error)} /> : null}
      <FormProvider {...form}>
        <StepForm trigger={(fields) => form.trigger(fields as Path<Values>[])} pending={create.isPending} reveal={reveal} submitLabel={t('company_form.submit')}
          onSubmit={() => void form.handleSubmit((v) => {
            errors.clear();
            create.mutate({ body: {
              name: v.name, houseLabel: v.houseLabel, ...(v.note.trim() ? { note: v.note } : {}), visibility: v.visibility, partners: partnersBody(v.partners), statement: statementBody(v),
            } });
          })()}
          steps={[
            { id: 'company', title: t('company_form.step_company'), fields: [...STEPS.company],
              content: <><p className="rounded-lg border bg-muted/40 px-3 py-2 text-sm">{t('company_form.twice')}</p><CompanyFields withVisibility /></> },
            { id: 'partners', title: t('company_form.step_partners'), fields: [...STEPS.partners],
              content: <><p className="text-sm text-muted-foreground">{t('company_form.partners_hint')}</p><PartnersFields /></> },
            { id: 'statement', title: t('company_form.step_statement'), fields: [...STEPS.statement], content: <StatementFields /> },
          ]} />
      </FormProvider>
    </FormPage>
  );
}
