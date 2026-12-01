import type { TFunction } from 'i18next';
import type { FieldValues, UseFormReturn } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { formatLocalDate, monthText } from '@/components/LocalDate';
import { formatMoney } from '@/components/Money';
import { InfoTip } from '@/components/InfoTip';
import { Field } from '@/components/form/Field';
import { SortableTable } from '@/components/page/SortableTable';
import { Input } from '@/components/ui/input';
import { toPlot } from '@/lib/plot';
import { toFieldAmount, trimAmount } from '@/lib/amount';
import fr from '@/locales/fr.proposals.json';
import { valueSchema } from '../investments/entries/entries';
import { dvfRefusal } from '../properties/valuations/dvfReasons';
import { ValueComparison, errorOf, sameAmount, wireAmount, type KindUi, type Money } from './kindParts';
import '@/locales/proposals';

type Comparable = { soldOn: string; surfaceM2: string; rooms: number | null; price: string; pricePerM2: string; distanceM: number };
type Reason = { code: string; count?: number; newest?: string; percent?: number };
type Dvf = {
  value: string; low: string; high: string; medianPerM2: string; surfaceM2: string; confidence: string; reasons: Reason[];
  count: number; discarded: number; newestSale: string; radiusM: number; since: string | null; comparables: Comparable[];
};
type DvfPayload = { asOf: string; amount: Money; dvf: Dvf };

const asDvf = (payload: unknown) => payload as DvfPayload;

const eur = (amount: string) => formatMoney({ amount, currency: 'EUR' });
/** The server's decimal as French prints it: `50.00` is « 50 », `47.5` is « 47,5 ». */
const plain = (decimal: string) => new Intl.NumberFormat('fr-FR', { maximumFractionDigits: 2 }).format(decimal as `${number}`);
const metres = (n: number) => `${new Intl.NumberFormat('fr-FR').format(n)} m`;

function reasonText(t: TFunction, r: Reason): string | undefined {
  switch (r.code) {
    case 'few_sales': return t('proposal.dvf.reason.few_sales', { count: r.count ?? 0 });
    case 'old_sales': return r.newest ? t('proposal.dvf.reason.old_sales', { month: monthText(r.newest.slice(0, 7)) }) : undefined;
    case 'spread': return t('proposal.dvf.reason.spread', { percent: r.percent ?? 0 });
    default: return undefined;
  }
}

function radiusText(t: TFunction, radiusM: number): string {
  const key = `radius_${String(radiusM)}`;
  return Object.hasOwn(fr.proposal.dvf, key) ? t(`proposal.dvf.${key as 'radius_500'}`) : metres(radiusM);
}

