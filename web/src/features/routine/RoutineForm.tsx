import { useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useEffect, useId, useMemo, useState, type KeyboardEvent, type ReactNode } from 'react';
import { Controller, useForm, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { messageFor } from '@/components/form/fieldErrors';
import { directionOf, AMOUNT, toFieldAmount, toWireAmount } from '@/lib/amount';
import { formatLocalDate } from '@/components/LocalDate';
import { formatCurrency, formatMoney } from '@/components/Money';
import { ProblemMessage } from '@/components/ProblemMessage';
import { ChevronDown, CircleCheck } from 'lucide-react';
import { Field } from '@/components/form/Field';
import { FormActions } from '@/components/page/FormPage';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Collapsible, CollapsibleContent, CollapsibleTrigger } from '@/components/ui/collapsible';
import { Input } from '@/components/ui/input';
import { invalidateInvestments } from '@/api/investments';
import { invalidateProperties } from '@/api/properties';
import { monthLabel } from '@/lib/format';
import { elision } from '@/lib/elision';
import { ESTATE_ROUTINE, ROUTINE, type EstateRoutineView, type RoutineLine, type RoutineView } from './api';
import type { ChildcareTodo } from './childcare';
import { clearDraft, estateDraft, saveDraft } from './draft';
import { changedLines, checkEstate, estateRequest, EstimateRow, flowText, freshEstate, TickedRow, type EstateValues } from './EstateForm';
import { useUndoRoutine, type SavedRoutine } from './RoutineRecap';
import { dayMonth } from '@/api/banking';
import '@/locales/banks';
import '@/locales/routine';

export type RoutineValues = { lines: { id: string; value: string; contribution: string; skip: boolean }[] };
/** The whole routine's fields: the envelopes', then the properties'. */
export type FormValues = RoutineValues & EstateValues;
/** The envelopes whose bank writes the value: its last balance (#718: shown, with its date) by envelope. */
export type Banked = Record<string, { on: string; balance?: string | null; currency: string }>;

const POSITIVE = /^(?!0+(?:[.,]0+)?$)\d+([.,]\d{1,4})?$/;
const input = 'text-right tabular-nums';
/** The fields Enter moves between: Radix adds a hidden input beside each checkbox, which is not a stop. */
const STOPS = 'input:not([aria-hidden="true"]), button[role="checkbox"]';
const filled = (l: RoutineValues['lines'][number]) => !l.skip && (l.value.trim() !== '' || l.contribution.trim() !== '');

/**
 * The values a line starts with: the draft's if any, else the last value for a due envelope, empty otherwise. A banked
 * envelope's value stays empty whatever the draft: its bank writes it.
 */
export function startValues(view: RoutineView, draft: RoutineValues | null, banked: Banked = {}): RoutineValues {
  return {
    lines: view.lines.map((l) => {
      const line = draft?.lines.find((d) => d.id === l.id) ?? { id: l.id, value: l.due && l.lastValue ? toFieldAmount(l.lastValue.amount) : '', contribution: '', skip: false };
      return l.id in banked ? { ...line, value: '' } : line;
    }),
  };
}

/**
 * #697: the month's routine as one checklist — what is due first, with how many are left; what is done or not due folded;
 * keyboard first (Enter moves on, never submits); one save for envelopes and properties, all or nothing.
 */
