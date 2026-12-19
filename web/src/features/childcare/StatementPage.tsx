import { useQueryClient } from '@tanstack/react-query';
import { CheckIcon, ChevronLeftIcon, ChevronRightIcon } from 'lucide-react';
import { Link, useParams } from '@tanstack/react-router';
import { Fragment, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { elision } from '@/lib/elision';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { ConfirmAction } from '@/components/ConfirmAction';
import { Field } from '@/components/form/Field';
import { formatCurrency, Money } from '@/components/Money';
import { PageHeader } from '@/components/page/PageHeader';
import { PageTrail, type Crumb } from '@/components/page/trail';
import { Section } from '@/components/page/Section';
import { StatLine } from '@/components/page/StatLine';
import { ErrorPage } from '@/components/ErrorPage';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Switch } from '@/components/ui/switch';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import {
  ARRANGEMENT, dayBody, type ChildcareDetail, useDiscardStatement, useReopenStatement, useSaveStatement, useStatement, useStatements, useValidateStatement, type Statement, type StatementDay,
  type StatementDayBody,
} from './api';
import { DayDialog } from './DayDialog';
import { BelowMinimums } from './BelowMinimums';
import { Declaration, type DeclarationEntry } from './Declaration';
import { MonthSummaryDialog, type MonthSummary } from './MonthSummaryDialog';
import { dayTitle, frenchNumber, monthTitle, problemText, reasonLabel, stateLabel, statementError } from './statementText';
import '@/locales/childcare';
import { PageSkeleton } from '@/components/page/skeletons';

/** An amount typed the French way, sent as the decimal string the server reads; `null` when it is not one. */
const amountBody = (text: string): string | null => {
  const value = text.trim().replace(/\s/g, '').replace(',', '.');
  return /^\d+(\.\d{1,2})?$/.test(value) ? value : null;
};

const COUNTS = ['normalHours', 'activityDays', 'paidLeaveDays'] as const;
const AMOUNTS = ['complementaryHours', 'overtimeHours', 'netPay', 'upkeep', 'meals'] as const;
type Entered = Record<(typeof COUNTS)[number] | (typeof AMOUNTS)[number], string>;

const WEEKEND_KEY = 'nid.childcare.weekend';
const weekday = (date: string) => new Date(`${date}T00:00:00Z`).getUTCDay();
/** The Monday of the day's week, ISO. */
const mondayOf = (date: string) => {
  const d = new Date(`${date}T00:00:00Z`);
  d.setUTCDate(d.getUTCDate() - ((d.getUTCDay() + 6) % 7));
  return d.toISOString().slice(0, 10);
};
const weekTitle = (monday: string) =>
  new Intl.DateTimeFormat('fr-FR', { day: 'numeric', month: 'long', timeZone: 'UTC' }).format(new Date(`${monday}T00:00:00Z`));

const countBody = (text: string): number | null => (/^\d+$/.test(text.trim()) ? Number(text.trim()) : null);
const optional = <T,>(text: string, parse: (text: string) => T | null) => (text.trim() === '' ? null : parse(text));

/** Spec §5 « Relevé du mois »: the days from the template, their deviations, the month's figures and the Pajemploi declaration. */
export function StatementPage() {
  const { t } = useTranslation();
  const { id, month } = useParams({ from: '/childcare/$id/statements/$month' });
  const { $api } = useApi();
  const answer = useStatement(id, month);
  // Before the month is read, the arrangement is named from the cache when already read (no request), else generically.
  const name = useQueryClient().getQueryData<ChildcareDetail>($api.queryOptions('get', ARRANGEMENT, { params: { path: { id } } }).queryKey)?.summary.name;
  const crumbs: Crumb[] = [{ label: t('childcare_list.title'), to: '/childcare' }, { label: name ?? t('childcare_list.item_fallback'), to: '/childcare/$id', params: { id } }];
  if (answer.error) return <ErrorPage problem={present(toProblem(answer.error))} crumbs={crumbs} onRetry={() => void answer.refetch()} />;
  if (!answer.data) return <><PageTrail crumbs={crumbs} /><PageSkeleton label={t('childcare_statement.loading')} actions={2} stats={4} /></>;
  return <Month key={`${month}:${answer.data.version}:${answer.data.state}`} id={id} month={month} view={answer.data} />;
}

