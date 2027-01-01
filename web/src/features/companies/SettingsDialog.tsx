import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { FormProvider, useForm } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { z } from 'zod';
import { useApi } from '@/api/ApiProvider';
import { COMPANY, invalidateCompanies, type CompanyDetail } from '@/api/companies';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { ownershipDefaults } from '@/components/ownership/ownership';
import { usePrivateRequest } from '@/components/ownership/privateRequest';
import { ITEM_SHARING } from '@/components/ownership/SharingBadges';
import { CompanyDialog, DialogButtons, DialogProblem, type CompanyFormProps } from './CompanyDialog';
import { CompanyFields, type CompanyFieldsValues } from './CompanyFields';
import { companyShape } from './companyForm';
import '@/locales/companies';

const PATHS = { name: 'name', houseLabel: 'houseLabel', note: 'note', visibility: 'visibility', partners: 'visibility' } as const;

export function SettingsDialog({ company, onClose, onDone }: { company: CompanyDetail; onClose: () => void; onDone: (message: string) => void }) {
  const { t } = useTranslation();
  return <CompanyDialog company={company} title={t('companies.edit')} onClose={onClose} onDone={onDone}>{(props) => <Form {...props} />}</CompanyDialog>;
}

function Form({ company, titleId, done, reload }: CompanyFormProps) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const form = useForm<CompanyFieldsValues>({
    resolver: zodResolver(z.object({ ...companyShape(t), visibility: z.enum(['shared', 'private']) })),
    defaultValues: { name: company.name, houseLabel: company.houseLabel, note: company.note ?? '', visibility: company.visibility === 'private' ? 'private' : 'shared' },
  });
  const errors = useSubmitErrors(form.setError, PATHS);
  const save = $api.useMutation('patch', COMPANY);
  const asking = usePrivateRequest(company.id, company.canChangePartners);

  const submit = form.handleSubmit((typed) => {
    errors.clear();
    // #384: « Privé » the other adult must agree to is sent to them as a request; the rest is saved as usual.
    const [{ visibility }, asks] = asking.split(company, { ...ownershipDefaults(company), visibility: typed.visibility });
    save.mutate(
      { params: { path: { id: company.id } }, body: {
        version: company.version, name: typed.name, houseLabel: typed.houseLabel, note: typed.note.trim() ? typed.note : null, ...(visibility !== company.visibility ? { visibility } : {}),
      } },
      {
        onSuccess: () => {
          void queryClient.invalidateQueries({ queryKey: ['get', ITEM_SHARING] });
          void invalidateCompanies(queryClient);
          asking.settle(asks, t('company_form.saved'), done, errors.onError);
        },
        onError: errors.onError,
      },
    );
  });

  return (
    <FormProvider {...form}>
      <form aria-labelledby={titleId} noValidate onSubmit={(ev) => { ev.stopPropagation(); void submit(ev); }} className="space-y-4">
        <DialogProblem problem={errors.problem} error={save.error} reload={reload} />
        <CompanyFields withVisibility={company.canChangePartners} asks={asking.canAsk} />
        <p role="status" className="text-sm text-status-warning-text">
          {company.visibility === 'private' && form.watch('visibility') === 'shared' ? t('company_form.family_shared') : null}
        </p>
        <DialogButtons pending={save.isPending} onCancel={() => done()} />
      </form>
    </FormProvider>
  );
}
