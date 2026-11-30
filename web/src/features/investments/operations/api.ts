import type { TFunction } from 'i18next';
import { useQueryClient } from '@tanstack/react-query';
import { useApi } from '@/api/ApiProvider';
import type { Api } from '@/api/client';
import { ProblemError, toProblem, type Problem } from '@/api/errors';
import { bankErrorText, CATEGORY_RULE_APPLY, CATEGORY_RULES, STATEMENTS, TRANSACTION_CATEGORY, TRANSACTIONS, TRANSACTIONS_CATEGORY, type BankTransactionPage, type StatementImport } from '@/api/banking';
import '@/locales/banks';

/** The lines of an envelope's bank account and its cards, newest first, 50 a page; `from`/`to` (ISO, or absent) bound the period. */
export function useTransactions(envelopeId: string, from?: string, to?: string) {
  const { $api } = useApi();
  // Through openapi-react-query, as the initial bundle already does: a direct `useInfiniteQuery` here splits react-query's core into a chunk of its own (+1 kB).
  return $api.useInfiniteQuery('get', TRANSACTIONS, { params: { path: { envelopeId }, query: { from, to } } }, {
    pageParamName: 'page',
    initialPageParam: 1,
    getNextPageParam: (last: BankTransactionPage, pages: BankTransactionPage[]) => (last.hasMore ? pages.length + 1 : undefined),
  });
}

/**
 * One statement file as `multipart/form-data` (as a document upload: the client keeps the CSRF header, the browser writes the
 * boundary). `confirm: false` previews, writing nothing; the same file is sent again with `confirm: true`. `accountId` is an account the preview
 * offered (#832). A refusal is thrown as a `ProblemError`.
 */
export async function importStatement(
  fetchClient: Api['fetchClient'], file: File, fields: { envelopeId?: string; accountId?: string; confirm: boolean; keepProbablyKnown: boolean },
): Promise<StatementImport> {
  const body = new FormData();
  body.append('file', file);
  if (fields.envelopeId) body.append('envelopeId', fields.envelopeId);
  if (fields.accountId) body.append('accountId', fields.accountId);
  body.append('confirm', String(fields.confirm));
  body.append('keepProbablyKnown', String(fields.keepProbablyKnown));
  const { data, error } = await fetchClient.POST(STATEMENTS, { body: body as never });
  if (error !== undefined || !data) throw new ProblemError(toProblem(error));
  return data;
}

/** A refused statement in French: `line` rides on `banking.file_malformed` when the reader knows it. */
export function statementErrorText(t: TFunction, problem: Problem & { line?: number }): string {
  if (problem.code === 'banking.file_malformed' && problem.line !== undefined) return t('banks.error.banking_file_malformed_line', { line: problem.line });
  if (problem.status === 413) return t('banks.error.banking_file_too_large');
  return bankErrorText(t, problem.code ?? '', t('banks.import.failed'));
}

const LINK = '/api/v1/banking/transactions/{id}/link' as const;
const UNLINK = '/api/v1/banking/transactions/{id}/unlink' as const;
const NOTE = '/api/v1/banking/transactions/{id}/note' as const;
const SPLIT = '/api/v1/banking/transactions/{id}/split' as const;
const IGNORE = '/api/v1/banking/transactions/{id}/ignore' as const;

/** Refreshes every banking list: a receipt attached through the documents routes changes the line's `documents`. */
export function useRefreshLines() {
  const queryClient = useQueryClient();
  return () => { void queryClient.invalidateQueries({ predicate: (q) => typeof q.queryKey[1] === 'string' && q.queryKey[1].startsWith('/api/v1/banking/') }); };
}

/** « Relier », « Délier », « Ignorer » and « Note », « Découper » and « Annuler le découpage », « Catégoriser » (one line or several, a hand choice, or back to Nid's, and the rule it may offer) on a line; each refreshes every line list, the candidates and the proposals. */
export function useLineActions() {
  const { $api } = useApi();
  const queryClient = useQueryClient();
  // Not returned: `mutate` would wait for the refetch, and a row that left the list has unmounted by then (its callbacks would be lost).
  const onSuccess = () => { void queryClient.invalidateQueries({
    predicate: (q) => typeof q.queryKey[1] === 'string' && (q.queryKey[1].startsWith('/api/v1/banking/') || q.queryKey[1].startsWith('/api/v1/core/proposals')),
  }); };
  return { link: $api.useMutation('post', LINK, { onSuccess }), unlink: $api.useMutation('post', UNLINK, { onSuccess }), ignore: $api.useMutation('post', IGNORE, { onSuccess }),
    categorise: $api.useMutation('put', TRANSACTION_CATEGORY, { onSuccess }), categoriseMany: $api.useMutation('post', TRANSACTIONS_CATEGORY, { onSuccess }),
    resetCategory: $api.useMutation('delete', TRANSACTION_CATEGORY, { onSuccess }),
    createRule: $api.useMutation('post', CATEGORY_RULES, { onSuccess }), applyRule: $api.useMutation('post', CATEGORY_RULE_APPLY, { onSuccess }),
    setNote: $api.useMutation('put', NOTE, { onSuccess }), split: $api.useMutation('put', SPLIT, { onSuccess }), unsplit: $api.useMutation('delete', SPLIT, { onSuccess }) };
}
