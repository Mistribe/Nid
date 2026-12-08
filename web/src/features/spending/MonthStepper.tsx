import { useNavigate, useSearch } from '@tanstack/react-router';
import type { SpendingSearch } from '@/app/router';
import { MonthStepper as Stepper } from '@/components/page/MonthStepper';
import { daysIn, shiftMonth } from '@/features/calendar/calendarDates';
import type { RootSearch } from '@/lib/search';
import { todayIso } from '@/lib/today';
import '@/locales/spending';

/** The month shown (`?month=`, the current one when absent or not yet past) and the period (`?period=12m`), and how to change them. */
export function useMonth() {
  const navigate = useNavigate();
  const search: RootSearch & SpendingSearch = useSearch({ strict: false });
  const current = todayIso().slice(0, 7);
  const month = search.month && search.month < current ? search.month : current;
  const set = (patch: SpendingSearch) =>
    void navigate({ from: '/spending', to: '/spending', replace: true, resetScroll: false, search: (prev: RootSearch & SpendingSearch) => ({ ...prev, ...patch }) });
  // Another month starts on the Opérations tab's first page.
  const go = (by: number) => { const next = shiftMonth(month, by); set({ month: next >= current ? undefined : next, page: undefined }); };
  return { search, current, month, year: search.period === '12m', set, go };
}

/** A month's first and last days, `yyyy-mm-dd`. */
export function monthDays(month: string) {
  return { from: `${month}-01`, to: `${month}-${daysIn(Number(month.slice(0, 4)), Number(month.slice(5, 7)))}` };
}

/** The month stepper of Dépenses' header: the overview's and the Opérations tab's. */
export function MonthStepper() {
  const { current, month, go } = useMonth();
  return <Stepper month={month} last={month === current} onGo={go} />;
}
