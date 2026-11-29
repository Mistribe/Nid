import { useQueryClient } from '@tanstack/react-query';
import { useRef, useState, type RefObject } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { aiProblem, CAPABILITIES, CLOUD, CLOUD_DISABLE, CLOUD_ENABLE, CLOUD_KEY, fieldError, type CloudProfile } from '@/api/ai';
import { ConfirmAction, ConfirmFromMenu } from '@/components/ConfirmAction';
import { Field } from '@/components/form/Field';
import { PasswordInput } from '@/components/form/PasswordInput';
import { InfoTip } from '@/components/InfoTip';
import { formatLocalDate } from '@/components/LocalDate';
import { ModalDialog } from '@/components/ModalDialog';
import { SwitchField } from '@/components/page/SwitchField';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import '@/locales/ai';
import { sameTerms, type CloudProvider } from './cloudProviders';

/**
 * A cloud provider (docs/ingestion/llm-providers.md §4, §10): what its terms say, its one key, then a switch per model, each
 * confirmed. Without a key there is nothing to enable, so no switch.
 */
export function ProviderDialog({ provider, region, onClose }: { provider: CloudProvider; region: string | null; onClose: () => void }) {
  const { t } = useTranslation();
  const name = t(`ai.cloud.provider.${provider.id}` as 'ai.cloud.provider.anthropic', { defaultValue: provider.id });
  const shared = sameTerms(provider.profiles);
  const keyBlock = useRef<HTMLDivElement>(null);
  return (
    <ModalDialog title={name} onClose={onClose} initialFocus={keyBlock}>
      {() => (
        <div className="space-y-4">
          {shared ? <Terms profile={provider.profiles[0]!} /> : null}
          {provider.id === 'gemini' ? <p className="text-sm text-muted-foreground">{t('ai.cloud.gemini_paid')}</p> : null}
          {provider.id === 'typesafe' ? <p className="text-sm text-muted-foreground">{t('ai.cloud.typesafe_us')}</p> : null}
          <ProviderKey provider={provider} name={name} blockRef={keyBlock} />
          {region === null ? <p className="border-t pt-4 text-sm">{t('ai.reason.region_unset')}</p>
            : provider.keyHint ? provider.profiles.map((p) => <ProfileSwitch key={p.id} profile={p} provider={name} terms={!shared} />)
            : shared ? null : provider.profiles.map((p) => (
              <div key={p.id} className="space-y-2 border-t pt-4"><p className="text-sm font-medium">{p.model}</p><Terms profile={p} /></div>
            ))}
          <div className="flex justify-end"><Button type="button" variant="outline" onClick={onClose}>{t('ai.cloud.close')}</Button></div>
        </div>
      )}
    </ModalDialog>
  );
}

function Terms({ profile: p }: { profile: CloudProfile }) {
  const { t } = useTranslation();
  return (
    <ul className="space-y-0.5 text-sm text-muted-foreground">
      <li>{t(p.trainsOnData ? 'ai.cloud.trains' : 'ai.cloud.no_training')}</li>
      <li className="flex items-center gap-1.5">
        {/* #812: null when its terms do not say. */}
        {t(p.humanReview == null ? 'ai.cloud.human_review_unknown' : p.humanReview ? 'ai.cloud.human_review' : 'ai.cloud.no_human_review')}
        <InfoTip label={t('ai.cloud.human_review_label')}>{t('ai.cloud.human_review_tip')}</InfoTip>
      </li>
      {p.retentionDays != null ? <li>{t('ai.cloud.retention', { count: p.retentionDays })}</li> : null}
      <li>
        {t('ai.cloud.reviewed', { date: formatLocalDate(p.reviewedOn) })}{' '}
        <a href={p.termsUrl} target="_blank" rel="noreferrer" className="font-medium text-foreground underline underline-offset-4">{t('ai.cloud.terms')}</a>
      </li>
      {p.reviewDue ? <li className="text-status-warning-text">{t('ai.cloud.review_due')}</li> : null}
    </ul>
  );
}

/** What changes with the cloud settings: the profiles themselves and what the uses may do. */
function useRefreshCloud() {
  const queryClient = useQueryClient();
  return () => Promise.all([CLOUD, CAPABILITIES].map((path) => queryClient.invalidateQueries({ queryKey: ['get', path] })));
}

