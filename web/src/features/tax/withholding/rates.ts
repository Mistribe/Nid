import { useQueryClient } from '@tanstack/react-query';
import { useApi } from '@/api/ApiProvider';
import { toProblem } from '@/api/errors';
import { invalidateIncome } from '@/api/income';
import { TAX, TAX_WITHHOLDING, type TaxEstimate, type WithholdingRateChange } from '@/api/tax';

export const ORIGINS = ['modulation', 'administration'] as const;
export const MONTHS = [1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12] as const;

/** `5` → « mai ». */
export const monthText = (month: number) =>
  new Intl.DateTimeFormat('fr-FR', { month: 'long', timeZone: 'UTC' }).format(new Date(Date.UTC(2000, month - 1, 1)));

/** Sends the year's whole list of rates, pinned to the version it was read at; the reads it feeds (estimate, salary pages) start afresh. */
export function useSaveRates(estimate: TaxEstimate, scope: 'me' | 'household') {
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const refresh = () => queryClient.invalidateQueries({ queryKey: ['get', TAX] });
  const save = $api.useMutation('put', TAX_WITHHOLDING);
  return {
    isPending: save.isPending, error: save.error, reset: save.reset, refresh,
    send: (changes: WithholdingRateChange[], onSuccess: () => void) => save.mutate({
      params: { path: { year: estimate.year }, query: { scope } }, body: { changes, version: estimate.appliedRates?.version ?? null },
    }, {
      onSuccess: () => { void refresh(); void invalidateIncome(queryClient); onSuccess(); },
      // The other adult saved meanwhile: the list and its version come back, so sending again adds to theirs.
      onError: (error) => { if (toProblem(error).status === 409) void refresh(); },
    }),
  };
}
