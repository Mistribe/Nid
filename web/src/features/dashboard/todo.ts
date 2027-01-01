import type { DashboardTodo } from '@/api/dashboard';

/** Stale and missing values are the month's routine; an income gap is a different job (« Renseigner la suite »), and an SCI is updated on its own page. */
export const isRoutineTodo = (row: DashboardTodo) => (row.kind === 'stale_value' || row.kind === 'no_value') && row.module !== 'companies';
export const staleCompanies = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'stale_value' && row.module === 'companies');
export const incomeGaps = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'income.gap_soon');
/** #716: a rent still unpaid past the grace, one row per property. */
export const rentArrears = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'realestate.rent_arrears');
