import { useMutation, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { formatLocalDate } from '@/components/LocalDate';
import { formatMoney } from '@/components/Money';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from '@/components/ui/table';
import { Direction } from '@/components/Direction';
import { invalidateInvestments } from '@/api/investments';
import { invalidateProperties } from '@/api/properties';
import { ESTATE_ROUTINE, ESTATE_ROUTINE_UNDO, ROUTINE, ROUTINE_UNDO, type EstateRecap, type RoutineRecap } from './api';
import { EstateRecapTable, estateFacts } from './EstateRecap';

export const UNDO_MS = 10_000;

/** What one save of the routine recorded: each part's recap, null when it sent nothing. */
export type SavedRoutine = { envelopes: RoutineRecap | null; estate: EstateRecap | null };

/** The facts the envelopes' part recorded, as its undo takes them. */
export const envelopeFacts = (recap: RoutineRecap) =>
  recap.lines.map((l) => ({ envelopeId: l.envelope, valuationId: l.valuationId ?? null, flowId: l.flowId ?? null }));

/** Voids what a save recorded, both parts; the lists of the month are read again. */
export function useUndoRoutine() {
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const envelopes = $api.useMutation('post', ROUTINE_UNDO);
  const estate = $api.useMutation('post', ESTATE_ROUTINE_UNDO);
  return useMutation({
    mutationFn: async (saved: SavedRoutine) => {
      await Promise.all([
        saved.envelopes ? envelopes.mutateAsync({ body: { facts: envelopeFacts(saved.envelopes) } }) : null,
        saved.estate ? estate.mutateAsync({ body: { facts: estateFacts(saved.estate) } }) : null,
      ]);
    },
    onSettled: (_data, _error, saved) => {
      if (saved.envelopes) { void invalidateInvestments(queryClient); void queryClient.invalidateQueries({ queryKey: ['get', ROUTINE] }); }
      if (saved.estate) { void invalidateProperties(queryClient); void queryClient.invalidateQueries({ queryKey: ['get', ESTATE_ROUTINE] }); }
    },
  });
}

/** screens.md §5: the server's recap of one save; « Annuler » for 10 seconds voids everything it recorded. */
export function RoutineRecapPanel({ saved, onUndone }: { saved: SavedRoutine; onUndone: () => void }) {
  const { t } = useTranslation();
  const [canUndo, setCanUndo] = useState(true);
  const undo = useUndoRoutine();

  useEffect(() => {
    const timer = setTimeout(() => setCanUndo(false), UNDO_MS);
    return () => clearTimeout(timer);
  }, []);

  return (
    <div className="space-y-3">
      <div role="status" className="flex items-center gap-3">
        <span>{t('routine.saved')}</span>
        {canUndo || undo.isPending ? (
          <Button type="button" variant="outline" disabled={undo.isPending} onClick={() => undo.mutate(saved, { onSuccess: () => onUndone() })}>
            {t('routine.undo')}
          </Button>
        ) : null}
      </div>
      {undo.error ? <ProblemMessage problem={present(toProblem(undo.error))} /> : null}
      {saved.envelopes ? <EnvelopeRecapTable recap={saved.envelopes} /> : null}
      {saved.estate ? <EstateRecapTable recap={saved.estate} /> : null}
    </div>
  );
}

function EnvelopeRecapTable({ recap }: { recap: RoutineRecap }) {
  const { t } = useTranslation();
  return (
    <Table aria-label={t('routine.recap')}>
      <TableHeader>
        <TableRow>
          <TableHead scope="col">{t('routine.col_envelope')}</TableHead>
          <TableHead scope="col" className="text-right">{t('routine.col_value')}</TableHead>
          <TableHead scope="col" className="text-right">{t('routine.col_contributions')}</TableHead>
          <TableHead scope="col" className="text-right">{t('routine.col_gain')}</TableHead>
        </TableRow>
      </TableHeader>
      <TableBody>
        {recap.lines.map((l) => (
          <TableRow key={l.envelope}>
            <TableHead scope="row" className="font-normal">{l.name}</TableHead>
            <TableCell className="text-right tabular-nums">{l.value ? formatMoney(l.value) : null}</TableCell>
            <TableCell className="text-right tabular-nums">{formatMoney(l.contributions)}</TableCell>
            <TableCell className="text-right">
              {l.gain ? <Direction amount={l.gain} /> : <span className="text-muted-foreground">{t('routine.gain_unknown')}</span>}
              {l.previousAsOf ? <small className="block text-xs text-muted-foreground">{t('routine.since', { date: formatLocalDate(l.previousAsOf) })}</small> : null}
            </TableCell>
          </TableRow>
        ))}
      </TableBody>
    </Table>
  );
}
