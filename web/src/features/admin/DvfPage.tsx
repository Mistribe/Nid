import { useQueryClient } from '@tanstack/react-query';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem, type Presentation } from '@/api/errors';
import { ConfirmAction } from '@/components/ConfirmAction';
import { formatLocalDate } from '@/components/LocalDate';
import { EmptyState } from '@/components/EmptyState';
import { ProblemMessage } from '@/components/ProblemMessage';
import { DetailTabs, useDetailTab } from '@/components/page/DetailTabs';
import { Pager, useListPage, useStepBack } from '@/components/page/Pager';
import { Section } from '@/components/page/Section';
import { SortableTable } from '@/components/page/SortableTable';
import { SwitchField } from '@/components/page/SwitchField';
import { Loading, SectionSkeleton, TableSkeleton } from '@/components/page/skeletons';
import { formatInstant } from '@/lib/format';
import { AdminFrame } from './AdminFrame';
import '@/locales/admin';

const HOUSEHOLD = '/api/v1/admin/household';
const DEPARTEMENTS = '/api/v1/realestate/dvf/departements';
const RUNS = '/api/v1/realestate/dvf/runs';

const STATUS = { running: 'admin.fx.status_running', succeeded: 'admin.fx.status_succeeded', failed: 'admin.fx.status_failed' } as const;

/** Administration › DVF: the switch that lets a property opt in to public sales data, a download now, the loaded départements and the journal. */
export function DvfPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const [problem, setProblem] = useState<Presentation | null>(null);
  const [tab, setTab] = useDetailTab(['departements', 'journal'] as const);
  const household = $api.useQuery('get', HOUSEHOLD);
  const sync = $api.useMutation('post', '/api/v1/realestate/dvf/sync', {
    onSuccess: () => {
      setProblem(null);
      toast.success(t('admin.dvf.sync_requested'));
      void queryClient.invalidateQueries({ queryKey: ['get', DEPARTEMENTS] });
      void queryClient.invalidateQueries({ queryKey: ['get', RUNS] });
    },
    onError: (error) => {
      // Not a failure to explain: the update the admin asked for is already under way.
      if (toProblem(error).code === 'realestate.dvf_sync_running') {
        setProblem(null);
        toast.info(t('admin.dvf.already_running'));
      } else setProblem(present(toProblem(error)));
    },
  });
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
        <ConfirmAction label={t('admin.dvf.sync')} confirmation={t('admin.dvf.sync_confirm')} disabled={!household.data.dvfEnabled} pending={sync.isPending}
          onConfirm={() => sync.mutate({})} />
      </section>

      <DetailTabs value={tab} onChange={setTab} tabs={[
        { id: 'departements', label: t('admin.dvf.tab_departements'), content: <DvfDepartements /> },
        { id: 'journal', label: t('admin.tab_journal'), content: <DvfRuns /> },
      ]} />
    </AdminFrame>
  );
}

/** The départements whose sales are stored. */
function DvfDepartements() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const list = $api.useQuery('get', DEPARTEMENTS);
  return (
    <Section title={t('admin.dvf.departements_title')}>
      {list.error ? <ProblemMessage problem={present(toProblem(list.error))} /> : null}
      {!list.error && !list.data ? <Loading label={t('admin.loading')}><TableSkeleton columns={4} /></Loading> : null}
      {list.data && list.data.items.length === 0 ? <EmptyState module="/admin" title={t('admin.dvf.no_departements')} body="" level={3} /> : null}
      {list.data && list.data.items.length > 0 ? (
        <SortableTable caption={t('admin.dvf.departements_title')} rows={list.data.items} rowKey={(d) => d.code}
          columns={[
            { id: 'code', header: t('admin.dvf.departement'), cell: (d) => d.code },
            { id: 'years', header: t('admin.dvf.years'), cell: (d) => d.years.join(', ') },
            { id: 'sales', header: t('admin.dvf.sales'), cell: (d) => <span className="tabular-nums">{d.sales}</span> },
            { id: 'newest', header: t('admin.dvf.newest'), cell: (d) => (d.newestSale ? formatLocalDate(d.newestSale) : null) },
          ]}
          mobile={(d) => (
            <>
              <p className="font-medium">{d.code} · {d.years.join(', ')}</p>
              <p className="text-sm text-muted-foreground">{d.sales}{d.newestSale ? ` · ${formatLocalDate(d.newestSale)}` : null}</p>
            </>
          )} />
      ) : null}
    </Section>
  );
}

/** The download journal, newest first, a page at a time. */
function DvfRuns() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const [page, toPage] = useListPage();
  const runs = $api.useQuery('get', RUNS, { params: { query: { page } } });
  useStepBack(page, runs.data, toPage);
  // The wire carries plain strings; an unknown value is shown as it came rather than hidden.
  const statusLabel = (status: string) => (status in STATUS ? t(STATUS[status as keyof typeof STATUS]) : status);
  return (
    <Section title={t('admin.dvf.runs_title')}>
      {runs.error ? <ProblemMessage problem={present(toProblem(runs.error))} /> : null}
      {!runs.error && (!runs.data || (runs.data.items.length === 0 && runs.data.total > 0)) ? <Loading label={t('admin.loading')}><TableSkeleton columns={6} /></Loading> : null}
      {runs.data && runs.data.total === 0 ? <EmptyState module="/admin" title={t('admin.dvf.no_runs')} body="" level={3} /> : null}
      {runs.data && runs.data.items.length > 0 ? (
        <>
          <SortableTable caption={t('admin.dvf.runs_title')} rows={runs.data.items} rowKey={(r) => r.id}
            columns={[
              { id: 'started', header: t('admin.dvf.started'), cell: (r) => formatInstant(r.startedAt) },
              { id: 'status', header: t('admin.dvf.status'), cell: (r) => statusLabel(r.status) },
              { id: 'located', header: t('admin.dvf.located'), cell: (r) => r.located },
              { id: 'files', header: t('admin.dvf.files'), cell: (r) => r.files },
              { id: 'sales', header: t('admin.dvf.sales'), cell: (r) => r.sales },
              { id: 'message', header: t('admin.dvf.message'), cell: (r) => r.message },
            ]}
            mobile={(r) => (
              <>
                <p className="font-medium">{formatInstant(r.startedAt)}</p>
                <p className="text-sm text-muted-foreground">{statusLabel(r.status)} · {r.located} · {r.files} · {r.sales}{r.message ? ` · ${r.message}` : ''}</p>
              </>
            )} />
          <Pager page={page} total={runs.data.total} onPage={toPage} />
        </>
      ) : null}
    </Section>
  );
}
