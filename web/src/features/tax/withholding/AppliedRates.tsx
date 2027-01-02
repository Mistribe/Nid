import { useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import type { TaxEstimate, WithholdingRateChange } from '@/api/tax';
import { presentConflict } from '@/components/form/fieldErrors';
import { RowActions } from '@/components/page/RowActions';
import { SectionCard } from '@/components/page/SectionCard';
import { Button } from '@/components/ui/button';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { percentText } from '../format';
import { eur } from '../ResultTable';
import { AppliedRateDialog } from './AppliedRateDialog';
import { MONTHS, monthText, ORIGINS, useSaveRates } from './rates';
import '@/locales/tax';

/** The rates really withheld in the year (a modulation, September's new rate), each from its month until the next one. */
export function AppliedRates({ estimate, scope }: { estimate: TaxEstimate; scope: 'me' | 'household' }) {
  const { t } = useTranslation();
  const [open, setOpen] = useState<WithholdingRateChange | 'new' | null>(null);
  const addRef = useRef<HTMLButtonElement>(null);
  const changes = estimate.appliedRates?.changes ?? [];
  const rental = changes.some((c) => c.rentalMonthly != null);
  const title = t('tax.applied.title', { year: estimate.year });
  const originText = (origin: string) => {
    const known = ORIGINS.find((o) => o === origin);
    return known ? t(`tax.applied.origins.${known}`) : origin;
  };
  const said = (message: string) => { toast.success(message); addRef.current?.focus(); };
  return (
    <SectionCard title={title} className="space-y-3"
      actions={changes.length < MONTHS.length ? <Button ref={addRef} variant="outline" size="sm" onClick={() => setOpen('new')}>{t('tax.applied.add')}</Button> : null}>
      {changes.length === 0 ? <p className="text-sm text-muted-foreground">{t('tax.applied.none')}</p> : (
        <>
          <Table aria-label={title}>
            <TableHeader>
              <TableRow>
                <TableHead>{t('tax.applied.since')}</TableHead>
                {estimate.adults.map((a) => <TableHead key={a.id} className="text-right">{a.displayName}</TableHead>)}
                {rental ? <TableHead className="text-right">{t('tax.applied.rental_column')}</TableHead> : null}
                <TableHead>{t('tax.applied.origin')}</TableHead>
                <TableHead className="w-0"><span className="sr-only">{t('tax.applied.actions')}</span></TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {changes.map((c) => (
                <TableRow key={c.fromMonth}>
                  <TableCell>{monthText(c.fromMonth)}</TableCell>
                  {estimate.adults.map((a) => (
                    <TableCell key={a.id} className="text-right tabular-nums">{c.rates[a.id] === undefined ? '—' : percentText(t, c.rates[a.id]!)}</TableCell>
                  ))}
                  {rental ? <TableCell className="text-right tabular-nums">{c.rentalMonthly == null ? '—' : eur(c.rentalMonthly)}</TableCell> : null}
                  <TableCell>{originText(c.origin)}</TableCell>
                  <TableCell><ChangeActions estimate={estimate} scope={scope} change={c} onEdit={() => setOpen(c)} onDeleted={said} /></TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
          <p className="text-sm text-muted-foreground">
            {changes[0]!.fromMonth > 1 ? `${t('tax.applied.before', { month: monthText(changes[0]!.fromMonth) })} ` : null}{t('tax.applied.spread')}
          </p>
        </>
      )}
      {estimate.appliedRates?.renewalDue ? <p className="text-sm text-status-warning-text">{t('tax.applied.renew', { next: estimate.year + 1 })}</p> : null}
      {open ? (
        <AppliedRateDialog estimate={estimate} scope={scope} change={open === 'new' ? undefined : open} onClose={() => setOpen(null)}
          onDone={(message) => { setOpen(null); said(message); }} />
      ) : null}
    </SectionCard>
  );
}

function ChangeActions({ estimate, scope, change, onEdit, onDeleted }: {
  estimate: TaxEstimate; scope: 'me' | 'household'; change: WithholdingRateChange; onEdit: () => void; onDeleted: (message: string) => void;
}) {
  const { t } = useTranslation();
  const save = useSaveRates(estimate, scope);
  const month = monthText(change.fromMonth);
  return (
    <RowActions menuId={`applied-rate-${change.fromMonth}`} menuLabel={t('tax.applied.row_menu', { month })}
      items={[{ label: t('tax.applied.edit'), onSelect: onEdit }]} confirmation={t('tax.applied.delete_confirm', { month })}
      remove={save} present={presentConflict} invalidate={save.refresh}
      onConfirm={() => save.send((estimate.appliedRates?.changes ?? []).filter((c) => c.fromMonth !== change.fromMonth), () => onDeleted(t('tax.applied.deleted')))} />
  );
}
