import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { present, toProblem } from '@/api/errors';
import type { TaxEstimate, WithholdingRateChange } from '@/api/tax';
import { Field } from '@/components/form/Field';
import { Segmented } from '@/components/form/Segmented';
import { SelectField } from '@/components/form/SelectField';
import { FormDialog } from '@/components/FormDialog';
import { InfoTip } from '@/components/InfoTip';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { AMOUNT, toFieldAmount, toWireAmount } from '@/lib/amount';
import { todayIso } from '@/lib/today';
import { ZERO } from '../format';
import { MONTHS, monthText, ORIGINS, useSaveRates } from './rates';
import '@/locales/tax';

/** A rate as the administration gives it: 0 to 60, one decimal at most (the server's bounds). */
const RATE = /^([0-5]?\d([.,]\d)?|60([.,]0)?)$/;

/** A change of withholding rate: the month of its first pay, where it comes from, each adult's rate; `change` given, it corrects that one. */
export function AppliedRateDialog({ estimate, scope, change, onClose, onDone }: {
  estimate: TaxEstimate; scope: 'me' | 'household'; change?: WithholdingRateChange; onClose: () => void; onDone: (message: string) => void;
}) {
  const { t } = useTranslation();
  const save = useSaveRates(estimate, scope);
  const others = (estimate.appliedRates?.changes ?? []).filter((c) => c.fromMonth !== change?.fromMonth);
  const free = MONTHS.filter((m) => !others.some((c) => c.fromMonth === m));
  const today = todayIso();
  const thisMonth = today.startsWith(String(estimate.year)) ? free.find((m) => m === Number(today.slice(5, 7))) : undefined;
  const [month, setMonth] = useState(String(change?.fromMonth ?? thisMonth ?? free[0]));
  const [origin, setOrigin] = useState<string>(change?.origin ?? 'modulation');
  const [rates, setRates] = useState<Record<string, string>>(
    () => Object.fromEntries(estimate.adults.map((a) => [a.id, change?.rates[a.id] ? toFieldAmount(change.rates[a.id]!) : ''])));
  const [rental, setRental] = useState(change?.rentalMonthly ? toFieldAmount(change.rentalMonthly) : '');
  const [errors, setErrors] = useState<Record<string, string | undefined>>({});
  // Only a household with rents pays an instalment; one already entered stays editable.
  const withRental = !ZERO.test(estimate.result.withholding.rentalDeclared) || rental !== '';

  const submit = (done: (message?: string) => void) => {
    const filled = Object.entries(rates).filter(([, v]) => v.trim() !== '');
    const next: Record<string, string | undefined> = Object.fromEntries(filled.filter(([, v]) => !RATE.test(v.trim())).map(([id]) => [id, t('tax.applied.rate_format')]));
    if (rental.trim() !== '' && !AMOUNT.test(rental.trim())) next.rental = t('tax.amount_format');
    if (!filled.length && rental.trim() === '') next[estimate.adults[0]?.id ?? 'rental'] = t('tax.applied.one_rate');
    setErrors(next);
    if (Object.keys(next).length) return;
    save.send([...others, {
      fromMonth: Number(month), origin, rates: Object.fromEntries(filled.map(([id, v]) => [id, toWireAmount(v)])),
      rentalMonthly: rental.trim() === '' ? null : toWireAmount(rental),
    }], () => done(t('tax.applied.saved')));
  };

  return (
    <FormDialog title={change ? t('tax.applied.edit_title') : t('tax.applied.add')} onClose={onClose} onDone={onDone}>
      {({ titleId, done }) => (
        <form aria-labelledby={titleId} noValidate className="space-y-3" onSubmit={(e) => { e.preventDefault(); e.stopPropagation(); submit(done); }}>
          {save.error ? <ProblemMessage problem={present(toProblem(save.error))} /> : null}
          <Segmented aria-label={t('tax.applied.origin')} value={origin} onValueChange={setOrigin}
            options={ORIGINS.map((o) => ({ value: o, label: t(`tax.applied.origins.${o}`) }))} />
          <Field label={t('tax.applied.from')} hint={t('tax.applied.from_hint')}>
            {(c) => <SelectField {...c} value={month} onValueChange={setMonth} options={free.map((m) => ({ value: String(m), label: monthText(m) }))} />}
          </Field>
          {estimate.adults.map((a) => (
            <Field key={a.id} label={t('tax.applied.rate_of', { name: a.displayName })} error={errors[a.id]}
              tip={<InfoTip label={t('tax.applied.rate_of', { name: a.displayName })}>{t('tax.applied.rate_tip')}</InfoTip>}>
              {(c) => <Input inputMode="decimal" {...c} value={rates[a.id] ?? ''} onChange={(e) => setRates({ ...rates, [a.id]: e.target.value })} />}
            </Field>
          ))}
          <p className="text-sm text-muted-foreground">{t('tax.applied.empty_rate')}</p>
          {withRental ? (
            <Field label={t('tax.applied.rental')} hint={t('tax.applied.rental_hint')} error={errors.rental}
              tip={<InfoTip label={t('tax.applied.rental')}>{t('tax.applied.rental_tip')}</InfoTip>}>
              {(c) => <Input inputMode="decimal" {...c} value={rental} onChange={(e) => setRental(e.target.value)} />}
            </Field>
          ) : null}
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={() => done()}>{t('common.cancel')}</Button>
            <Button type="submit" disabled={save.isPending}>{t('tax.applied.submit')}</Button>
          </div>
        </form>
      )}
    </FormDialog>
  );
}
