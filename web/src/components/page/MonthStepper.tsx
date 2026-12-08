import { ChevronLeftIcon, ChevronRightIcon } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { monthText } from '@/components/LocalDate';
import { Button } from '@/components/ui/button';

/** An arrow at the end stays focusable (`aria-disabled`), as the year stepper's. */
const END = 'aria-disabled:cursor-default aria-disabled:opacity-50 aria-disabled:hover:bg-transparent';

/** A month (`yyyy-mm`) as ‹ septembre 2025 ›, for a page header: `onGo(-1)` or `onGo(1)`; `last` ends the way forward. */
export function MonthStepper({ month, last, onGo }: { month: string; last: boolean; onGo: (by: -1 | 1) => void }) {
  const { t } = useTranslation();
  return (
    <div role="group" aria-label={t('month_stepper.label')} data-header-control className="inline-flex items-center rounded-full border border-input">
      <Button type="button" variant="ghost" size="icon" aria-label={t('month_stepper.previous')} onClick={() => onGo(-1)}>
        <ChevronLeftIcon aria-hidden="true" />
      </Button>
      <span aria-live="polite" className="min-w-32 px-1 text-center tabular-nums first-letter:uppercase">{monthText(month)}</span>
      <Button type="button" variant="ghost" size="icon" aria-label={t('month_stepper.next')} aria-disabled={last || undefined} className={END}
        onClick={() => { if (!last) onGo(1); }}>
        <ChevronRightIcon aria-hidden="true" />
      </Button>
    </div>
  );
}
