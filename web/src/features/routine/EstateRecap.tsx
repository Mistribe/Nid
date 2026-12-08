import { useTranslation } from 'react-i18next';
import { formatLocalDate } from '@/components/LocalDate';
import { formatMoney } from '@/components/Money';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { categoryText } from '../properties/format';
import type { EstateRecap } from './api';
import '@/locales/routine';

/** The facts the properties' part recorded, as its undo takes them. */
export const estateFacts = (recap: EstateRecap) => recap.lines.flatMap((l) => [
  ...(l.valuationId ? [{ property: l.property, valuationId: l.valuationId }] : []),
  ...l.flows.map((f) => ({ property: l.property, flowId: f.flowId })),
]);

/** Spec 3E2 §3: what was recorded, property by property. */
export function EstateRecapTable({ recap }: { recap: EstateRecap }) {
  const { t } = useTranslation();
  return (
    <Table aria-label={t('routine_estate.recap')}>
      <TableHeader>
        <TableRow>
          <TableHead scope="col">{t('routine_estate.col_property')}</TableHead>
          <TableHead scope="col" className="text-right">{t('routine_estate.col_estimate')}</TableHead>
          <TableHead scope="col">{t('routine_estate.col_flows')}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {recap.lines.map((l) => (
          <TableRow key={l.property}>
            <TableHead scope="row" className="font-normal">{l.name}</TableHead>
            <TableCell className="text-right tabular-nums">{l.estimate ? formatMoney({ amount: l.estimate, currency: l.currency }) : null}</TableCell>
            <TableCell>
              <ul>
                {l.flows.map((f) => (
                  <li key={f.flowId}>
                    {t('routine_estate.flow', {
                      category: categoryText(t, f.category), amount: formatMoney({ amount: f.amount, currency: l.currency }), date: formatLocalDate(f.occurredOn),
                    })}
                  </li>
                ))}
              </ul>
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}
