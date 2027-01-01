import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { Archive } from 'lucide-react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { invalidateLoans } from '@/api/loans';
import { invalidateProperties } from '@/api/properties';
import { formatLocalDate } from '@/components/LocalDate';
import { presentConflict } from '@/components/form/fieldErrors';
import '@/locales/archiving';

export const PROPERTY_ARCHIVE = '/api/v1/realestate/properties/{id}/archive' as const;
export const LOAN_ARCHIVE = '/api/v1/realestate/loans/{id}/archive' as const;
const PROPERTY_UNARCHIVE = '/api/v1/realestate/properties/{id}/unarchive' as const;
const LOAN_UNARCHIVE = '/api/v1/realestate/loans/{id}/unarchive' as const;

/** A property and its loans show each other's figures: archiving either refreshes both. */
export const invalidateArchived = (queryClient: QueryClient) => Promise.all([invalidateProperties(queryClient), invalidateLoans(queryClient)]).then(() => undefined);

export function useUnarchive(kind: 'property' | 'loan', id: string) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const outcome = {
    onSuccess: () => { void invalidateArchived(queryClient); toast.success(t(kind === 'loan' ? 'archiving.undone_loan' : 'archiving.undone')); },
    onError: (error: unknown) => { toast.error(presentConflict(t, error).detail ?? t('archiving.undo_failed')); },
  };
  const property = $api.useMutation('post', PROPERTY_UNARCHIVE, outcome);
  const loan = $api.useMutation('post', LOAN_UNARCHIVE, outcome);
  const undo = kind === 'loan' ? loan : property;
  return () => { if (!undo.isPending) undo.mutate({ params: { path: { id } } }); };
}

/** In a list or a title: an icon and a word. */
export function ArchivedMark() {
  const { t } = useTranslation();
  return <span className="inline-flex items-center gap-1 text-sm text-muted-foreground"><Archive aria-hidden="true" className="size-4" />{t('archiving.mark')}</span>;
}

/** On an archived item's page, in place of « read only »: since when, and the way back for who may change it. */
export function ArchivedNote({ on, canArchive }: { on: string; canArchive: boolean }) {
  const { t } = useTranslation();
  return <p>{t(canArchive ? 'archiving.since_editable' : 'archiving.since', { date: formatLocalDate(on) })}</p>;
}
