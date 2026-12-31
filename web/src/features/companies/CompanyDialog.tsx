import { useQueryClient } from '@tanstack/react-query';
import { Fragment, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { COMPANY, invalidateCompanies, type CompanyDetail } from '@/api/companies';
import type { Presentation } from '@/api/errors';
import { Reload } from '@/components/form/Reload';
import { FormDialog } from '@/components/FormDialog';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { presentRefusal } from '@/features/loans/refusal';
import '@/locales/companies';

export type CompanyFormProps = { company: CompanyDetail; titleId: string; done: (message?: string) => void; reload: () => Promise<void> };

/**
 * A form on the SCI as it was when the dialog opened: a refetch meanwhile must not turn the expected 409 into an overwrite.
 * « Recharger » reads it again and opens the form anew on its figures and version.
 */
export function CompanyDialog({ company, title, onClose, onDone, children }: {
  company: CompanyDetail; title: string; onClose: () => void; onDone: (message: string) => void; children: (props: CompanyFormProps) => ReactNode;
}) {
  const queryClient = useQueryClient();
  const [opened, setOpened] = useState({ company, generation: 0 });
  const reload = async () => {
    await invalidateCompanies(queryClient);
    const fresh = queryClient.getQueryData<CompanyDetail>(['get', COMPANY, { params: { path: { id: company.id } } }]) ?? company;
    setOpened((o) => ({ company: fresh, generation: o.generation + 1 }));
  };
  return (
    <FormDialog title={title} className="sm:max-w-2xl" onClose={onClose} onDone={onDone}>
      {({ titleId, done }) => <Fragment key={opened.generation}>{children({ company: opened.company, titleId, done, reload })}</Fragment>}
    </FormDialog>
  );
}

/** What no field owns, in French, with « Recharger » on a conflict. */
export function DialogProblem({ problem, error, reload }: { problem: Presentation | null; error: unknown; reload: () => Promise<void> }) {
  const { t } = useTranslation();
  if (!problem) return null;
  return <><ProblemMessage problem={presentRefusal(t, error)} />{problem.kind === 'conflict' ? <Reload onReload={reload} /> : null}</>;
}

export function DialogButtons({ pending, onCancel }: { pending: boolean; onCancel: () => void }) {
  const { t } = useTranslation();
  return (
    <div className="flex justify-end gap-2">
      <Button type="button" variant="outline" onClick={onCancel}>{t('common.cancel')}</Button>
      <Button type="submit" disabled={pending}>{t('company_form.save')}</Button>
    </div>
  );
}
