import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { Archive } from 'lucide-react';
import { lazy, Suspense } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import type { LoansSearch } from '@/app/router';
import type { RootSearch } from '@/lib/search';
import { AccessBadge } from '@/components/AccessBadge';
import { EmptyState } from '@/components/EmptyState';
import { LocalDate } from '@/components/LocalDate';
import { OwnerChips } from '@/components/OwnerChips';
import { DetailTabs, useDetailTab } from '@/components/page/DetailTabs';
import { foldByOwners, type Folded } from '@/components/page/foldByOwners';
import { PageHeader } from '@/components/page/PageHeader';
import { SortableTable } from '@/components/page/SortableTable';
import { amountKey } from '@/components/page/sortKey';
import { SwitchField } from '@/components/page/SwitchField';
import { ProblemMessage } from '@/components/ProblemMessage';
import { buttonVariants } from '@/components/ui/button';
import { LOANS, OVERVIEW, type LoanList, type LoanSummary } from '@/api/loans';
import { ArchivedMark } from '@/components/archiving/Archived';
import { money, percent } from './format';
import '@/locales/loans';
import '@/locales/forms';
import { Loading, OverviewSkeleton, TableSkeleton } from '@/components/page/skeletons';

function useLoans(scope: 'me' | 'household', ended: boolean, enabled = true) {
  const { $api } = useApi();
  return $api.useQuery('get', LOANS, { params: { query: { scope, ...(ended ? { ended: true } : {}) } } }, { enabled });
}

const OverviewTab = lazy(() => import('./overview/OverviewTab').then((m) => ({ default: m.OverviewTab })));

const AnalysisTab = lazy(() => import('./overview/OverviewTab').then((m) => ({ default: m.AnalysisTab })));

const EarlyTab = lazy(() => import('./early/EarlyTab').then((m) => ({ default: m.EarlyTab })));

const WITH_EARLY = ['overview', 'analysis', 'list', 'early'] as const;
const WITHOUT_EARLY = ['overview', 'analysis', 'list'] as const;

/**
 * Loans dashboard §3.1 and §5.3: the overview opens first (the simple view, issue #20), then « Analyse » (the rest of it); the list keeps its switch of the ended loans under `?tab=list`;
 * « Rembourser plus tôt » (`?tab=early`) only while a loan is running. The overview's answer is shared with its tab.
 */
export function LoansPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const search: RootSearch = useSearch({ strict: false });
  const scope = search.scope === 'me' ? 'me' : 'household';
  const overview = $api.useQuery('get', OVERVIEW, { params: { query: { scope } } });
  const running = overview.data && overview.data.runningCount > 0 ? overview.data : null;
  const [tab, setTab] = useDetailTab<(typeof WITH_EARLY)[number]>(running ? WITH_EARLY : WITHOUT_EARLY);
  const fallback = <OverviewSkeleton label={t('page.loading')} />;
  return (
    <div className="space-y-4">
      <PageHeader title={t('loans.title')} actions={<Link to="/loans/new" className={buttonVariants()}>{t('loans.add')}</Link>} />
      <DetailTabs value={tab} onChange={setTab} tabs={[
        { id: 'overview', label: t('loans_overview.tab_overview'), content: <Suspense fallback={fallback}><OverviewTab scope={scope} /></Suspense> },
        { id: 'analysis', label: t('loans_overview.tab_analysis'), content: <Suspense fallback={fallback}><AnalysisTab scope={scope} /></Suspense> },
        { id: 'list', label: t('loans_overview.tab_list'), content: <ListTab scope={scope} /> },
        ...(running ? [{ id: 'early' as const, label: t('loans_early.tab'),
          content: <Suspense fallback={fallback}><EarlyTab scope={scope} overview={running} /></Suspense> }] : []),
      ]} />
    </div>
  );
}

/** The loans with their balance, next payment, rate and end (3B1 design §5), those of the same owners folded into one row (#800). */
function ListTab({ scope }: { scope: 'me' | 'household' }) {
  const { t } = useTranslation();
  const search: RootSearch & LoansSearch = useSearch({ strict: false });
  const navigate = useNavigate();
  const ended = search.ended === 1;
  const answer = useLoans(scope, ended);
  // An empty list without the ended loans asks once more with them (ended=true returns running and ended alike),
  // to tell « nothing yet » from « nothing running » (spec §5).
  const withEnded = useLoans(scope, true, !ended && answer.data?.items.length === 0);
  const flat = search.flat === 1;
  const set = (key: 'ended' | 'flat', on: boolean) =>
    void navigate({ to: '/loans', search: (prev: RootSearch & LoansSearch) => ({ ...prev, [key]: on ? (1 as const) : undefined }), replace: true, resetScroll: false });

  // One stable frame whatever the answer: the switch must survive the reload its own change causes (focus).
  return (
    <>
      <div className="flex flex-wrap gap-x-6 gap-y-2">
        <SwitchField label={t('loans.show_ended')} checked={ended} onCheckedChange={(on) => set('ended', on)} />
        <SwitchField label={t('lists.group_by_owner')} checked={!flat} onCheckedChange={(on) => set('flat', !on)} />
      </div>
      <Body answer={answer} withEnded={ended ? null : withEnded} flat={flat} />
    </>
  );
}

type Row = Folded<LoanSummary, LoanList['groups'][number]>;

