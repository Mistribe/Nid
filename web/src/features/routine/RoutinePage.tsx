import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { useCallback, useMemo, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { useSession } from '@/app/Providers';
import type { RootSearch } from '@/lib/search';
import type { RoutineSearch } from '@/app/router';
import { formatLocalDate } from '@/components/LocalDate';
import { PageHeader } from '@/components/page/PageHeader';
import { ProblemMessage } from '@/components/ProblemMessage';
import { buttonVariants } from '@/components/ui/button';
import { MonthStepper } from '@/components/page/MonthStepper';
import { monthLabel } from '@/lib/format';
import { elision } from '@/lib/elision';
import { ToLinkLink } from '../operations/ToLinkLink';
import { PendingLine } from '../proposals/PendingLine';
import { todayIso } from '@/lib/today';
import { ESTATE_ROUTINE, ROUTINE } from './api';
import { useChildcareTodo } from './childcare';
import { defaultRoutineDate, shiftMonth } from './dates';
import { clearDraft, estateDraft, loadDraft } from './draft';
import { noEstate, startEstate } from './EstateForm';
import { RoutineRecapPanel, type SavedRoutine } from './RoutineRecap';
import { RoutineForm, startValues, type Banked, type FormValues } from './RoutineForm';
import { useBankAccounts } from '@/api/banking';
import '@/locales/routine';


/** screens.md §5 / #697: the monthly routine, one checklist of what the closed month still needs. */
export function RoutinePage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const { modules } = useSession().capabilities;
  const withEnvelopes = modules.includes('investments');
  const withEstate = modules.includes('realestate');
  const navigate = useNavigate();
  const search: RootSearch & RoutineSearch = useSearch({ strict: false });
  const today = todayIso();
  const on = search.on ?? defaultRoutineDate(today);
  const [year = 0, month = 1] = on.split('-').map(Number);
  const monthText = monthLabel(year, month);
  const envelopes = $api.useQuery('get', ROUTINE, { params: { query: { on } } }, { enabled: withEnvelopes });
  const estate = $api.useQuery('get', ESTATE_ROUTINE, { params: { query: { on } } }, { enabled: withEstate });
  const childcare = useChildcareTodo(on, modules.includes('childcare'));
  // The envelopes whose bank account applies its balances and is still read: no value field for them. Known before the form starts.
  const accounts = useBankAccounts();
  const banked = useMemo<Banked | undefined>(() => accounts && Object.fromEntries(accounts
    .filter((a) => a.envelopeId && a.autoApplyBalance && a.synced && !a.ignored && a.lastBalanceOn).map((a) => [a.envelopeId!, { on: a.lastBalanceOn!, balance: a.lastBalance, currency: a.currency }])), [accounts]);
  const [saved, setSaved] = useState<{ saved: SavedRoutine; values: FormValues } | null>(null);
  const [restored, setRestored] = useState<FormValues | null>(null);
  const [undone, setUndone] = useState(false);
  // After « Annuler » the button is gone: focus lands on the status.
  const focusStatus = useCallback((el: HTMLElement | null) => el?.focus(), []);

  const go = (by: -1 | 1) => {
    // The current month closes today at the latest.
    const date = shiftMonth(on, by, today);
    setSaved(null); setRestored(null); setUndone(false);
    void navigate({ to: '/routine', replace: true, resetScroll: false,
      search: (prev: RootSearch & RoutineSearch) => ({ ...prev, on: date === defaultRoutineDate(today) ? undefined : date }) });
  };

  // A part whose reading fails says so and stays empty; the others are still there to do.
  const envelopeView = withEnvelopes && envelopes.data ? envelopes.data : { on, lines: [] };
  const estateView = withEstate && estate.data ? estate.data : noEstate(on);
  const loading = (withEnvelopes && ((!envelopes.data && !envelopes.error) || !banked)) || (withEstate && !estate.data && !estate.error);

  return (
    <div className="space-y-6">
      {/* The month being closed, and the way to another one: never a date filter (#697). */}
      <PageHeader title={t('routine.title', { month: monthText, context: elision(monthText) })}
        actions={<><ToLinkLink /><MonthStepper month={on.slice(0, 7)} last={on.slice(0, 7) >= today.slice(0, 7)} onGo={go} /></>}>
        <p className="text-sm text-muted-foreground">{t('routine.as_of', { date: formatLocalDate(on) })}</p>
      </PageHeader>
      <PendingLine />
      {withEnvelopes && envelopes.error && !envelopes.data ? <ProblemMessage problem={present(toProblem(envelopes.error))} /> : null}
      {withEstate && estate.error && !estate.data ? <ProblemMessage problem={present(toProblem(estate.error))} /> : null}
      {childcare.error ? <ProblemMessage problem={present(toProblem(childcare.error))} /> : null}
      {loading ? <div role="status" aria-busy="true" aria-label={t('routine.loading')} className="h-48 shimmer rounded-md border bg-muted" /> : null}
      {!loading && !saved ? (
        <>
          <RoutineForm key={`${on}:${restored ? 'restored' : 'fresh'}:${envelopeView.lines.map((l) => l.id).join(',')}:${JSON.stringify(estateView)}`}
            on={on} view={envelopeView} banked={banked ?? {}} estate={estateView} childcare={childcare.todo}
            initial={{ ...startValues(envelopeView, restored ?? loadDraft(on), banked), ...startEstate(estateView, restored ?? estateDraft.load(on)) }}
            onSaved={(s, values) => { clearDraft(on); estateDraft.clear(on); setUndone(false); setSaved({ saved: s, values }); }} />
          {withEnvelopes && envelopes.data?.lines.length === 0 ? (
            <p className="flex flex-wrap items-center gap-2">
              {t('routine.none')}
              <Link to="/investments/new" className={buttonVariants({ variant: 'outline', size: 'sm' })}>{t('routine.create_envelope')}</Link>
            </p>
          ) : null}
          {withEstate && estate.data?.estimates.length === 0 ? (
            <p className="flex flex-wrap items-center gap-2">
              {t('routine_estate.none')}
              <Link to="/properties/new" className={buttonVariants({ variant: 'outline', size: 'sm' })}>{t('routine_estate.add_property')}</Link>
            </p>
          ) : null}
        </>
      ) : null}
      {saved ? <RoutineRecapPanel saved={saved.saved} onUndone={() => { setRestored(saved.values); setSaved(null); setUndone(true); }} /> : null}
      {undone && !saved ? <p role="status" tabIndex={-1} ref={focusStatus}>{t('routine.undone')}</p> : null}
    </div>
  );
}
