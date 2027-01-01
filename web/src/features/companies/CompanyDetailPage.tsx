import { useQueryClient } from '@tanstack/react-query';
import { useParams } from '@tanstack/react-router';
import { AlertTriangle } from 'lucide-react';
import { lazy, Suspense, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { COMPANY, COMPANY_ARCHIVE, COMPANY_UNARCHIVE, invalidateCompanies, type CompanyDetail } from '@/api/companies';
import { present, toProblem } from '@/api/errors';
import { AccessBadge } from '@/components/AccessBadge';
import { ErrorPage } from '@/components/ErrorPage';
import { formatLocalDate, LocalDate } from '@/components/LocalDate';
import { OwnerChips } from '@/components/OwnerChips';
import { ProblemMessage } from '@/components/ProblemMessage';
import { SharingBadges } from '@/components/ownership/SharingBadges';
import { SharingMenu } from '@/components/ownership/SharingMenu';
import { DetailTabs, useDetailTab } from '@/components/page/DetailTabs';
import { PageHeader } from '@/components/page/PageHeader';
import { PageSkeleton } from '@/components/page/skeletons';
import { SortableTable } from '@/components/page/SortableTable';
import { amountKey } from '@/components/page/sortKey';
import { StatLine } from '@/components/page/StatLine';
import { PageTrail } from '@/components/page/trail';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { toFieldAmount } from '@/lib/amount';
import { StatementsSection } from './StatementsSection';
import { euros, usePartnerName } from './names';
import '@/locales/companies';
import '@/locales/deletion';

const DeleteItemFlow = lazy(() => import('@/components/DeleteItemFlow'));
const StatementDialog = lazy(() => import('./StatementDialog').then((m) => ({ default: m.StatementDialog })));
const PartnersDialog = lazy(() => import('./PartnersDialog').then((m) => ({ default: m.PartnersDialog })));
const SettingsDialog = lazy(() => import('./SettingsDialog').then((m) => ({ default: m.SettingsDialog })));
const SuccessionTab = lazy(() => import('./SuccessionTab').then((m) => ({ default: m.SuccessionTab })));
const TABS = ['partners', 'history', 'succession'] as const;

/** SCI spec: the last statement's figures, what each partner's shares are worth, and the part counted in the household's net worth. */
export function CompanyDetailPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const { id } = useParams({ from: '/companies/$id' });
  const answer = $api.useQuery('get', COMPANY, { params: { path: { id } } });
  const [tab, setTab] = useDetailTab(TABS);
  const [dialog, setDialog] = useState<'update' | 'partners' | 'settings' | 'delete' | null>(null);
  const done = () => { void invalidateCompanies(queryClient); };
  const archive = $api.useMutation('post', COMPANY_ARCHIVE, { onSuccess: () => { done(); toast.success(t('companies.archived_done')); } });
  const unarchive = $api.useMutation('post', COMPANY_UNARCHIVE, { onSuccess: () => { done(); toast.success(t('companies.unarchived_done')); } });
  const crumbs = [{ label: t('nav.properties'), to: '/properties' as const }];

  if (answer.error) return <ErrorPage problem={present(toProblem(answer.error))} crumbs={crumbs} onRetry={() => void answer.refetch()} />;
  const company = answer.data;
  if (!company) return <article className="space-y-6"><PageTrail crumbs={crumbs} /><PageSkeleton label={t('companies.loading')} actions={2} stats={4} tabs={2} /></article>;

  const toggle = company.archived ? unarchive : archive;
  const close = (message?: string) => { setDialog(null); if (message) toast.success(message); };
  const actions = (
    <>
      {company.canWrite ? <Button type="button" onClick={() => setDialog('update')}>{t('companies.update')}</Button> : null}
      <SharingMenu item={id} onAnnounce={toast.success} shared={company.canWrite && company.visibility === 'shared'} label={t('page.more_actions')}
        trailing={company.canWrite ? [
          ...(company.canChangePartners ? [{ label: t('companies.edit_partners'), onSelect: () => setDialog('partners') }] : []),
          { label: t('companies.edit'), onSelect: () => setDialog('settings') },
          { label: t(company.archived ? 'companies.unarchive' : 'companies.archive'), onSelect: () => { if (!toggle.isPending) toggle.mutate({ params: { path: { id } } }); } },
          { label: t('deletion.menu'), destructive: true, onSelect: () => setDialog('delete') },
        ] : []} />
    </>
  );
  const { figures } = company;

  return (
    <article className="space-y-6">
      <PageHeader crumbs={crumbs} title={company.name} actions={actions}
        meta={(
          <>
            <AccessBadge access={company.visibility === 'private' ? 'private' : 'shared'} /><SharingBadges item={id} />
            {company.archived ? <Badge variant="secondary">{t('companies.archived')}</Badge> : null}
            <OwnerChips owners={company.owners} shares={false} />
          </>
        )}>
        <section aria-label={t('companies.figures')} className="space-y-2">
          <StatLine items={[
            { label: t('companies.house'), value: euros(figures.houseValue), hint: company.houseLabel },
            { label: t('companies.loan'), value: euros(figures.loanBalance), tip: t('companies.loan_tip') },
            { label: t('companies.owed'), value: euros(figures.owedTotal), tip: t('companies.owed_tip') },
            { label: t('companies.shares_value'), value: euros(figures.sharesValue), tip: t('companies.shares_tip'), hint: <>{t('companies.as_of')} <LocalDate value={figures.asOf} /></> },
          ]} />
        </section>
      </PageHeader>
      {company.canWrite ? null : <p>{t('companies.read_only')}</p>}
      <Warnings company={company} />
      {archive.error || unarchive.error ? <ProblemMessage problem={present(toProblem(archive.error ?? unarchive.error))} /> : null}
      {company.note ? <p>{company.note}</p> : null}
      <Suspense fallback={null}>
        {company.canWrite && dialog === 'delete' ? <DeleteItemFlow kind="realestate.delete_company" id={id} onClose={() => setDialog(null)} /> : null}
        {company.canWrite && dialog === 'update' ? <StatementDialog company={company} onClose={close} onDone={close} /> : null}
        {company.canChangePartners && dialog === 'partners' ? <PartnersDialog company={company} onClose={close} onDone={close} /> : null}
        {company.canWrite && dialog === 'settings' ? <SettingsDialog company={company} onClose={close} onDone={close} /> : null}
      </Suspense>
      <DetailTabs value={tab} onChange={setTab} tabs={[
        { id: 'partners', label: t('companies.tab_partners'), content: <PartnersTab company={company} /> },
        { id: 'history', label: t('companies.tab_history'), content: <StatementsSection company={company} /> },
        { id: 'succession', label: t('companies.tab_succession'), content: <Suspense fallback={null}><SuccessionTab company={company} /></Suspense> },
      ]} />
    </article>
  );
}