function Body({ answer, withEnded, flat }: { answer: ReturnType<typeof useLoans>; withEnded: ReturnType<typeof useLoans> | null; flat: boolean }) {
  const { t } = useTranslation();
  if (answer.error) return <ProblemMessage problem={present(toProblem(answer.error))} />;

  const empty = answer.data?.items.length === 0;
  // The second request decides which empty state; a failure of it falls back to « nothing yet ».
  const deciding = empty && withEnded !== null && !withEnded.data && !withEnded.error;
  if (!answer.data || deciding)
    return (
      <Loading label={t('loans.loading')}><TableSkeleton columns={7} /></Loading>
    );

  if (empty && (withEnded?.data?.items.length ?? 0) > 0)
    return (
      <EmptyState module="/loans" title={t('loans.none_running_title')} body={t('loans.none_running_body')}
        action={<Link to="/loans" search={(prev: RootSearch & LoansSearch) => ({ ...prev, ended: 1 as const })} className={buttonVariants({ variant: 'outline' })}>{t('loans.see_ended')}</Link>} />
    );
  if (empty)
    return (
      <EmptyState module="/loans" title={t('loans.empty_title')} body={t('loans.empty_body')}
        action={<Link to="/loans/new" className={buttonVariants({ variant: 'outline' })}>{t('loans.add')}</Link>} />
    );

  const total = (m: { amount: string; currency: string } | null | undefined) => (m ? <span className="tabular-nums">{money(m.currency, m.amount)}</span> : <Dash />);
  const remaining = (r: Row) => (r.group ? total(r.group.remainingBalance) : <span className="tabular-nums">{money(r.currency, r.remainingBalance)}</span>);
  return (
    <SortableTable<Row> key={flat ? 'flat' : 'grouped'} caption={t('loans.list')} rows={flat ? answer.data.items : foldByOwners(answer.data.items, answer.data.groups)}
      rowKey={(r) => (r.parts ? `group:${r.id}` : r.id)}
      rowLink={(r) => ({ to: '/loans/$id', params: { id: r.id } })}
      subRows={(r) => r.parts} expandLabel={() => t('loans.expand_group')}
      rowClassName={(r) => (r.parts ? 'bg-muted/50' : undefined)}
      columns={[
        { id: 'name', header: t('lists.col.name'), sort: (r) => r.name, cell: (r) => <Name item={r} /> },
        { id: 'property', header: t('lists.col.property'), sort: (r) => r.propertyName ?? '', cell: (r) => r.parts ? null : r.propertyName ?? <Dash /> },
        { id: 'owner', header: t('lists.col.owner'), cell: (r) => <OwnerChips owners={r.owners} /> },
        { id: 'remaining', header: t('lists.col.remaining'), align: 'end', sort: (r) => amountKey(r.group ? r.group.remainingBalance?.amount : r.remainingBalance), cell: remaining },
        { id: 'next', header: t('lists.col.next_payment'), sort: (r) => r.nextPaymentOn ?? '',
          cell: (r) => r.group ? total(r.group.nextPaymentTotal) : r.nextPaymentOn && r.nextPaymentTotal
            ? <span className="inline-flex flex-col"><LocalDate value={r.nextPaymentOn} style="short" /><span className="text-xs text-muted-foreground tabular-nums">{money(r.currency, r.nextPaymentTotal)}</span></span>
            : <Dash /> },
        // An ended loan has no current rate (precision 9): the server still names its last one.
        { id: 'rate', header: t('lists.col.rate'), align: 'end', sort: (r) => amountKey(r.ended ? null : r.currentRate), cell: (r) => r.parts ? null : r.currentRate && !r.ended ? percent(t, r.currentRate) : <Dash /> },
        { id: 'end', header: t('lists.col.end'), sort: (r) => r.endDate ?? '', cell: (r) => r.parts ? null : r.endDate ? <LocalDate value={r.endDate} style="short" /> : <Dash /> },
      ]}
      mobile={(r) => (
        <div className="space-y-1">
          <div className="flex items-center justify-between gap-2"><Name item={r} /><OwnerChips owners={r.owners} /></div>
          <div className="flex flex-wrap items-center justify-between gap-2 text-sm">
            {remaining(r)}
            {!r.parts && r.nextPaymentOn ? <span className="text-muted-foreground"><LocalDate value={r.nextPaymentOn} style="short" /></span> : null}
          </div>
        </div>
      )} />
  );
}

function Dash() {
  const { t } = useTranslation();
  return <span aria-hidden="true">{t('investments.dash')}</span>;
}

function Name({ item }: { item: Row }) {
  const { t } = useTranslation();
  if (item.parts) return <span className="font-medium">{t('loans.group', { count: item.parts.length })}</span>;
  return (
    <span className="inline-flex flex-col gap-0.5">
      <span className="inline-flex flex-wrap items-center gap-2">
        <span className="font-medium">{item.name}</span>
        {item.archivedOn ? <ArchivedMark /> : item.ended ? <span className="inline-flex items-center gap-1 text-sm text-muted-foreground"><Archive aria-hidden="true" className="size-4" />{t('loans.ended_mark')}</span> : null}
        <AccessBadge access={item.visibility === 'private' ? 'private' : 'shared'} />
      </span>
      {item.lender ? <span className="text-sm text-muted-foreground">{item.lender}</span> : null}
    </span>
  );
}