function Month({ id, month, view }: { id: string; month: string; view: Statement }) {
  const { t } = useTranslation();
  const save = useSaveStatement();
  const validate = useValidateStatement();
  const reopen = useReopenStatement();
  const discard = useDiscardStatement();
  const [editing, setEditing] = useState<number | null>(null);
  const [mileage, setMileage] = useState(frenchNumber(view.mileage));
  const [cmg, setCmg] = useState(view.cmg == null ? '' : frenchNumber(view.cmg));
  const [contributions, setContributions] = useState(view.contributions == null ? '' : frenchNumber(view.contributions));
  const [exemption, setExemption] = useState(view.exemption == null ? '' : frenchNumber(view.exemption));
  const [entered, setEntered] = useState<Entered>(() => {
    const d = view.declared;
    return {
      normalHours: String(d?.normalHours ?? ''), activityDays: String(d?.activityDays ?? ''), paidLeaveDays: String(d?.paidLeaveDays ?? ''),
      complementaryHours: frenchNumber(d?.complementaryHours ?? ''), overtimeHours: frenchNumber(d?.overtimeHours ?? ''),
      netPay: frenchNumber(d?.netPay ?? ''), upkeep: frenchNumber(d?.upkeep ?? ''), meals: frenchNumber(d?.meals ?? ''),
    };
  });
  const [summarising, setSummarising] = useState(false);
  const [weekend, setWeekend] = useState(() => localStorage.getItem(WEEKEND_KEY) !== 'hidden');
  const [error, setError] = useState('');
  const path = { params: { path: { id, month } } };
  const editable = view.canWrite && view.state !== 'validated';
  const failed = (e: unknown) => setError(statementError(t, e));

  /** `lenient`: a confirm click, which saves the stored costs when one typed is not an amount rather than fail on it. */
  const send = (days: StatementDayBody[], then?: () => void, summary?: MonthSummary, lenient = false) => {
    const m = amountBody(mileage);
    const c = optional(cmg, amountBody);
    const k = optional(contributions, amountBody);
    const x = optional(exemption, amountBody);
    const wellFormed = COUNTS.every((k) => entered[k].trim() === '' || countBody(entered[k]) !== null)
      && AMOUNTS.every((k) => entered[k].trim() === '' || amountBody(entered[k]) !== null);
    if (m === null || (cmg.trim() !== '' && c === null) || (contributions.trim() !== '' && k === null) || (exemption.trim() !== '' && x === null) || !wellFormed) {
      if (!lenient) { setError(t('childcare_statement.error.amount_format')); return; }
      setError('');
      save.mutate({ ...path, body: { days, mileage: view.mileage, cmg: view.cmg, contributions: view.contributions ?? null, exemption: view.exemption ?? null,
        version: view.version, declared: view.declared ?? null } }, { onSuccess: () => { toast.success(t('childcare_statement.saved')); then?.(); }, onError: failed });
      return;
    }
    const declared = {
      normalHours: optional(entered.normalHours, countBody), activityDays: optional(entered.activityDays, countBody), paidLeaveDays: optional(entered.paidLeaveDays, countBody),
      complementaryHours: optional(entered.complementaryHours, amountBody), overtimeHours: optional(entered.overtimeHours, amountBody),
      netPay: optional(entered.netPay, amountBody), upkeep: optional(entered.upkeep, amountBody), meals: optional(entered.meals, amountBody),
    };
    setError('');
    save.mutate({ ...path, body: { days, mileage: m, cmg: c, contributions: k, exemption: x, version: view.version, declared, summary } },
      { onSuccess: () => { toast.success(t('childcare_statement.saved')); then?.(); }, onError: failed });
  };
  const days = view.days.map(dayBody);
  // A day gone by, planned or worked, not yet confirmed; the server's today, not the browser's.
  const confirmable = (d: StatementDay) => editable && view.today != null && d.date <= view.today && (d.planned || d.present) && !d.confirmed;
  const confirmWhere = (pick: (d: StatementDay, i: number) => boolean) => send(days.map((d, i) => (pick(view.days[i]!, i) ? { ...d, confirmed: true } : d)), undefined, undefined, true);
  const confirmedItem = view.careDays > 0
    ? [{ label: t('childcare_statement.confirmed_days'), value: t('childcare_statement.confirmed_count', { confirmed: view.confirmedDays, care: view.careDays }) }]
    : [];
  const showWeekend = (value: boolean) => { setWeekend(value); if (value) localStorage.removeItem(WEEKEND_KEY); else localStorage.setItem(WEEKEND_KEY, 'hidden'); };
  const unconfirmed = view.careDays - view.confirmedDays;
  const problemsOf = (i: number) => view.problems.filter((p) => p.field.startsWith(`days[${i}]`));
  // A hidden weekend never hides a day that is planned, worked, changed or carries a problem.
  const shown = view.days.map((d, i) => ({ d, i }))
    .filter(({ d, i }) => weekend || d.planned || d.present || d.changed || problemsOf(i).length > 0 || (weekday(d.date) !== 0 && weekday(d.date) !== 6));

  const entry: DeclarationEntry | null = editable ? {
    values: { ...entered, mileage }, pending: save.isPending, onSave: () => send(days),
    onChange: (key, value) => { if (key === 'mileage') setMileage(value); else setEntered((e) => ({ ...e, [key]: value })); },
  } : null;

  const actions = !view.canWrite ? null : (
    <>
      {view.state === 'validated' ? (
        view.canReopen ? (
          <Button type="button" variant="outline" disabled={reopen.isPending}
            onClick={() => reopen.mutate(path, { onSuccess: () => toast.success(t('childcare_statement.reopened')), onError: failed })}>
            {t('childcare_statement.reopen')}
          </Button>
        ) : null
      ) : (
        <>
          {view.state === 'draft' ? (
            <ConfirmAction label={t('childcare_statement.discard')} confirmation={t('childcare_statement.discard_confirm')} pending={discard.isPending}
              onConfirm={() => discard.mutate(path, { onSuccess: () => toast.success(t('childcare_statement.discarded')), onError: failed })} />
          ) : null}
          <ConfirmAction label={t('childcare_statement.validate')}
            confirmation={[t('childcare_statement.validate_confirm', { month: monthTitle(month), context: elision(monthTitle(month)) }),
              unconfirmed > 0 ? t('childcare_statement.unconfirmed_left', { count: unconfirmed }) : ''].filter(Boolean).join(' ')}
            disabled={view.figures == null || view.cmg == null} pending={validate.isPending}
            onConfirm={() => validate.mutate({ ...path, body: { version: view.version } },
              { onSuccess: () => toast.success(t('childcare_statement.validated')), onError: failed })} />
        </>
      )}
    </>
  );

  return (
    <article className="space-y-6">
      <PageHeader crumbs={[...[{ label: t('childcare_list.title'), to: '/childcare' as const }], { label: view.name, to: '/childcare/$id', params: { id } }]}
        title={monthTitle(month)} actions={actions}
        meta={<><MonthArrows id={id} month={month} /><Badge variant={view.state === 'validated' ? 'default' : 'secondary'}>{stateLabel(t, view.state)}</Badge></>}>
        <section aria-label={t('childcare_statement.figures')}>
          {view.figures ? (
            <StatLine items={[
              { label: t('childcare_statement.net_pay'), value: formatCurrency(view.figures.declaration.netPay, 'EUR'),
                hint: view.declared?.netPay == null ? null : t('childcare_statement.entered_by_hand') },
              { label: t('childcare_statement.cost'), value: <Money value={view.figures.cost} tabular />,
                hint: view.figures.costBeforeCmg ? t('childcare_statement.before_cmg') : null },
              { label: t('childcare_statement.cmg'), tip: t('childcare_detail.cmg_tip'), value: view.cmg == null ? '—' : formatCurrency(view.cmg, 'EUR') },
              ...confirmedItem,
              ...(view.contributions == null ? [] : [{ label: t('childcare_statement.contributions'), value: formatCurrency(view.contributions, 'EUR') }]),
              // The contract's last month: the incomplete year's balance is part of the net pay.
              ...(view.figures.regularisation ? [{ label: t('childcare_statement.regularisation'), tip: t('childcare_statement.regularisation_tip'),
                value: <Money value={view.figures.regularisation} tabular />,
                hint: <Link to="/childcare/$id/settlement" params={{ id }} className="underline">{t('childcare_statement.settlement')}</Link> }] : []),
              ...(!view.figures.exemption || /^0(\.0+)?$/.test(view.figures.exemption.amount) ? [] : [{ label: t('childcare_statement.exemption'),
                tip: t('childcare_statement.exemption_tip'), value: <Money value={view.figures.exemption} tabular />,
                hint: view.exemption == null ? t('childcare_statement.estimated') : null }]),
            ]} />
          ) : (
            <>
              {confirmedItem.length > 0 ? <StatLine items={confirmedItem} /> : null}
              <p className="text-sm text-muted-foreground">{t('childcare_statement.declaration_withheld')}</p>
            </>
          )}
        </section>
      </PageHeader>
      {error && editing === null && !summarising ? <p role="alert" className="text-sm text-destructive">{error}</p> : null}
      {view.state === 'validated' ? <p>{t('childcare_statement.read_only')}</p> : null}
      <BelowMinimums items={view.belowMinimums}
        action={<Link to="/childcare/$id" params={{ id }} className="font-medium underline underline-offset-4">{t('childcare_statement.minimums_open')}</Link>} />
      {editable && view.cmg == null ? <p className="text-sm text-muted-foreground">{t('childcare_statement.validate_needs_cmg')}</p> : null}

      <Section title={t('childcare_statement.days')}
        actions={(
          <div className="flex flex-wrap items-center gap-3">
            <label htmlFor="statement-weekend" className="flex items-center gap-2 text-sm">
              <Switch id="statement-weekend" checked={weekend} onCheckedChange={showWeekend} />
              {t('childcare_statement.weekend')}
            </label>
            {editable && view.days.some(confirmable) ? (
              <Button type="button" variant="outline" disabled={save.isPending} onClick={() => { setError(''); confirmWhere(confirmable); }}>
                {t('childcare_statement.confirm_all')}
              </Button>
            ) : null}
            {editable ? <Button type="button" variant="outline" onClick={() => { setError(''); setSummarising(true); }}>{t('childcare_statement.summary.open')}</Button> : null}
          </div>
        )}>
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t('childcare_statement.col_day')}</TableHead>
              <TableHead>{t('childcare_statement.col_presence')}</TableHead>
              <TableHead>{t('childcare_statement.col_hours')}</TableHead>
              <TableHead>{t('childcare_statement.col_meal')}</TableHead>
              <TableHead><span className="sr-only">{t('childcare_statement.col_confirmed')}</span></TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {shown.map(({ d, i }, at) => {
              const monday = mondayOf(d.date);
              const row = (
                <DayRow key={d.date} day={d} problems={problemsOf(i).map((p) => problemText(t, p.code))}
                  onEdit={editable ? () => { setError(''); setEditing(i); } : null}
                  onConfirm={confirmable(d) ? () => { setError(''); confirmWhere((_, j) => j === i); } : null} pending={save.isPending} />
              );
              return at > 0 && mondayOf(shown[at - 1]!.d.date) === monday ? row : (
                <Fragment key={d.date}>
                  <TableRow className="bg-muted/40 hover:bg-muted/40">
                    <TableHead scope="colgroup" colSpan={5} className="text-sm font-medium text-muted-foreground">{t('childcare_statement.week', { date: weekTitle(monday < `${month}-01` ? d.date : monday) })}</TableHead>
                  </TableRow>
                  {row}
                </Fragment>
              );
            })}
          </TableBody>
        </Table>
      </Section>

      {editable ? (
        <Section title={t('childcare_statement.costs')}>
          <form noValidate className="flex flex-wrap items-end gap-3" onSubmit={(e) => { e.preventDefault(); send(days); }}>
            <Field label={t('childcare_statement.mileage')}>{(c) => <Input {...c} inputMode="decimal" className="w-36" value={mileage} onChange={(e) => setMileage(e.target.value)} />}</Field>
            <Field label={t('childcare_statement.cmg_field')} tip={t('childcare_detail.cmg_tip')}
              hint={cmg.trim() === '' && view.cmgEstimate ? t('childcare_statement.cmg_estimate', { amount: frenchNumber(view.cmgEstimate) }) : undefined}>
              {(c) => <Input {...c} inputMode="decimal" className="w-36" value={cmg} onChange={(e) => setCmg(e.target.value)} />}
            </Field>
            <Field label={t('childcare_statement.contributions_field')} hint={t('childcare_statement.contributions_hint')}>
              {(c) => <Input {...c} inputMode="decimal" className="w-36" value={contributions} onChange={(e) => setContributions(e.target.value)} />}
            </Field>
            <Field label={t('childcare_statement.exemption_field')} tip={t('childcare_statement.exemption_tip')}
              hint={exemption.trim() === '' && view.figures?.exemption ? t('childcare_statement.exemption_estimate', { amount: frenchNumber(view.figures.exemption.amount) }) : undefined}>
              {(c) => <Input {...c} inputMode="decimal" className="w-36" value={exemption} onChange={(e) => setExemption(e.target.value)} />}
            </Field>
            <Button type="submit" variant="outline" disabled={save.isPending}>{t('childcare_statement.save_costs')}</Button>
          </form>
        </Section>
      ) : null}

      <Declaration declaration={view.figures?.declaration ?? null} computed={view.computed} mealCharges={view.mealCharges} missing={view.missingReferenceMonths} entry={entry} />

      {summarising ? (
        <MonthSummaryDialog error={error} pending={save.isPending} onClose={() => { setSummarising(false); setError(''); }}
          onSave={(summary) => send(days, () => setSummarising(false), summary)} />
      ) : null}

      {editing !== null ? (
        <DayDialog day={view.days[editing]!} error={error} pending={save.isPending} onClose={() => { setEditing(null); setError(''); }}
          onSave={(day) => send(days.map((d, i) => (i === editing ? { ...day, confirmed: (view.today != null && view.days[i]!.date <= view.today) || d.confirmed === true } : d)), () => setEditing(null))} />
      ) : null}
    </article>
  );
}