function Warnings({ company }: { company: CompanyDetail }) {
  const { t } = useTranslation();
  // A code the server added later is left out: it has no sentence here.
  const texts = company.warnings.flatMap((code) => code === 'company_negative' ? [t('companies.warning_negative')]
    : code === 'valuation_stale' ? [t('companies.warning_stale', { date: formatLocalDate(company.figures.asOf) })] : []);
  if (texts.length === 0) return null;
  return (
    <ul aria-label={t('companies.warnings')} className="space-y-1">
      {texts.map((text) => <li key={text} className="flex items-center gap-2"><AlertTriangle aria-hidden="true" className="size-4 shrink-0 text-status-warning" />{text}</li>)}
    </ul>
  );
}

function PartnersTab({ company }: { company: CompanyDetail }) {
  const { t } = useTranslation();
  const nameOf = usePartnerName();
  return (
    <>
      <SortableTable caption={t('companies.partners_table')} rows={company.partners} rowKey={(p) => p.id}
        columns={[
          { id: 'name', header: t('companies.col_partner'), cell: (p) => nameOf(p, true) },
          { id: 'shares', header: t('companies.col_shares'), align: 'end', sort: (p) => p.shares, cell: (p) => p.shares.toLocaleString('fr-FR') },
          { id: 'percent', header: t('companies.col_percent'), align: 'end', cell: (p) => t('companies.percent', { value: toFieldAmount(p.percent) }) },
          { id: 'value', header: t('companies.col_value'), align: 'end', sort: (p) => amountKey(p.sharesValue), cell: (p) => euros(p.sharesValue) },
          { id: 'owed', header: t('companies.col_owed'), align: 'end', sort: (p) => amountKey(p.owed), cell: (p) => euros(p.owed) },
          { id: 'total', header: t('companies.col_total'), align: 'end', sort: (p) => amountKey(p.total), cell: (p) => euros(p.total) },
        ]}
        mobile={(p) => (
          <div className="flex flex-wrap items-center justify-between gap-2">
            <span>{nameOf(p, true)}<span className="ml-2 text-sm text-muted-foreground">{t('companies.percent', { value: toFieldAmount(p.percent) })}</span></span>
            <span className="tabular-nums">{euros(p.total)}</span>
          </div>
        )} />
      <div className="space-y-1">
        <p className="font-medium">{t('companies.counted')} <span className="tabular-nums">{euros(company.figures.householdPart)}</span></p>
        <p className="text-sm text-muted-foreground">{t('companies.loan_note')}</p>
      </div>
    </>
  );
}