export function RoutineForm({ on, view, banked, estate, childcare, initial, onSaved }: {
  on: string; view: RoutineView; banked: Banked; estate: EstateRoutineView; childcare: ChildcareTodo[]; initial: FormValues;
  onSaved: (saved: SavedRoutine, values: FormValues) => void;
}) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const id = useId();
  const form = useForm<FormValues>({ defaultValues: initial });
  const values = useWatch({ control: form.control });
  const [problem, setProblem] = useState<ReturnType<typeof present> | null>(null);
  const [othersOpen, setOthersOpen] = useState(false);
  const [nothing, setNothing] = useState(false);
  const saveEnvelopes = $api.useMutation('post', ROUTINE);
  const saveEstate = $api.useMutation('post', ESTATE_ROUTINE);
  const undo = useUndoRoutine();

  // A draft per part, only once it differs from what the server proposes: a pristine form must not pin stale values.
  const freshLines = useMemo(() => JSON.stringify(startValues(view, null, banked)), [view, banked]);
  const fresh = useMemo(() => freshEstate(estate), [estate]);
  useEffect(() => {
    const now = form.getValues();
    if (JSON.stringify({ lines: now.lines }) === freshLines) clearDraft(on); else saveDraft(on, { lines: now.lines });
    const changed = changedLines(now, fresh);
    if ([changed.estimates, changed.costs, changed.rents].every((lines) => lines.length === 0)) estateDraft.clear(on);
    else estateDraft.save(on, changed);
  }, [values, on, form, freshLines, fresh]);

  // A bank-fed envelope is never to record: its bank writes the value, even when no balance falls in the month yet.
  const lines = view.lines.map((line, index) => ({ line, index }));
  const isDue = (line: RoutineLine) => line.due && !(line.id in banked);
  const dueLines = lines.filter((x) => isDue(x.line));
  const otherLines = lines.filter((x) => !isDue(x.line));
  const estimates = estate.estimates.map((line, index) => ({ line, index }));
  const dueEstimates = estimates.filter((x) => x.line.due);
  const otherEstimates = estimates.filter((x) => !x.line.due);
  const flows = [
    ...estate.costs.map((line, index) => ({ group: 'costs' as const, line, index })),
    ...estate.rents.map((line, index) => ({ group: 'rents' as const, line, index })),
  ];
  // A charge or rent already entered this month is done: no fields, never sent again.
  const todoFlows = flows.filter((f) => !f.line.alreadyEntered);
  const doneFlows = flows.filter((f) => f.line.alreadyEntered);
  const month = on.slice(0, 7);
  const [year = 0, m = 1] = month.split('-').map(Number);
  const monthText = monthLabel(year, m);
  const childRows = childcare.flatMap((c) => [
    ...(c.due ? [
      <li key={`${c.id}:due`} className="p-4">
        <Link to="/childcare/$id/statements/$month" params={{ id: c.id, month }} className="underline underline-offset-2">
          {t('routine_childcare.due', { month: monthText, name: c.name, context: elision(monthText) })}
        </Link>
      </li>] : []),
    ...(c.late > 0 ? [
      <li key={`${c.id}:late`} className="p-4">
        <Link to="/childcare/$id" params={{ id: c.id }} className="underline underline-offset-2">{t('routine_childcare.late', { count: c.late, name: c.name })}</Link>
      </li>] : []),
  ]);
  const left = dueLines.length + dueEstimates.length + todoFlows.length + childRows.length;
  const editable = lines.length + estimates.length + todoFlows.length > 0;

  // An error on a folded row opens the fold: otherwise the save would seem to do nothing.
  const refuse = (path: Parameters<typeof form.setError>[0], message: string) => {
    form.setError(path, { message });
    const [part, at] = path.split('.');
    if ((part === 'lines' && otherLines.some((x) => x.index === Number(at))) || (part === 'estimates' && otherEstimates.some((x) => x.index === Number(at))))
      setOthersOpen(true);
  };
  const ready = (values.lines ?? []).some((l) => l && filled(l as RoutineValues['lines'][number]))
    || (values.estimates ?? []).some((l) => (l?.amount ?? '').trim() !== '')
    || [...(values.costs ?? []), ...(values.rents ?? [])].some((l) => l?.checked === true);

  const onKeyDown = (event: KeyboardEvent<HTMLFormElement>) => {
    if (event.key !== 'Enter' || !(event.target instanceof HTMLElement) || !event.target.matches(STOPS)) return;
    event.preventDefault();
    const fields = Array.from(event.currentTarget.querySelectorAll<HTMLElement>(STOPS));
    fields[fields.indexOf(event.target) + 1]?.focus();
  };

  /** Places the server's refusals under their lines; what cannot be placed is said above the form. */
  const placeAll = (error: unknown, place: (path: string, message: string) => boolean) => {
    const p = toProblem(error);
    const errors = p.errors ?? [];
    const placed = errors.filter((e) => place(e.path, messageFor(t, e)));
    if (placed.length < errors.length || errors.length === 0) setProblem(present(p));
  };

  const submit = form.handleSubmit(async (v) => {
    setProblem(null);
    if (!ready) { setNothing(true); return; }
    let valid = true;
    v.lines.forEach((l, i) => {
      if (!filled(l)) return;
      if (l.value.trim() !== '' && !AMOUNT.test(l.value.trim())) { refuse(`lines.${i}.value`, t('routine.amount_format')); valid = false; }
      if (l.contribution.trim() !== '' && !POSITIVE.test(l.contribution.trim())) {
        refuse(`lines.${i}.contribution`, AMOUNT.test(l.contribution.trim()) ? t('routine.positive') : t('routine.amount_format'));
        valid = false;
      }
    });
    if (!checkEstate(v, on, t, refuse)) valid = false;
    if (!valid) return;

    const sent = v.lines.map((l, i) => ({ l, i })).filter((x) => filled(x.l));
    const money = (text: string, currency: string) => (text.trim() === '' ? null : { amount: toWireAmount(text), currency });
    const sentEstate = estateRequest(estate, v);
    const saved: SavedRoutine = { envelopes: null, estate: null };
    if (sent.length > 0) {
      try {
        saved.envelopes = await saveEnvelopes.mutateAsync({ body: { on, lines: sent.map(({ l, i }) => ({
          envelopeId: l.id, value: money(l.value, view.lines[i]!.currency), contribution: money(l.contribution, view.lines[i]!.currency),
        })) } });
      } catch (error) {
        placeAll(error, (path, message) => {
          const match = /^lines\[(\d+)\](?:\.(value|contribution))?$/.exec(path);
          const at = match ? sent[Number(match[1])] : undefined;
          if (at) refuse(`lines.${at.i}.${match?.[2] === 'contribution' ? 'contribution' : 'value'}`, message);
          return at !== undefined;
        });
        return;
      }
    }
    if (sentEstate.estimates.length + sentEstate.flows.length > 0) {
      try {
        saved.estate = await saveEstate.mutateAsync({ body: { on, estimates: sentEstate.estimates.map((e) => e.body), flows: sentEstate.flows.map((f) => f.body) } });
      } catch (error) {
        // One save is all or nothing: what the envelopes just recorded is voided, the form keeps everything typed.
        if (saved.envelopes) await undo.mutateAsync({ envelopes: saved.envelopes, estate: null }).catch((e: unknown) => setProblem(present(toProblem(e))));
        placeAll(error, (path, message) => {
          const match = /^(estimates|flows)\[(\d+)\](?:\.(\w+))?$/.exec(path);
          const estimate = match?.[1] === 'estimates' ? sentEstate.estimates[Number(match[2])] : undefined;
          const flow = match?.[1] === 'flows' ? sentEstate.flows[Number(match[2])] : undefined;
          if (estimate) refuse(`estimates.${estimate.i}.amount`, message);
          else if (flow) refuse(`${flow.group}.${flow.i}.${match?.[3] === 'occurredOn' ? 'date' : 'amount'}`, message);
          return estimate !== undefined || flow !== undefined;
        });
        return;
      }
    }
    // The month's lists: what was just recorded is no longer due.
    if (saved.envelopes) { void invalidateInvestments(queryClient); void queryClient.invalidateQueries({ queryKey: ['get', ROUTINE] }); }
    if (saved.estate) { void invalidateProperties(queryClient); void queryClient.invalidateQueries({ queryKey: ['get', ESTATE_ROUTINE] }); }
    onSaved(saved, v);
  });

  const envelopeRow = ({ line, index }: { line: RoutineLine; index: number }) => {
    const e = form.formState.errors.lines?.[index];
    const bank = banked[line.id];
    return (
      // One grid for every row (issue 346): the name in its column, the two amounts aligned from row to row, « Passer » last.
      // The labels are short, the row names the envelope; each control's accessible name still carries it.
      <li key={line.id} className="flex flex-col gap-3 p-4 md:grid md:grid-cols-[minmax(0,1fr)_9rem_9rem_6rem] md:items-end md:gap-x-4">
        <div className="min-w-0">
          <p className="font-medium break-words">{line.name}</p>
          <p className="text-sm text-muted-foreground">
            {line.lastValue && line.lastAsOf ? t('routine.last', { amount: formatMoney(line.lastValue), date: formatLocalDate(line.lastAsOf) }) : t('routine.no_last')}
          </p>
          {line.ceilingRoom ? (
            <p className="text-sm text-muted-foreground">
              {directionOf(line.ceilingRoom.amount) === 'flat' ? t('routine.ceiling_reached') : t('routine.ceiling_room', { amount: formatMoney(line.ceilingRoom) })}
            </p>
          ) : null}
        </div>
        {bank ? (
          <p className="text-sm text-muted-foreground md:pb-2">{bank.balance
            ? t('banks.routine_balance_amount', { date: dayMonth(bank.on), amount: formatCurrency(bank.balance, bank.currency) })
            : t('banks.routine_balance', { date: dayMonth(bank.on) })}</p>
        ) : (
          <Field label={t('routine.value_short')} error={e?.value?.message}>
            {(c) => <Input inputMode="decimal" {...c} aria-label={t('routine.value', { name: line.name })} {...form.register(`lines.${index}.value`)} className={input} />}
          </Field>
        )}
        {/* A checking account's money is salary and spending, never contributions (issue #374): an empty cell keeps the grid. */}
        {line.kind === 'checking' ? <span aria-hidden="true" /> : (
          <Field label={t('routine.contribution_short')} error={e?.contribution?.message}>
            {(c) => <Input inputMode="decimal" {...c} aria-label={t('routine.contribution', { name: line.name })} {...form.register(`lines.${index}.contribution`)} className={input} />}
          </Field>
        )}
        <Controller control={form.control} name={`lines.${index}.skip`} render={({ field }) => (
          <Field inline label={t('routine.skip_short')}>
            {(c) => <Checkbox {...c} aria-label={t('routine.skip', { name: line.name })} checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />}
          </Field>
        )} />
      </li>
    );
  };
  const estimateRow = ({ line, index }: (typeof estimates)[number]) => <EstimateRow key={line.property} form={form} line={line} index={index} />;

  const group = (name: string, title: string, rows: ReactNode[]) => (rows.length === 0 ? null : (
    <section aria-labelledby={`${id}-${name}`} className="space-y-1">
      <h3 id={`${id}-${name}`} className="font-semibold">{title}</h3>
      <ul className="divide-y rounded-lg border">{rows}</ul>
    </section>
  ));
  const folded = otherLines.length + otherEstimates.length + doneFlows.length;

  return (
    <form noValidate onKeyDown={onKeyDown} onSubmit={(ev) => void submit(ev)} className="space-y-4">
      {problem ? <ProblemMessage problem={problem} /> : null}
      <section aria-label={t('routine.due')} data-guide="routine.due" className="space-y-4">
        <h2 className="flex items-center gap-2 text-title">
          {left === 0
            ? <><CircleCheck aria-hidden="true" className="size-5 text-status-good" />{t('routine.all_done', { month: monthText })}</>
            : t('routine.left', { count: left })}
        </h2>
        {group('envelopes', t('routine.envelopes'), dueLines.map(envelopeRow))}
        {group('estimates', t('routine_estate.estimates'), dueEstimates.map(estimateRow))}
        {group('costs', t('routine_estate.costs'), todoFlows.filter((f) => f.group === 'costs').map((f) => (
          <TickedRow key={f.group + f.index} form={form} group={f.group} index={f.index} text={flowText(t, f.line)} />)))}
        {group('rents', t('routine_estate.rents'), todoFlows.filter((f) => f.group === 'rents').map((f) => (
          <TickedRow key={f.group + f.index} form={form} group={f.group} index={f.index} text={flowText(t, f.line)} />)))}
        {group('childcare', t('routine_childcare.title'), childRows)}
      </section>
      {folded > 0 ? (
        <Collapsible open={othersOpen} onOpenChange={setOthersOpen} className="space-y-3">
          <CollapsibleTrigger className="flex items-center gap-1 font-medium">
            <ChevronDown aria-hidden="true" className="size-4" />{t('routine.others', { count: folded })}
          </CollapsibleTrigger>
          <CollapsibleContent className="space-y-4">
            {group('other-envelopes', t('routine.envelopes'), otherLines.map(envelopeRow))}
            {group('other-estimates', t('routine_estate.estimates'), otherEstimates.map(estimateRow))}
            {group('entered', t('routine_estate.entered'), doneFlows.map((f) => (
              <li key={f.group + f.index} className="flex items-center gap-2 p-4">
                <CircleCheck aria-hidden="true" className="size-4 shrink-0 text-muted-foreground" />
                <span>{t('routine_estate.already', { line: flowText(t, f.line), amount: formatMoney({ amount: f.line.alreadyEntered!, currency: f.line.currency }) })}</span>
              </li>
            )))}
          </CollapsibleContent>
        </Collapsible>
      ) : null}
      {/* At the foot of the form, never in a fixed bar (design-system.md §8.5); with nothing filled the click says so (§6). */}
      {editable ? (
        <FormActions>
          {nothing && !ready ? <p role="status" className="mr-auto text-sm text-muted-foreground">{t('routine.nothing')}</p> : null}
          <Button type="submit" disabled={form.formState.isSubmitting} data-guide="routine.save">{t('routine.save')}</Button>
        </FormActions>
      ) : null}
    </form>
  );
}
