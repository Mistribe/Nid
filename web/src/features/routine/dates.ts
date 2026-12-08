/** The last day of the month `delta` months from `on`'s (yyyy-mm-dd), never after `today`: the routine closes a month at its end. */
export function shiftMonth(on: string, delta: number, today: string): string {
  const [year = 0, month = 1] = on.split('-').map(Number);
  const last = new Date(Date.UTC(year, month + delta, 0)).toISOString().slice(0, 10);
  return last > today ? today : last;
}

/** 2E2 decision 1: the last day of the month before `today`'s (yyyy-mm-dd), as the statements are dated. */
export const defaultRoutineDate = (today: string): string => shiftMonth(today, -1, today);
