import { useApi } from '@/api/ApiProvider';
import { CHILDCARE } from '@/api/childcare';

/** #19: an arrangement with the month's statement to prepare, and how many older ones are late. */
export type ChildcareTodo = { id: string; name: string; due: boolean; late: number };

/** The reader's own arrangements, closed ones too: the month one ends in is still to prepare (decision 18). */
export function useChildcareTodo(on: string, enabled: boolean) {
  const { $api } = useApi();
  const answer = $api.useQuery('get', CHILDCARE, { params: { query: { scope: 'me', closed: true } } }, { enabled });
  const month = on.slice(0, 7);
  const todo: ChildcareTodo[] = (answer.data?.items ?? []).filter((c) => c.canWrite)
    .map((c) => ({ id: c.id, name: c.name, due: c.toPrepare.includes(month), late: c.toPrepare.filter((x) => x < month).length }))
    .filter((c) => c.due || c.late > 0);
  return { todo, error: answer.error };
}
