import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem, type Presentation } from '@/api/errors';
import { ProblemMessage } from '@/components/ProblemMessage';
import { SwitchField } from '@/components/page/SwitchField';
import { Loading, SectionSkeleton } from '@/components/page/skeletons';
import { AdminFrame } from './AdminFrame';
import '@/locales/admin';

const HOUSEHOLD = '/api/v1/admin/household';

/** Administration › DVF: the switch that lets a property opt in to public sales data, and what leaves the server when it does. */
export function DvfPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const [problem, setProblem] = useState<Presentation | null>(null);
  const household = $api.useQuery('get', HOUSEHOLD);
  const save = $api.useMutation('patch', HOUSEHOLD, {
    onSuccess: () => {
      setProblem(null);
      toast.success(t('admin.dvf.saved'));
      void queryClient.invalidateQueries({ queryKey: ['get', HOUSEHOLD] });
    },
    onError: (error) => {
      setProblem(present(toProblem(error)));
    },
  });
  const title = t('admin.dvf.title');
  if (household.error) return <AdminFrame title={title}><ProblemMessage problem={present(toProblem(household.error))} /></AdminFrame>;
  if (!household.data) return <AdminFrame title={title}><Loading label={t('admin.loading')}><SectionSkeleton /></Loading></AdminFrame>;

  return (
    <AdminFrame title={title}>
      {problem ? <ProblemMessage problem={problem} /> : null}
      <section className="space-y-3">
        <SwitchField label={t('admin.dvf.enabled')} checked={household.data.dvfEnabled} onCheckedChange={(dvfEnabled) => { save.mutate({ body: { dvfEnabled } }); }} />
        <p className="max-w-prose text-sm text-muted-foreground">{t('admin.dvf.hint')}</p>
        <p className="max-w-prose text-sm text-muted-foreground">{t('admin.dvf.preview')}</p>
      </section>
    </AdminFrame>
  );
}
