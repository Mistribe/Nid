import { useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useRef, useState, type ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { AI_SETTINGS, aiProblem, BUDGET, CAPABILITIES, CLOUD, CLOUD_REGION } from '@/api/ai';
import { SelectField } from '@/components/form/SelectField';
import { Field } from '@/components/form/Field';
import { InfoTip } from '@/components/InfoTip';
import { Section } from '@/components/page/Section';
import { SortableTable } from '@/components/page/SortableTable';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import '@/locales/ai';
import { groupProviders, reaches, type CloudProvider } from './cloudProviders';
import { ProviderDialog } from './ProviderDialog';

/**
 * « Fournisseurs cloud » (#487, docs/ingestion/llm-providers.md §4, §10, §13): the providers Nid ships, one row each, what they
 * may serve and how far they are set up; a provider's key and models are in its dialog. Above, what still keeps it from working.
 */
export function CloudSection() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const cloud = $api.useQuery('get', CLOUD);
  const region = $api.useMutation('put', CLOUD_REGION, {
    onSuccess: () => {
      toast.success(t('ai.cloud.region_saved'));
      for (const path of [CLOUD, CAPABILITIES]) void queryClient.invalidateQueries({ queryKey: ['get', path] });
    },
  });
  const [open, setOpen] = useState<string | null>(null);
  // The row's button, which the focus goes back to: the dialog has no Radix trigger of its own.
  const opener = useRef<HTMLButtonElement | null>(null);
  const close = () => { setOpen(null); requestAnimationFrame(() => opener.current?.focus()); };
  const error = cloud.error ?? region.error;
  const providers = groupProviders(cloud.data?.profiles ?? []);
  // The dialog follows the server's state: it is the provider's id that is open, not a copy of it.
  const opened = providers.find((p) => p.id === open);

  const name = (p: CloudProvider) => t(`ai.cloud.provider.${p.id}` as 'ai.cloud.provider.anthropic', { defaultValue: p.id });
  const serves = (p: CloudProvider) => p.capabilities.map((c) => t(`ai.models.use.${c}` as 'ai.models.use.chat', { defaultValue: c })).join(', ');
  const key = (p: CloudProvider) => (p.keyHint ? `•••• ${p.keyHint}` : '—');
  const state = (p: CloudProvider) => (
    <span>
      {!p.keyHint ? t('ai.cloud.state_none') : p.enabled === 0 ? t('ai.cloud.state_key') : t('ai.cloud.state_enabled', { count: p.enabled, total: p.profiles.length })}
      {p.profiles.some((x) => x.suspended) ? <span className="block text-xs text-status-warning-text">{t('ai.cloud.suspended')}</span> : null}
      {p.profiles.some((x) => x.reviewDue) ? <span className="block text-xs text-status-warning-text">{t('ai.cloud.review_due_short')}</span> : null}
    </span>
  );
  const action = (p: CloudProvider) => (
    <Button type="button" variant="outline" size="sm" aria-label={t(p.keyHint ? 'ai.cloud.manage_label' : 'ai.cloud.configure_label', { name: name(p) })}
      onClick={(event) => { opener.current = event.currentTarget; setOpen(p.id); }}>{t(p.keyHint ? 'ai.cloud.manage' : 'ai.cloud.configure')}</Button>
  );

  return (
    <Section title={t('ai.cloud.title')} tip={<InfoTip label={t('ai.cloud.title')}>{t('ai.cloud.tip')}</InfoTip>}>
      {error ? <ProblemMessage problem={aiProblem(t, error)} /> : null}
      {cloud.data ? (
        <div className="space-y-4">
          <div className="max-w-sm">
            <Field label={t('ai.cloud.region')} hint={t('ai.cloud.region_hint')}>
              {(c) => (
                <SelectField {...c} value={cloud.data.region ?? ''} onValueChange={(value) => value && region.mutate({ body: { region: value } })}
                  placeholder={t('ai.cloud.region_unset')}
                  options={[{ value: 'eea_ch_uk', label: t('ai.cloud.region_eea_ch_uk') }, { value: 'other', label: t('ai.cloud.region_other') }]} />
              )}
            </Field>
          </div>
          {cloud.data.region === null ? <Missing>{t('ai.reason.region_unset')}</Missing> : null}
          <MissingSteps providers={providers} nameOf={name} />
          {providers.length === 0 ? <p className="text-sm text-muted-foreground">{t('ai.cloud.empty')}</p> : (
            <SortableTable<CloudProvider>
              caption={t('ai.cloud.title')}
              rows={providers}
              rowKey={(p) => p.id}
              columns={[
                { id: 'name', header: t('ai.cloud.col_provider'), cell: (p) => <span className="font-medium">{name(p)}</span> },
                { id: 'serves', header: t('ai.cloud.col_serves'), cell: serves, wrap: true },
                { id: 'key', header: t('ai.cloud.col_key'), cell: key },
                { id: 'state', header: t('ai.cloud.col_state'), cell: state },
                { id: 'actions', header: t('page.more_actions'), align: 'end', cell: action },
              ]}
              mobile={(p) => (
                <div className="flex items-start justify-between gap-2">
                  <div className="min-w-0 space-y-0.5 text-sm">
                    <p className="font-medium">{name(p)}</p>
                    <p className="text-muted-foreground">{serves(p)}</p>
                    <p className="text-muted-foreground">{state(p)}</p>
                  </div>
                  {action(p)}
                </div>
              )}
            />
          )}
        </div>
      ) : cloud.error ? null : <Skeleton aria-busy="true" className="h-32"><span className="sr-only">{t('ai.loading')}</span></Skeleton>}
      {opened ? <ProviderDialog provider={opened} region={cloud.data?.region ?? null} onClose={close} /> : null}
    </Section>
  );
}

const Missing = ({ children }: { children: ReactNode }) => (
  <p role="status" className="rounded-md bg-status-warning/10 px-3 py-2 text-sm text-status-warning-text">{children}</p>
);

/** What keeps an enabled provider from being called: no ceiling for the paid ones, no use that goes to it. */
function MissingSteps({ providers, nameOf }: { providers: CloudProvider[]; nameOf: (p: CloudProvider) => string }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const budget = $api.useQuery('get', BUDGET);
  const settings = $api.useQuery('get', AI_SETTINGS);
  const enabled = providers.flatMap((provider) => provider.profiles.filter((p) => p.enabled).map((profile) => ({ provider, profile })));
  const uses = settings.data?.uses;
  return (
    <>
      {budget.data?.status === 'off' && enabled.some((e) => e.profile.tier === 'paid') ? <Missing>{t('ai.cloud.missing_budget')}</Missing> : null}
      {uses ? enabled.filter((e) => !uses.some((use) => reaches(use, e.profile))).map((e) => (
        <Missing key={e.profile.id}>
          {t('ai.cloud.missing_use', { name: t('ai.cloud.profile_name', { provider: nameOf(e.provider), model: e.profile.model }) })}{' '}
          <Link to="/admin/ai" className="font-medium underline underline-offset-4">{t('ai.cloud.missing_use_link')}</Link>
        </Missing>
      )) : null}
    </>
  );
}