function DayRow({ day, problems, onEdit, onConfirm, pending }: {
  day: StatementDay; problems: string[]; onEdit: (() => void) | null; onConfirm: (() => void) | null; pending: boolean;
}) {
  const { t } = useTranslation();
  const title = dayTitle(day.date);
  const presence = day.present ? (day.absence ? `${t('childcare_statement.present')} · ${reasonLabel(t, day.absence)}` : t('childcare_statement.present')) : day.absence ? reasonLabel(t, day.absence) : day.planned ? t('childcare_statement.absent') : t('childcare_statement.unplanned');
  return (
    <TableRow data-changed={day.changed || undefined} className={day.planned || day.present ? undefined : 'text-muted-foreground'}>
      <TableCell>
        {onEdit ? <Button type="button" variant="link" className="h-auto p-0" aria-label={t('childcare_statement.edit_day', { date: title })} onClick={onEdit}>{title}</Button> : title}
        {day.weekType ? <span className="ml-2 text-sm text-muted-foreground">{day.weekType}</span> : null}
        {day.changed ? <Badge variant="outline" className="ml-2">{t('childcare_statement.changed')}</Badge> : null}
        {problems.map((p) => <span key={p} className="block text-sm text-destructive">{p}</span>)}
      </TableCell>
      <TableCell>{presence}</TableCell>
      <TableCell className="tabular-nums">{day.present ? `${day.arrival} – ${day.departure}` : ''}</TableCell>
      <TableCell>{day.present ? [day.lunch ? t('childcare_statement.lunch') : '', day.snack ? t('childcare_statement.snack') : ''].filter(Boolean).join(' · ') : ''}</TableCell>
      <TableCell className="text-right">
        {day.confirmed ? (
          <span className="inline-flex items-center gap-1 text-sm text-muted-foreground">
            <CheckIcon aria-hidden="true" className="size-4" />{t('childcare_statement.confirmed')}
          </span>
        ) : onConfirm ? (
          <Button type="button" variant="outline" size="sm" disabled={pending} aria-label={t('childcare_statement.confirm_day', { date: title })} onClick={onConfirm}>
            {t('childcare_statement.confirm')}
          </Button>
        ) : null}
      </TableCell>
    </TableRow>
  );
}

/** The contract's neighbouring months, from the server's list (newest first); an arrow is disabled at either end. */
function MonthArrows({ id, month }: { id: string; month: string }) {
  const { t } = useTranslation();
  const months = useStatements(id).data?.months.map((r) => r.month) ?? [];
  const at = months.indexOf(month);
  const previous = at < 0 ? undefined : months[at + 1];
  const next = at <= 0 ? undefined : months[at - 1];
  const arrow = (to: string | undefined, label: string, icon: ReactNode) => to
    ? <Button asChild variant="ghost" size="icon"><Link to="/childcare/$id/statements/$month" params={{ id, month: to }} aria-label={label}>{icon}</Link></Button>
    : <Button type="button" variant="ghost" size="icon" disabled aria-label={label}>{icon}</Button>;
  return (
    <span className="flex items-center">
      {arrow(previous, previous ? t('childcare_statement.previous_month', { month: monthTitle(previous) }) : t('childcare_statement.no_previous_month'), <ChevronLeftIcon aria-hidden="true" />)}
      {arrow(next, next ? t('childcare_statement.next_month', { month: monthTitle(next) }) : t('childcare_statement.no_next_month'), <ChevronRightIcon aria-hidden="true" />)}
    </span>
  );
}
