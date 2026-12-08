import type { TFunction } from 'i18next';
import { Controller, type UseFormReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { formatLocalDate } from '@/components/LocalDate';
import { formatMoney } from '@/components/Money';
import { DateField } from '@/components/form/DateField';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { LOAN_AMOUNT } from '../loans/new/loanForm';
import { categoryText } from '../properties/format';
import { ISO_DATE, toFieldAmount, toWireAmount } from '@/lib/amount';
import { Field, FieldLabel } from '@/components/form/Field';
import { todayIso } from '@/lib/today';
import type { EstateCost, EstateEstimate, EstateRent, EstateRoutineView } from './api';
import type { FormValues } from './RoutineForm';
import '@/locales/loans';
import '@/locales/routine';

type Ticked = { key: string; checked: boolean; amount: string; date: string };
export type Group = 'costs' | 'rents';
export type EstateValues = { estimates: { property: string; amount: string }[]; costs: Ticked[]; rents: Ticked[] };
type Form = UseFormReturn<FormValues>;
type T = TFunction;

const input = 'text-right tabular-nums';
// One grid for every row, estimates included (issue 378, as the envelope rows): the name, then the amount and the date aligned.
const row = 'flex flex-col gap-3 p-4 md:grid md:grid-cols-[minmax(0,1fr)_9rem_11rem] md:items-end md:gap-x-4';

/** Without the real-estate module (or when its reading fails), the properties' part is empty. */
export const noEstate = (on: string): EstateRoutineView => ({ on, estimates: [], costs: [], rents: [] });

/** Spec 3E2 §4: estimates empty; costs and rents unticked, with the server's amount and date. */
export function freshEstate(view: EstateRoutineView): EstateValues {
  return {
    estimates: view.estimates.map((e) => ({ property: e.property, amount: '' })),
    costs: view.costs.map((c) => ({ key: c.costId, checked: false, amount: toFieldAmount(c.amount), date: c.dueOn })),
    rents: view.rents.map((r) => ({ key: `${r.tenancyId}:${r.category}`, checked: false, amount: toFieldAmount(r.amount), date: r.occurredOn })),
  };
}

/** Each line from the draft when it holds that line (by property, cost or tenancy), else as the server proposes it now. */
export function startEstate(view: EstateRoutineView, draft: EstateValues | null): EstateValues {
  const fresh = freshEstate(view);
  return {
    estimates: fresh.estimates.map((l) => draft?.estimates.find((d) => d.property === l.property) ?? l),
    costs: fresh.costs.map((l) => draft?.costs.find((d) => d.key === l.key) ?? l),
    rents: fresh.rents.map((l) => draft?.rents.find((d) => d.key === l.key) ?? l),
  };
}

const same = (a: object, b: object | undefined) => JSON.stringify(a) === JSON.stringify(b);

/** Only the lines the person changed go to the draft: an untouched line always takes what the server proposes now. */
export function changedLines(values: EstateValues, fresh: EstateValues): EstateValues {
  return {
    estimates: values.estimates.filter((l, i) => !same(l, fresh.estimates[i])),
    costs: values.costs.filter((l, i) => !same(l, fresh.costs[i])),
    rents: values.rents.filter((l, i) => !same(l, fresh.rents[i])),
  };
}

/** What the properties' part sends, and the form line each sent one comes from: a refusal lands under its own line. */
export function estateRequest(view: EstateRoutineView, v: EstateValues) {
  const estimates = v.estimates.flatMap((l, i) => (l.amount.trim() === ''
    ? [] : [{ i, body: { property: view.estimates[i]!.property, amount: toWireAmount(l.amount) } }]));
  const flows = [
    ...v.costs.flatMap((l, i) => (l.checked ? [{ group: 'costs' as const, i, body: {
      property: view.costs[i]!.property, kind: 'expense', category: view.costs[i]!.category, occurredOn: l.date, amount: toWireAmount(l.amount),
    } }] : [])),
    ...v.rents.flatMap((l, i) => (l.checked ? [{ group: 'rents' as const, i, body: {
      property: view.rents[i]!.property, kind: 'income', category: view.rents[i]!.category, occurredOn: l.date, amount: toWireAmount(l.amount),
    } }] : [])),
  ];
  return { estimates, flows };
}

/** The checks made before sending, each refusal placed under its line by `refuse`. Answers whether all pass. */
export function checkEstate(v: EstateValues, on: string, t: T, refuse: (path: `estimates.${number}.amount` | `${Group}.${number}.${'amount' | 'date'}`, message: string) => void): boolean {
  const inMonth = (date: string) => ISO_DATE.test(date) && date.slice(0, 7) === on.slice(0, 7) && date <= todayIso();
  let valid = true;
  v.estimates.forEach((l, i) => {
    if (l.amount.trim() !== '' && !LOAN_AMOUNT.test(l.amount.trim())) { refuse(`estimates.${i}.amount`, t('loan_form.amount_format')); valid = false; }
  });
  for (const group of ['costs', 'rents'] as const)
    v[group].forEach((l, i) => {
      if (!l.checked) return;
      if (!LOAN_AMOUNT.test(l.amount.trim())) { refuse(`${group}.${i}.amount`, t('loan_form.amount_format')); valid = false; }
      if (!inMonth(l.date)) { refuse(`${group}.${i}.date`, t('routine_estate.date_range')); valid = false; }
    });
  return valid;
}

export function EstimateRow({ form, line, index }: { form: Form; line: EstateEstimate; index: number }) {
  const { t } = useTranslation();
  return (
    <li className={row}>
      <div className="min-w-0">
        <p className="font-medium break-words">{line.name}</p>
        <p className="text-sm text-muted-foreground">
          {line.lastValue && line.lastAsOf
            ? t('routine_estate.last', { value: formatMoney({ amount: line.lastValue, currency: line.currency }), date: formatLocalDate(line.lastAsOf) })
            : t('routine_estate.no_last')}
        </p>
      </div>
      <Field label={t('routine_estate.estimate_short')} error={form.formState.errors.estimates?.[index]?.amount?.message}>
        {(c) => <Input inputMode="decimal" {...c} aria-label={t('routine_estate.estimate', { name: line.name })} {...form.register(`estimates.${index}.amount`)} className={input} />}
      </Field>
    </li>
  );
}

/** The words that name a cost or rent line. */
export function flowText(t: T, line: EstateCost | EstateRent): string {
  if ('costId' in line) return t('routine_estate.cost_line', { category: categoryText(t, line.category), name: line.name });
  return t(line.category === 'recoverable_charges' ? 'routine_estate.charges_line' : 'routine_estate.rent_line', { label: line.label, name: line.name });
}

/** A cost or rent not entered yet this month: ticked, it is recorded with its amount and date. */
export function TickedRow({ form, group, index, text }: { form: Form; group: Group; index: number; text: string }) {
  const { t } = useTranslation();
  const le = form.formState.errors[group]?.[index];
  const dateName = t('routine_estate.date_of', { line: text });
  // The labels are short, the row names the line; each control's accessible name still carries it.
  return (
    <li className={row}>
      <Controller control={form.control} name={`${group}.${index}.checked`} render={({ field }) => (
        <Field inline label={text}>{(c) => <Checkbox {...c} checked={field.value} onCheckedChange={(v) => field.onChange(v === true)} />}</Field>
      )} />
      <Field label={t('routine_estate.amount_short')} error={le?.amount?.message}>
        {(c) => <Input inputMode="decimal" {...c} aria-label={t('routine_estate.amount_of', { line: text })} {...form.register(`${group}.${index}.amount`)} className={input} />}
      </Field>
      <Controller control={form.control} name={`${group}.${index}.date`} render={({ field }) => (
        <Field label={t('routine_estate.date_short')} error={le?.date?.message}>
          {/* The calendar button keeps the line's full name, not the short label. */}
          {(c) => <FieldLabel value={dateName}><DateField {...c} aria-label={dateName} max={todayIso()} value={field.value} onChange={field.onChange} /></FieldLabel>}
        </Field>
      )} />
    </li>
  );
}