/** A provider's key: typed once, sent once, stored encrypted; only its last four characters come back. */
function ProviderKey({ provider, name, blockRef }: { provider: CloudProvider; name: string; blockRef: RefObject<HTMLDivElement | null> }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const refresh = useRefreshCloud();
  const [key, setKey] = useState('');
  const [replacing, setReplacing] = useState(false);
  const save = $api.useMutation('put', CLOUD_KEY);
  const revoke = $api.useMutation('delete', CLOUD_KEY, { onSuccess: () => { toast.success(t('ai.cloud.key_revoked')); void refresh(); } });
  const path = { params: { path: { provider: provider.id } } };
  const keyError = fieldError(t, save.error, 'key', t('ai.cloud.key_required'));

  return (
    // Takes the focus when the dialog opens, and once the key is saved: the form that had it is gone.
    <div ref={blockRef} role="group" aria-label={t('ai.cloud.key_group')} tabIndex={-1} className="space-y-3 border-t pt-4 outline-none">
      {save.error && !keyError ? <ProblemMessage problem={aiProblem(t, save.error)} /> : null}
      {revoke.error ? <ProblemMessage problem={aiProblem(t, revoke.error)} /> : null}
      {provider.keyHint && !replacing ? (
        <div className="flex flex-wrap items-center justify-between gap-2">
          <p className="text-sm">{t('ai.cloud.key_hint', { hint: provider.keyHint })}</p>
          <div className="flex flex-wrap gap-2">
            <Button type="button" variant="outline" size="sm" onClick={() => setReplacing(true)}>{t('ai.cloud.replace_key')}</Button>
            <ConfirmAction label={t('ai.cloud.revoke_key')} confirmation={t('ai.cloud.revoke_key_confirm', { name })} pending={revoke.isPending}
              onConfirm={() => revoke.mutate(path)} />
          </div>
        </div>
      ) : (
        <form noValidate className="space-y-3" onSubmit={(event) => {
          event.preventDefault();
          event.stopPropagation();
          save.mutate({ ...path, body: { key } }, {
            onSuccess: () => {
              setKey('');
              toast.success(t('ai.cloud.key_saved'));
              void refresh().then(() => {
                setReplacing(false);
                requestAnimationFrame(() => blockRef.current?.focus());
              });
            },
          });
        }}>
          <Field label={t('ai.cloud.key')} hint={t('ai.cloud.key_hint_text')} error={keyError}>
            {(c) => <PasswordInput {...c} autoComplete="new-password" value={key} onChange={(e) => setKey(e.target.value)} spellCheck={false} />}
          </Field>
          <div className="flex flex-wrap justify-end gap-2">
            {replacing ? <Button type="button" variant="outline" onClick={() => { setKey(''); setReplacing(false); }}>{t('common.cancel')}</Button> : null}
            <Button type="submit" disabled={save.isPending}>{t('ai.cloud.save_key')}</Button>
          </div>
        </form>
      )}
    </div>
  );
}

/** A model of the provider: what it serves, and its switch, confirmed both ways. */
function ProfileSwitch({ profile: p, provider, terms }: { profile: CloudProfile; provider: string; terms: boolean }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const refresh = useRefreshCloud();
  const wrapper = useRef<HTMLDivElement>(null);
  const [asking, setAsking] = useState<boolean | null>(null);
  const done = (message: string) => ({ onSuccess: () => { toast.success(message); void refresh(); } });
  const enable = $api.useMutation('post', CLOUD_ENABLE, done(t('ai.cloud.enabled')));
  const disable = $api.useMutation('post', CLOUD_DISABLE, done(t('ai.cloud.disabled')));
  const name = t('ai.cloud.profile_name', { provider, model: p.model });
  const date = formatLocalDate(p.reviewedOn);
  const path = { params: { path: { id: p.id } } };
  const error = enable.error ?? disable.error;
  const serves = p.capabilities.map((c) => t(`ai.models.use.${c}` as 'ai.models.use.chat', { defaultValue: c })).join(', ');
  const hint = [p.model, t(p.tier === 'free' ? 'ai.cloud.tier_free' : 'ai.cloud.tier_paid'), p.suspended ? t('ai.cloud.suspended') : null].filter(Boolean).join(' · ');

  return (
    <div ref={wrapper} className="space-y-2 border-t pt-4">
      {error ? <ProblemMessage problem={aiProblem(t, error)} /> : null}
      {p.eligible || p.enabled ? <SwitchField label={serves} hint={hint} checked={p.enabled} onCheckedChange={setAsking} /> : (
        <>
          <p className="text-sm font-medium">{serves}</p>
          <p className="text-sm text-muted-foreground">{hint}</p>
          <p className="text-sm">{t('ai.reason.profile_not_eligible')}</p>
        </>
      )}
      {terms ? <Terms profile={p} /> : null}
      {asking !== null ? (
        <ConfirmFromMenu label={t(asking ? 'ai.cloud.enable' : 'ai.cloud.disable')} pending={enable.isPending || disable.isPending}
          confirmation={t(asking ? 'ai.cloud.enable_confirm' : 'ai.cloud.disable_confirm', { name, date })}
          returnFocus={{ current: wrapper.current?.querySelector<HTMLElement>('[role="switch"]') ?? null }}
          onClose={() => setAsking(null)}
          onConfirm={() => { if (asking) enable.mutate({ ...path, body: { termsReviewedOn: p.reviewedOn } }); else disable.mutate(path); }} />
      ) : null}
    </div>
  );
}
