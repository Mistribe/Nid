import type { DashboardTodo } from '@/api/dashboard';

const isValueTodo = (row: DashboardTodo) => row.kind === 'stale_value' || row.kind === 'no_value';
/** An SCI and an other asset are updated on their own page: the routine does not hold them. */
export const isRoutineModule = (module: string) => module !== 'companies' && module !== 'assets';
/** Stale and missing values are the month's routine; an income gap is a different job (« Renseigner la suite »). */
export const isRoutineTodo = (row: DashboardTodo) => isValueTodo(row) && isRoutineModule(row.module);
export const assetsToUpdate = (todo: readonly DashboardTodo[]) => todo.filter((row) => isValueTodo(row) && row.module === 'assets');
export const staleCompanies = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'stale_value' && row.module === 'companies');
export const incomeGaps = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'income.gap_soon');
/** #716: a rent still unpaid past the grace, one row per property. */
export const rentArrears = (todo: readonly DashboardTodo[]) => todo.filter((row) => row.kind === 'realestate.rent_arrears');
