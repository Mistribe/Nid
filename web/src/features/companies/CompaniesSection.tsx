import { Link } from '@tanstack/react-router';
import { Clock } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { COMPANIES, type CompanySummary } from '@/api/companies';
import { present, toProblem } from '@/api/errors';
import { AccessBadge } from '@/components/AccessBadge';
import { LocalDate } from '@/components/LocalDate';
import { OwnerChips } from '@/components/OwnerChips';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Section } from '@/components/page/Section';
import { Loading, TableSkeleton } from '@/components/page/skeletons';
import { SortableTable } from '@/components/page/SortableTable';
import { amountKey } from '@/components/page/sortKey';
import { Badge } from '@/components/ui/badge';
import { buttonVariants } from '@/components/ui/button';
import { euros } from './names';
import '@/locales/companies';
import '@/locales/forms';

/** SCI spec: under the properties, each SCI with the household's part; one line and the way to add one when there is none. */
export function CompaniesSection({ scope }: { scope: 'me' | 'household' }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const answer = $api.useQuery('get', COMPANIES, { params: { query: { scope } } });
  return (
    <Section title={t('companies.section')} actions={<Link to="/companies/new" className={buttonVariants({ variant: 'outline', size: 'sm' })}>{t('companies.add')}</Link>}>
      {answer.error ? <ProblemMessage problem={present(toProblem(answer.error))} />
        : !answer.data ? <Loading label={t('companies.loading_list')}><TableSkeleton columns={4} /></Loading>
        : answer.data.companies.length === 0 ? <p className="text-sm text-muted-foreground">{t('companies.none')}</p>
        : <List rows={answer.data.companies} />}
    </Section>
  );
}

function List({ rows }: { rows: CompanySummary[] }) {
  const { t } = useTranslation();
  const name = (r: CompanySummary) => (
    <span className="inline-flex flex-wrap items-center gap-2">
      <span className="font-medium">{r.name}</span><AccessBadge access={r.visibility === 'private' ? 'private' : 'shared'} />
      {r.archived ? <Badge variant="secondary">{t('companies.archived')}</Badge> : null}
    </span>
  );
  const part = (r: CompanySummary) => <span className="tabular-nums">{euros(r.householdPart)}</span>;
  const asOf = (r: CompanySummary) => (
    <span className="inline-flex flex-wrap items-center gap-1">
      {r.stale ? <span className="inline-flex items-center gap-1 text-muted-foreground"><Clock aria-hidden="true" className="size-3.5" />{t('companies.stale')}<span aria-hidden="true">{t('lists.sep')}</span></span> : null}
      <LocalDate value={r.asOf} />
    </span>
  );
  return (
    <SortableTable caption={t('companies.list')} rows={rows} rowKey={(r) => r.id} rowLink={(r) => ({ to: '/companies/$id', params: { id: r.id } })}
      columns={[
        { id: 'name', header: t('lists.col.name'), sort: (r) => r.name, cell: name },
        { id: 'owner', header: t('lists.col.owner'), cell: (r) => <OwnerChips owners={r.owners} shares={false} /> },
        { id: 'part', header: t('companies.col_household'), align: 'end', sort: (r) => amountKey(r.householdPart), cell: part },
        { id: 'asOf', header: t('companies.col_as_of'), sort: (r) => r.asOf, cell: asOf },
      ]}
      mobile={(r) => (
        <div className="space-y-1">
          <div className="flex items-center justify-between gap-2">{name(r)}<OwnerChips owners={r.owners} shares={false} /></div>
          <div className="flex flex-wrap items-center justify-between gap-2 text-sm">{part(r)}<span className="text-muted-foreground">{asOf(r)}</span></div>
        </div>
      )} />
  );
}
