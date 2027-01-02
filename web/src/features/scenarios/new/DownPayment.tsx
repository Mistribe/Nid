import { keepPreviousData } from '@tanstack/react-query';
import { useFormContext, useWatch } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { formatMoney, Money } from '@/components/Money';
import { StatLine } from '@/components/page/StatLine';
import { AMOUNT, ISO_DATE, toWireAmount } from '@/lib/amount';
import { useDebounced } from '@/lib/useDebounced';
import { SCENARIO_FUNDING, type FundingSummary, type FundingSummaryBody } from '../api';
import type { ScenarioDraft } from './ScenarioFields';
import '@/locales/scenarios';

/** An amount still being typed (empty, « 12, ») counts for 0: the total follows the other fields meanwhile. */
const typedAmount = (text: string) => {
  const amount = toWireAmount(text);
  return AMOUNT.test(amount) ? amount : '0';
};

/** What the down payment reads of the draft; a sale counts from its property, date and price on. */
function toFunding(d: Pick<ScenarioDraft, 'price' | 'notaryFees' | 'agencyFees' | 'otherCosts' | 'funding' | 'sale' | 'loans'>, scope: 'me' | 'household'): FundingSummaryBody {
  const { sale } = d;
  return {
    scope,
    costs: [d.price, d.notaryFees, d.agencyFees, d.otherCosts, ...d.loans.flatMap((l) => [l.fileFees, l.guaranteeFees])].map(typedAmount),
    envelopes: d.funding.map((f) => typedAmount(f.amount)),
    sale: sale?.property && ISO_DATE.test(sale.saleOn) && AMOUNT.test(toWireAmount(sale.price)) ? {
      property: sale.property, saleOn: sale.saleOn, price: toWireAmount(sale.price),
      agencyFees: typedAmount(sale.agencyFees), penalties: typedAmount(sale.penalties),
    } : null,
  };
}

/** The server's down payment for the form as typed, 300 ms after the last change: the simulation answers nothing before the loans are in. */
function useFunding(scope: 'me' | 'household'): FundingSummary | undefined {
  const { $api } = useApi();
  const { control } = useFormContext<ScenarioDraft>();
  const [price, notaryFees, agencyFees, otherCosts, funding, sale, loans] = useWatch({
    control, name: ['price', 'notaryFees', 'agencyFees', 'otherCosts', 'funding', 'sale', 'loans'],
  });
  const body = useDebounced(JSON.stringify(toFunding({ price, notaryFees, agencyFees, otherCosts, funding, sale, loans }, scope)), 300);
  return $api.useQuery('post', SCENARIO_FUNDING, { body: JSON.parse(body) as FundingSummaryBody }, { placeholderData: keepPreviousData, retry: false }).data;
}

/** The down payment's total as its lines are typed, and at the loans the reminder of it with what is left to borrow. */
export function DownPayment({ scope, toBorrow = false }: { scope: 'me' | 'household'; toBorrow?: boolean }) {
  const { t } = useTranslation();
  const funding = useFunding(scope);
  const figure = (value: FundingSummary['cost'] | undefined) => (value ? <Money value={value} /> : t('scenarios.dash'));
  const total = {
    label: t('scenarios.form.down_payment_total'), value: figure(funding?.downPayment),
    hint: funding && funding.fromSale.amount !== '0.00' ? t('scenarios.form.down_payment_from_sale', { amount: formatMoney(funding.fromSale) }) : undefined,
  };
  return (
    <div role="status" className="rounded-md bg-muted/50 p-3">
      <StatLine items={toBorrow ? [
        { label: t('scenarios.form.purchase_cost'), value: figure(funding?.cost), hint: t('scenarios.form.purchase_cost_hint') },
        total,
        { label: t('scenarios.form.to_borrow'), value: figure(funding?.toBorrow) },
      ] : [total]} />
    </div>
  );
}
