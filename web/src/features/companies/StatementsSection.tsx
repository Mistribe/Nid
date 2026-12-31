import { useQueryClient } from '@tanstack/react-query';
import { lazy, Suspense, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { COMPANY_STATEMENT, invalidateCompanies, type CompanyDetail, type CompanyStatement } from '@/api/companies';
import { formatLocalDate, LocalDate } from '@/components/LocalDate';
import { RowActions } from '@/components/page/RowActions';
import { RowMenu } from '@/components/page/RowMenu';
import { Section } from '@/components/page/Section';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { presentRefusal } from '@/features/loans/refusal';
import { euros, usePartnerName } from './names';
import '@/locales/companies';

const StatementDialog = lazy(() => import('./StatementDialog').then((m) => ({ default: m.StatementDialog })));

/** The statements, newest first as the server lists them: each is corrected in the dialog that adds one; the only one stays. */
export function StatementsSection({ company }: { company: CompanyDetail }) {
  const { t } = useTranslation();
  const nameOf = usePartnerName();
  const headingRef = useRef<HTMLHeadingElement>(null);
  const [editing, setEditing] = useState<CompanyStatement | null>(null);
  const focus = () => headingRef.current?.focus();
  const owedTo = (statement: CompanyStatement) => company.partners.flatMap((p) => {
    const line = statement.owed.find((o) => o.partnerId === p.id);
    return line ? [{ id: p.id, text: t('companies.owed_line', { name: nameOf(p), amount: euros(line.amount) }) }] : [];
  });
  return (
    <Section title={t('companies.tab_history')} headingRef={headingRef}>
      <Table aria-label={t('companies.history_table')}>
        <TableHeader>
          <TableRow>
            <TableHead>{t('companies.col_date')}</TableHead>
            <TableHead className="text-right">{t('companies.house')}</TableHead>
            <TableHead className="text-right">{t('companies.loan')}</TableHead>
            <TableHead>{t('companies.owed')}</TableHead>
            <TableHead>{t('companies.col_note')}</TableHead>
            {company.canWrite ? <TableHead className="w-0"><span className="sr-only">{t('companies.col_actions')}</span></TableHead> : null}
          </TableRow>
        </TableHeader>
        <TableBody>
          {company.statements.map((s) => (
            <TableRow key={s.id}>
              <TableCell><LocalDate value={s.asOf} /></TableCell>
              <TableCell className="text-right tabular-nums">{euros(s.houseValue)}</TableCell>
              <TableCell className="text-right tabular-nums">{euros(s.loanBalance)}</TableCell>
              <TableCell>{owedTo(s).map((line) => <span key={line.id} className="block">{line.text}</span>)}</TableCell>
              <TableCell className="whitespace-normal">{s.note}</TableCell>
              {company.canWrite ? (
                <TableCell><Actions company={company} statement={s} onEdit={() => setEditing(s)} onDeleted={(m) => { toast.success(m); focus(); }} onReloaded={focus} /></TableCell>
              ) : null}
            </TableRow>
          ))}
        </TableBody>
      </Table>
      {editing ? (
        <Suspense fallback={null}>
          <StatementDialog company={company} editing={editing} onClose={() => setEditing(null)} onDone={(m) => { setEditing(null); toast.success(m); focus(); }} />
        </Suspense>
      ) : null}
    </Section>
  );
}

function Actions({ company, statement, onEdit, onDeleted, onReloaded }: {
  company: CompanyDetail; statement: CompanyStatement; onEdit: () => void; onDeleted: (message: string) => void; onReloaded: () => void;
}) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const remove = $api.useMutation('delete', COMPANY_STATEMENT, {
    onSuccess: () => { void invalidateCompanies(queryClient); onDeleted(t('companies.statement_deleted')); },
  });
  const label = t('companies.row_menu', { date: formatLocalDate(statement.asOf) });
  const items = [{ label: t('companies.row_edit'), onSelect: onEdit }];
  if (company.statements.length === 1) return <RowMenu label={label} items={items} />;
  return (
    <RowActions menuId={`company-statement-${statement.id}`} menuLabel={label} items={items} confirmation={t('companies.delete_confirm')}
      remove={remove} present={presentRefusal} invalidate={invalidateCompanies} onReloaded={onReloaded}
      onConfirm={() => remove.mutate({ params: { path: { id: company.id, statementId: statement.id }, query: { version: company.version } } })} />
  );
}
