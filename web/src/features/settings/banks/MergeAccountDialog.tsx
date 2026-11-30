import { useQueryClient } from '@tanstack/react-query';
import { useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { toProblem, type Problem } from '@/api/errors';
import { FormDialog } from '@/components/FormDialog';
import { Field } from '@/components/form/Field';
import { SelectField } from '@/components/form/SelectField';
import { InfoTip } from '@/components/InfoTip';
import { SwitchField } from '@/components/page/SwitchField';
import { Button } from '@/components/ui/button';
import { ACCOUNT_MERGE, accountLabel, bankErrorText, maskedIban, type AccountMerge, type BankAccount } from '@/api/banking';
import '@/locales/banks';

/**
 * #873: « Fusionner dans un autre compte », on an account fed by statement files alone. The server offers the accounts it may go into;
 * picking one previews what moves (nothing written), then « Fusionner » moves the lines and deletes this account.
 */
export default function MergeAccountDialog({ account, onClose, onDone }: {
  account: BankAccount; onClose: () => void; onDone: (message: string) => void;
}) {
  const { t } = useTranslation();
  const { fetchClient } = useApi();
  const queryClient = useQueryClient();
  const [offered, setOffered] = useState<AccountMerge['accounts'] | null>(null);
  const [into, setInto] = useState('');
  const [preview, setPreview] = useState<AccountMerge | null>(null);
  const [keep, setKeep] = useState(false);
  const [problem, setProblem] = useState<Problem | null>(null);
  const [pending, setPending] = useState(false);
  // The account picked now: an answer about another one (picked while it was read) is dropped.
  const picked = useRef('');

  const send = async (target: string, confirm: boolean) => {
    setProblem(null);
    setPending(true);
    try {
      const { data, error } = await fetchClient.POST(ACCOUNT_MERGE, {
        params: { path: { id: account.id } }, body: { intoAccountId: target || null, confirm, keepProbablyKnown: confirm && keep },
      });
      if (picked.current !== target) return null;
      if (error !== undefined || !data) { setProblem(toProblem(error)); return null; }
      return data;
    } catch (error) {
      if (picked.current === target) setProblem(toProblem(error));
      return null;
    } finally {
      setPending(false);
    }
  };

  useEffect(() => {
    void send('', false).then((answer) => { if (answer) setOffered(answer.accounts); });
    // Once, when the dialog opens.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  const choose = (next: string) => {
    picked.current = next;
    setInto(next);
    setKeep(false);
    setPreview(null);
    if (next) void send(next, false).then(setPreview);
  };

  const merge = async (done: (message?: string) => void) => {
    const answer = await send(into, true);
    if (!answer?.written) return;
    // The lines, the accounts and the rules changed hands.
    void queryClient.invalidateQueries({ predicate: (q) => typeof q.queryKey[1] === 'string' && q.queryKey[1].startsWith('/api/v1/banking/') });
    done(t('banks.merge.done', { count: answer.movedCount }));
  };

  return (
    <FormDialog title={t('banks.merge.title', { name: accountLabel(t, account) })} onClose={onClose} onDone={onDone}>
      {({ titleId, done }) => (
        <form aria-labelledby={titleId} noValidate className="space-y-4" onSubmit={(event) => { event.preventDefault(); event.stopPropagation(); void merge(done); }}>
          <p className="text-sm text-muted-foreground">
            {t('banks.merge.intro')}
            <InfoTip label={t('banks.merge.tip_label')}>{t('banks.merge.tip')}</InfoTip>
          </p>
          {problem ? <p role="alert" className="text-sm text-destructive">{bankErrorText(t, problem.code ?? '', t('banks.merge.failed'))}</p> : null}
          {offered && offered.length === 0 ? <p>{t('banks.merge.none')}</p> : null}
          {offered && offered.length > 0 ? (
            <Field label={t('banks.merge.into')}>
              {(control) => (
                <SelectField {...control} value={into} disabled={pending} placeholder={t('banks.merge.pick')} onValueChange={choose}
                  options={offered.map((a) => ({ value: a.id, label: a.ibanMasked ? `${a.name} · ${maskedIban(a.ibanMasked)}` : a.name }))} />
              )}
            </Field>
          ) : null}
          {/* Always on the page, empty at first: a live region added with its first message is not announced. */}
          <div aria-live="polite" className="text-sm">
            {preview ? <p>{[
              t('banks.merge.moved', { count: preview.movedCount }),
              t('banks.merge.known', { count: preview.knownCount }),
              t('banks.merge.probable', { count: preview.probablyKnownCount }),
            ].join(', ')}</p> : null}
          </div>
          {preview && preview.probablyKnownCount > 0 ? (
            <SwitchField label={t('banks.merge.keep')} hint={t('banks.import.keep_hint')} checked={keep} onCheckedChange={setKeep} />
          ) : null}
          <div className="flex justify-end gap-2">
            <Button type="button" variant="outline" onClick={() => done()}>{t('common.cancel')}</Button>
            <Button type="submit" disabled={!preview || pending}>{t('banks.merge.submit')}</Button>
          </div>
        </form>
      )}
    </FormDialog>
  );
}
