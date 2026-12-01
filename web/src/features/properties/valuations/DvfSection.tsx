import { useQueryClient } from '@tanstack/react-query';
import { Link } from '@tanstack/react-router';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { invalidateProposals, usePendingOn } from '@/api/proposals';
import { invalidateProperties, PROPERTY_DVF, PROPERTY_DVF_SUGGESTION, type PropertyDetail } from '@/api/properties';
import { InfoTip } from '@/components/InfoTip';
import { Segmented } from '@/components/form/Segmented';
import { Section } from '@/components/page/Section';
import { SwitchField } from '@/components/page/SwitchField';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { toast } from 'sonner';
import '@/locales/properties';
import { dvfRefusal } from './dvfReasons';

const REASONS = { no_address: 'property_dvf.no_address', not_found: 'property_dvf.not_found', pending: 'property_dvf.pending' } as const;

/**
 * 3D1 DVF: opt a property into suggestions from the neighbouring sales. Absent when the server says the feature is off or the
 * property cannot use it, except to let an opted-in property opt out while the administrator has it off. The switch only reveals the dwelling choice; the choice is what opts in (the server needs it).
 */
export function DvfSection({ property }: { property: PropertyDetail }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const [asking, setAsking] = useState(false);
  const path = { params: { path: { id: property.id } } };
  const query = $api.useQuery('get', PROPERTY_DVF, path);
  const waiting = usePendingOn(property.id)?.find((p) => p.kind === 'realestate.suggest_valuation');
  const recalculate = $api.useMutation('post', PROPERTY_DVF_SUGGESTION, {
    onSuccess: (done) => {
      toast.success(t(done.created ? 'property_dvf.suggested' : 'property_dvf.already_pending'));
      return invalidateProposals(queryClient);
    },
  });

  // The opt-in writes the property's row: its version moves, so the settings form must read it again (409 otherwise).
  const refresh = () => invalidateProperties(queryClient);
  const optIn = $api.useMutation('put', PROPERTY_DVF, { onSuccess: () => { setAsking(false); recalculate.reset(); return refresh(); } });
  const optOut = $api.useMutation('delete', PROPERTY_DVF, { onSuccess: () => { setAsking(false); recalculate.reset(); return refresh(); } });

  const view = query.data;
  // A failed read says so: silence would pass for « feature off ».
  if (query.error) return <ProblemMessage problem={present(toProblem(query.error))} />;
  if (!view) return null;
  const pendingLine = waiting ? (
    <p className="flex flex-wrap items-center gap-2 text-sm">
      <span>{t('property_dvf.waiting')}</span>
      <Link to="/proposals/$id" params={{ id: waiting.id }} className="underline">{t('property_dvf.see')}</Link>
    </p>
  ) : null;
  if (!view.available) {
    // The server allows an opt-out with the switch off: nothing is sent.
    if (!view.optedIn || !property.canWrite) return null;
    return (
      <Section title={t('property_dvf.title')}>
        {pendingLine}
        <p className="text-sm text-muted-foreground">{t('property_dvf.admin_off')}</p>
        <Button variant="outline" disabled={optOut.isPending} onClick={() => { optOut.mutate(path); }}>{t('property_dvf.opt_out')}</Button>
        {optOut.error ? <ProblemMessage problem={present(toProblem(optOut.error))} /> : null}
      </Section>
    );
  }
  if (!view.eligible) return null;

  const on = view.optedIn || asking;
  const pending = optIn.isPending || optOut.isPending;
  const sentence = view.reason ? (view.reason in REASONS ? t(REASONS[view.reason as keyof typeof REASONS]) : null)
    : view.location ? t('property_dvf.located', { label: view.location.label }) : null;
  const error = optIn.error ?? optOut.error;
  const refused = recalculate.error && view.optedIn && view.location && !view.reason ? toProblem(recalculate.error) : null;
  const refusal = dvfRefusal(t, refused?.code ?? undefined);

  return (
    <Section title={t('property_dvf.title')} tip={<InfoTip label={t('property_dvf.tip_label')}>{t('property_dvf.tip')}</InfoTip>}>
      {pendingLine}
      {!property.canWrite ? (
        <p className="text-sm">{view.optedIn ? (view.location && !view.reason ? t('property_dvf.on_located', { label: view.location.label }) : t('property_dvf.on')) : t('property_dvf.off')}</p>
      ) : (
        <div className="space-y-3">
          <SwitchField label={t('property_dvf.switch')} checked={on}
            onCheckedChange={(next) => {
              if (pending) return;
              if (next) setAsking(true);
              else if (view.optedIn) { optIn.reset(); optOut.mutate(path); } else { optIn.reset(); setAsking(false); }
            }} />
          {on ? (
            <Segmented aria-label={t('property_dvf.dwelling')} value={view.dwelling ?? ''} disabled={pending}
              onValueChange={(dwelling) => { optOut.reset(); optIn.mutate({ ...path, body: { dwelling } }); }}
              options={[{ value: 'flat', label: t('property_dvf.flat') }, { value: 'house', label: t('property_dvf.house') }]} />
          ) : null}
          {view.optedIn && sentence ? <p className="text-sm text-muted-foreground">{sentence}</p> : null}
          {view.optedIn && view.reason === 'pending' ? (
            <Button variant="outline" disabled={pending} onClick={() => { optOut.reset(); optIn.mutate({ ...path, body: { dwelling: view.dwelling } }); }}>
              {t('property_dvf.retry')}
            </Button>
          ) : null}
          {view.optedIn && view.location && !view.reason ? (
            <div className="flex items-center gap-2">
              <Button variant="outline" disabled={recalculate.isPending} onClick={() => { recalculate.mutate(path); }}>{t('property_dvf.recalculate')}</Button>
              <InfoTip label={t('property_dvf.recalculate_tip_label')}>{t('property_dvf.recalculate_tip')}</InfoTip>
            </div>
          ) : null}
          {refusal ? <p role="alert" className="text-sm text-destructive">{refusal}</p>
            : refused ? <ProblemMessage problem={present(refused)} /> : null}
          {error ? <ProblemMessage problem={present(toProblem(error))} /> : null}
        </div>
      )}
    </Section>
  );
}