/** #11 §5.5: the suggestion, its basis and the sales behind it: the server's figures, formatted only. Nothing but the amount is edited. */
export function DvfSuggestionPreview({ preview, original }: { preview: unknown; original: unknown }) {
  const { t } = useTranslation();
  const d = asDvf(original).dvf;
  const current = (preview as { current?: unknown }).current;
  const level = Object.hasOwn(fr.proposal.dvf.level, d.confidence) ? t(`proposal.dvf.level.${d.confidence as 'good'}`) : d.confidence;
  const reasons = d.reasons.map((r) => reasonText(t, r)).filter((x): x is string => !!x);
  const basis = { count: d.count, radius: radiusText(t, d.radiusM), since: d.since ? monthText(d.since.slice(0, 7)) : '' };
  const rows = d.comparables.map((c, i) => ({ ...c, key: String(i) }));
  return (
    <div className="space-y-3">
      <p className="text-lg font-medium">{t('proposal.dvf.range', { value: eur(d.value), low: eur(d.low), high: eur(d.high) })}</p>
      <div>
        <p>{t('proposal.dvf.confidence', { level })}</p>
        {reasons.length > 0 ? <ul className="list-disc pl-5 text-sm text-muted-foreground">{reasons.map((r) => <li key={r}>{r}</li>)}</ul> : null}
      </div>
      <p>{d.since ? t('proposal.dvf.basis', basis) : t('proposal.dvf.basis_all', basis)}</p>
      <p className="flex items-center gap-1">
        {t('proposal.dvf.surface', { surface: plain(d.surfaceM2), perM2: eur(d.medianPerM2) })}
        <InfoTip label={t('proposal.dvf.median_label')}>{t('proposal.dvf.median_tip')}</InfoTip>
      </p>
      <p>{t('proposal.dvf.newest', { date: formatLocalDate(d.newestSale) })}</p>
      <p className="text-sm text-muted-foreground">{t('proposal.dvf.lag')}</p>
      {d.discarded > 0 ? <p className="text-sm text-muted-foreground">{t('proposal.dvf.discarded', { count: d.discarded })}</p> : null}
      {/* Up to 100 sales: the table scrolls inside its own box. */}
      <div className="max-h-96 overflow-y-auto" tabIndex={0} role="region" aria-label={t('proposal.dvf.table')}>
        <SortableTable caption={t('proposal.dvf.table')} rows={rows} rowKey={(r) => r.key} initialSort={{ id: 'distance', desc: false }}
          columns={[
            { id: 'date', header: t('proposal.dvf.date'), cell: (r) => formatLocalDate(r.soldOn, 'short'), sort: (r) => r.soldOn },
            { id: 'surface', header: t('proposal.dvf.surface_column'), cell: (r) => `${plain(r.surfaceM2)} m²`, sort: (r) => toPlot(r.surfaceM2), align: 'end' },
            { id: 'rooms', header: t('proposal.dvf.rooms'), cell: (r) => r.rooms ?? '—', sort: (r) => r.rooms ?? Number.NaN, align: 'end' },
            { id: 'price', header: t('proposal.dvf.price'), cell: (r) => eur(r.price), sort: (r) => toPlot(r.price), align: 'end' },
            { id: 'per_m2', header: t('proposal.dvf.per_m2'), cell: (r) => eur(r.pricePerM2), sort: (r) => toPlot(r.pricePerM2), align: 'end' },
            { id: 'distance', header: t('proposal.dvf.distance'), cell: (r) => metres(r.distanceM), sort: (r) => r.distanceM, align: 'end' },
          ]}
          mobile={(r) => (
            <div className="text-sm">
              {[formatLocalDate(r.soldOn, 'short'), `${plain(r.surfaceM2)} m²`, r.rooms === null ? '—' : String(r.rooms), eur(r.price), eur(r.pricePerM2), metres(r.distanceM)].join(' · ')}
            </div>
          )} />
      </div>
      {d.count > d.comparables.length ? <p className="text-sm text-muted-foreground">{t('proposal.dvf.listed', { listed: d.comparables.length, count: d.count })}</p> : null}
      <ValueComparison preview={preview} />
      {current ? <p>{t('proposal.dvf.replaces')}</p> : null}
    </div>
  );
}

function DvfFields({ form }: { form: UseFormReturn<FieldValues>; original: unknown; preview: unknown }) {
  const { t } = useTranslation();
  return (
    <Field label={t('proposal.edit.amount', { currency: 'EUR' })} error={errorOf(form, 'amount')}>
      {(c) => <Input inputMode="decimal" {...c} {...form.register('amount')} />}
    </Field>
  );
}

export const dvfSuggestion: KindUi = {
  label: 'proposals.kind.dvf_suggestion',
  summary: (t, p) => t('proposals.summary.dvf_suggestion', {
    name: p.targetName ?? t('proposals.unknown_target'), amount: formatMoney(asDvf(p.editedPayload ?? p.payload).amount),
  }),
  Preview: DvfSuggestionPreview,
  schema: (t) => valueSchema(t).pick({ amount: true }),
  toForm: (original) => ({ amount: toFieldAmount(trimAmount(asDvf(original).amount.amount)) }),
  // The date and the sales are the server's: only the amount goes back, with the block as it was shown.
  toPayload: (values, original) => {
    const o = asDvf(original);
    const typed = values.amount as string;
    return sameAmount(typed, o.amount.amount) ? null : { ...o, amount: { amount: wireAmount(typed), currency: 'EUR' } };
  },
  field: (path) => (path.startsWith('payload.amount') ? 'amount' : undefined),
  refusal: (t, problem) => dvfRefusal(t, problem.code ?? undefined),
  Fields: DvfFields,
  link: (p) => ({ to: '/properties/$id', params: { id: p.targetItemId ?? '' } }),
};
