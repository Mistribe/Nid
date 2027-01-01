import { useQueryClient, type QueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { lazy, Suspense, useEffect, useRef, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { present, toProblem } from '@/api/errors';
import { useSession } from '@/app/Providers';
import type { BanksSearch } from '@/app/router';
import { EmptyState } from '@/components/EmptyState';
import { InfoTip } from '@/components/InfoTip';
import { formatLocalDate } from '@/components/LocalDate';
import { formatCurrency } from '@/components/Money';
import { OwnerChips } from '@/components/OwnerChips';
import { ProblemMessage } from '@/components/ProblemMessage';
import { RowActions } from '@/components/page/RowActions';
import { RowMenu } from '@/components/page/RowMenu';
import { Section } from '@/components/page/Section';
import { SortableTable } from '@/components/page/SortableTable';
import { Button, buttonVariants } from '@/components/ui/button';
import { Skeleton } from '@/components/ui/skeleton';
import { formatInstant, formatInstantDay, formatInstantTime } from '@/lib/format';
import { ENVELOPES, invalidateInvestments, type EnvelopeSummary } from '@/api/investments';
import { LOANS } from '@/api/loans';
import { PROPERTIES } from '@/api/properties';
import { ImportStatement } from '../../investments/operations/ImportStatement';
import { SettingsFrame } from '../SettingsFrame';
import { AccountDialog } from './AccountDialog';
import { ConnectBankDialog } from './ConnectBankDialog';
import { accountKind, accountLabel, ACCOUNTS, APPLICATION, bankErrorText, maskedIban, CONNECTION, CONNECTIONS, RENEW, RULE, RULES, SYNC, useBankAccounts, useBankingStatus, type BankAccount, type BankRule, type Connection } from '@/api/banking';
import '@/locales/banks';

const ApplicationTab = lazy(() => import('./ApplicationTab'));
const MergeAccountDialog = lazy(() => import('./MergeAccountDialog'));

const PROPOSALS = '/api/v1/core/proposals' as const;
const day = new Intl.DateTimeFormat('fr-FR', { dateStyle: 'short' });

const refresh = (queryClient: QueryClient) => Promise.all([
  queryClient.invalidateQueries({ queryKey: ['get', CONNECTIONS] }),
  queryClient.invalidateQueries({ queryKey: ['get', ACCOUNTS] }),
]).then(() => undefined);

/** The « Synchroniser » mutation (D6): `{}` reads all the person's connections, `{ connectionId }` one; a toast says how it went. */
function useSync() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  return $api.useMutation('post', SYNC, {
    onSuccess: () => {
      toast.success(t('banks.synced'));
      // The balances became values or proposals.
      void refresh(queryClient);
      void invalidateInvestments(queryClient);
      void queryClient.invalidateQueries({ queryKey: ['get', PROPOSALS] });
    },
    // Not a failure to explain: the sync asked for is already under way.
    onError: (error) => { if (toProblem(error).code === 'banking.sync_running') toast.info(t('banks.error.banking_sync_running')); },
  });
}

/** Réglages › Banques (bank sync spec §8): the person's bank connections, each with its accounts, then the accounts none reads any more. */
export function BanksPage() {
  const { t } = useTranslation();
  const status = useBankingStatus();
  const on = status.data?.enabled === true && status.data.configured;
  return (
    <SettingsFrame title={t('banks.title')} actions={status.data?.enabled ? <>{on ? <SyncAll /> : null}<ImportStatement /></> : null}>
      {status.error ? <ProblemMessage problem={present(toProblem(status.error))} />
        : !status.data ? <Skeleton aria-busy="true" className="h-32"><span className="sr-only">{t('banks.loading')}</span></Skeleton>
        : !status.data.enabled ? <p>{t('banks.disabled')}</p>
        : <BanksSections configured={status.data.configured} />}
    </SettingsFrame>
  );
}

/**
 * One page of sections (#413): the connections, their accounts and the rules, then « Mon application »; it comes first while the
 * person has neither an application nor a connection, since it is then the first step. `?tab=application` leads to it.
 */
function BanksSections({ configured }: { configured: boolean }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const search: BanksSearch = useSearch({ strict: false });
  const mine = $api.useQuery('get', APPLICATION);
  const connections = $api.useQuery('get', CONNECTIONS, undefined, { enabled: configured });
  // Decided once, when both are known: declaring the application does not move its section under the person's eyes.
  const [first, setFirst] = useState<boolean | null>(null);
  if (first === null && mine.isSuccess && (!configured || connections.isSuccess)) setFirst(!mine.data && !connections.data?.length);
  const loading = <Skeleton aria-busy="true" className="h-32"><span className="sr-only">{t('banks.application.loading')}</span></Skeleton>;
  // Keyed, so the sections move rather than remount once the order is decided.
  const application = <Suspense key="application" fallback={loading}><ApplicationTab focus={search.tab === 'application'} /></Suspense>;
  const accounts = [<Connections key="connections" configured={configured} />, <Rules key="rules" />];
  return <div className="space-y-8">{first ? [application, ...accounts] : [...accounts, application]}</div>;
}

/** « Synchroniser tout » (D6), once the person has a connection. */
function SyncAll() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const connections = $api.useQuery('get', CONNECTIONS);
  const sync = useSync();
  const failed = (error: unknown) => {
    const code = toProblem(error).code;
    if (code !== 'banking.sync_running') toast.error(bankErrorText(t, code ?? '', t('banks.sync_failed')));
  };
  if (!connections.data?.length) return null;
  return <Button type="button" variant="outline" disabled={sync.isPending} onClick={() => sync.mutate({ body: {} }, { onError: failed })}>{t('banks.sync_all')}</Button>;
}

/** Without Enable Banking (`configured` false) no bank can be connected: the accounts imported from statement files are listed all the same. */
function Connections({ configured }: { configured: boolean }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const navigate = useNavigate();
  const search: BanksSearch = useSearch({ strict: false });
  // What the bank's callback left in the address, read once: the address drops it so a reload does not repeat it.
  const [arrival] = useState(search);
  const offered = useRef(false);
  const [connecting, setConnecting] = useState(false);
  const [editing, setEditing] = useState<BankAccount | null>(null);
  const [merging, setMerging] = useState<BankAccount | null>(null);
  const connections = $api.useQuery('get', CONNECTIONS, undefined, { enabled: configured });
  // An account's own envelope is often private (#383), which `household` leaves out, and `me` leaves out a child's: both, once each.
  const mine = $api.useQuery('get', ENVELOPES, { params: { query: { scope: 'me' } } }).data?.items ?? [];
  const household = $api.useQuery('get', ENVELOPES).data?.items ?? [];
  const envelopes = [...mine, ...household.filter((e) => !mine.some((m) => m.id === e.id))];
  const readable = useBankAccounts();

  useEffect(() => {
    if (arrival.connected || arrival.error) void navigate({ to: '/settings/banks', search: {}, replace: true });
  }, [arrival, navigate]);
  // Back from the bank: its first account not placed yet opens, so the person says where it goes; none read is said, not hailed.
  useEffect(() => {
    if (offered.current || !arrival.connected || !connections.data) return;
    offered.current = true;
    const accounts = connections.data.find((c) => c.id === arrival.connected)?.accounts ?? [];
    // The id keeps it one toast when the effect runs twice (React's strict mode).
    if (accounts.length > 0) toast.success(t('banks.connected'), { id: 'banks-connected' });
    else toast.warning(t('banks.no_accounts'), { id: 'banks-connected' });
    const fresh = accounts.find((a) => a.canWrite && !a.envelopeId && !a.cardOfAccountId && !a.ignored);
    if (fresh) setEditing(fresh);
  }, [arrival, connections.data, t]);

  const listed = connections.data?.flatMap((c) => c.accounts) ?? [];
  // #373: from an envelope's page, its account's « Régler » opens, once.
  const asked = useRef(false);
  useEffect(() => {
    if (asked.current || !arrival.account || !readable) return;
    asked.current = true;
    const account = readable.find((a) => a.id === arrival.account && a.canWrite);
    if (account) setEditing(account);
    void navigate({ to: '/settings/banks', search: {}, replace: true });
  }, [arrival, readable, navigate]);
  // Accounts no connection of the person's lists: their connection was deleted, or a renewal left them out (spec §8).
  const unsynced = connections.data || !configured ? (readable ?? []).filter((a) => !a.synced && !listed.some((l) => l.id === a.id)) : [];
  const all = [...listed, ...unsynced];
  const edit = (account: BankAccount) => setEditing(account);
  const announce = (message: string) => { setEditing(null); setConnecting(false); toast.success(message); };
  const connect = <Button type="button" onClick={() => setConnecting(true)}>{t('banks.connect')}</Button>;

  return (
    <div className="space-y-6">
      {arrival.error ? <p role="alert" className="text-sm text-destructive">{bankErrorText(t, arrival.error, t('banks.error.generic'))}</p> : null}
      {configured ? null : <NotConfigured />}
      {connections.error ? <ProblemMessage problem={present(toProblem(connections.error))} /> : null}
      {configured && !connections.data && !connections.error ? <Skeleton aria-busy="true" className="h-32"><span className="sr-only">{t('banks.loading')}</span></Skeleton> : null}
      {connections.data?.length === 0 ? <EmptyState module="/settings/appearance" title={t('banks.empty_title')} body={t('banks.empty_body')} action={connect} /> : null}
      {connections.data && connections.data.length > 0 ? (
        <>
          <div>{connect}</div>
          {connections.data.map((c) => (
            <ConnectionSection key={c.id} connection={c} all={all} envelopes={envelopes} onEdit={edit} />
          ))}
        </>
      ) : null}
      {unsynced.length > 0 ? (
        <Section title={t('banks.unsynced')}>
          <p className="text-sm text-muted-foreground">{t('banks.unsynced_hint')}</p>
          <AccountTable caption={t('banks.unsynced')} accounts={unsynced} all={all} envelopes={envelopes} onEdit={edit} onMerge={setMerging} />
        </Section>
      ) : null}
      {connecting ? <ConnectBankDialog onClose={() => setConnecting(false)} /> : null}
      {merging ? (
        <Suspense fallback={null}>
          <MergeAccountDialog account={merging} onClose={() => setMerging(null)} onDone={(message) => { setMerging(null); toast.success(message); }} />
        </Suspense>
      ) : null}
      {editing ? (
        <AccountDialog account={editing} envelopes={envelopes}
          taken={all.flatMap((a) => (a.envelopeId && a.id !== editing.id ? [a.envelopeId] : []))}
          bank={connections.data?.find((c) => c.accounts.some((a) => a.id === editing.id))?.aspspName}
          parents={all.filter((a) => a.kind === 'checking' && a.canWrite)} onClose={() => setEditing(null)} onDone={announce} />
      ) : null}
    </div>
  );
}

function ConnectionSection({ connection, all, envelopes, onEdit }: {
  connection: Connection; all: BankAccount[]; envelopes: EnvelopeSummary[]; onEdit: (account: BankAccount) => void;
}) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const { goTo } = useSession();
  const queryClient = useQueryClient();
  const bank = connection.aspspName;
  const path = { params: { path: { id: connection.id } } };
  const sync = useSync();
  const renew = $api.useMutation('post', RENEW, { onSuccess: (started) => goTo(started.redirectUrl) });
  const remove = $api.useMutation('delete', CONNECTION);
  const failed = [sync, renew].find((m) => m.error && toProblem(m.error).code !== 'banking.sync_running')?.error;
  // #414: made with the installation application, now another adult's: nothing to sync or renew, only to link again.
  const ended = connection.lastErrorCode === 'banking.application_transferred';
  const status = ended ? 'ended' : connection.status;

  return (
    <Section title={bank}>
      <div className="flex flex-wrap items-center gap-x-4 gap-y-1 text-sm text-muted-foreground">
        <span className="font-medium text-foreground">{t(`banks.status.${status}`, { defaultValue: status })}</span>
        {connection.validUntil ? <span>{t('banks.expires', { date: day.format(new Date(connection.validUntil)) })}</span> : null}
        <span>{connection.lastSyncedAt ? t('banks.last_sync', { date: formatInstant(connection.lastSyncedAt) }) : t('banks.never_synced')}</span>
        <Reads reads={connection.reads} />
        <RowActions menuId={`bank-${connection.id}`} menuLabel={t('banks.actions_of', { bank })}
          items={ended ? [] : [
            { label: t('banks.sync'), onSelect: () => sync.mutate({ body: { connectionId: connection.id } }) },
            { label: t('banks.renew'), onSelect: () => renew.mutate(path) },
          ]}
          confirmation={t('banks.delete_confirm', { bank })} remove={remove}
          onConfirm={() => remove.mutate(path, { onSuccess: () => { toast.success(t('banks.deleted', { bank })); void refresh(queryClient); } })}
          present={(_, error) => present(toProblem(error))} invalidate={refresh} />
      </div>
      {ended ? <p className="text-sm text-status-warning-text">{t('banks.ended_hint')}</p> : null}
      {failed ? <ProblemMessage problem={present(toProblem(failed))} /> : null}
      <ReadsWarning reads={connection.reads} />
      {connection.accounts.length > 0 ? (
        <AccountTable caption={t('banks.accounts', { bank })} accounts={connection.accounts} all={all} envelopes={envelopes} onEdit={onEdit} />
      ) : <p className="text-sm text-status-warning-text">{t('banks.no_accounts')}</p>}
    </Section>
  );
}

/** #365: Nid's own count of the unattended reads of the connection's busiest account, never the bank's quota. */
function Reads({ reads }: { reads: Connection['reads'] }) {
  const { t } = useTranslation();
  return (
    <span className="inline-flex items-center gap-1">
      {t('banks.reads.unattended', { count: reads.unattended, limit: reads.limit })}
      {reads.freesAt ? ` · ${t('banks.reads.frees', { time: formatInstantTime(reads.freesAt) })}` : null}
      {reads.attended > 0 ? ` · ${t('banks.reads.attended', { count: reads.attended })}` : null}
      <InfoTip label={t('banks.reads.tip_label')}>{t('banks.reads.tip')}</InfoTip>
    </span>
  );
}

/** Before « Synchroniser » (#365): a refusal in the last 24 hours, or Nid's count at the limit; the person may still try. */
function ReadsWarning({ reads }: { reads: Connection['reads'] }) {
  const { t } = useTranslation();
  if (!reads.warn) return null;
  return (
    <p role="status" className="rounded-md bg-status-warning/10 px-3 py-2 text-sm text-status-warning-text">
      {reads.limitedAt ? t('banks.reads.warn_limited', { date: formatInstant(reads.limitedAt) }) : t('banks.reads.warn_count', { limit: reads.limit })}
    </p>
  );
}

/** Accounts as a dense table (a list on a phone): name and masked IBAN, kind, where their balances go, last balance, « Régler ». */
function AccountTable({ caption, accounts, all, envelopes, onEdit, onMerge }: {
  caption: string; accounts: BankAccount[]; all: BankAccount[]; envelopes: EnvelopeSummary[]; onEdit: (account: BankAccount) => void;
  /** #873: « Fusionner dans un autre compte », offered on an account fed by statement files alone, off an envelope. */
  onMerge?: (account: BankAccount) => void;
}) {
  const { t } = useTranslation();
  // A parent the person no longer reads is still a checking account.
  const parentLabel = (id: string) => { const p = all.find((x) => x.id === id); return p ? accountLabel(t, p) : t('banks.kind.checking'); };
  const envelopeOf = (a: BankAccount) =>
    a.ignored ? t('banks.ignored')
      : a.cardOfAccountId ? t('banks.card_of', { name: parentLabel(a.cardOfAccountId) })
      : envelopes.find((e) => e.id === a.envelopeId)?.displayName ?? '—';
  // #354: whose account it is reads from its envelope (a card's: its account's), so a child's account shows as the child's.
  const owners = (a: BankAccount) => {
    const envelopeId = a.cardOfAccountId ? all.find((x) => x.id === a.cardOfAccountId)?.envelopeId : a.envelopeId;
    return <OwnerChips owners={envelopes.find((e) => e.id === envelopeId)?.owners ?? []} shares={false} />;
  };

  // #353: what tells two cards of one bank apart, under the name: the masked number, the holder, the product.
  const details = (a: BankAccount) => [a.ibanMasked && a.name.trim() ? maskedIban(a.ibanMasked) : null, a.holder, a.product !== a.name.trim() ? a.product : null,
    a.reads.limitedAt ? t('banks.reads.limited', { date: formatInstant(a.reads.limitedAt) }) : null]
    .filter(Boolean).join(' · ');
  const name = (a: BankAccount) => (
    <span className="whitespace-normal">
      <span className="block">{accountLabel(t, a)}</span>
      {details(a) ? <span className="block text-sm text-muted-foreground">{details(a)}</span> : null}
    </span>
  );
  const kind = (a: BankAccount) => accountKind(t, a);
  const balance = (a: BankAccount) => (a.lastBalance && a.lastBalanceOn
    ? t('banks.balance_on', { amount: formatCurrency(a.lastBalance, a.currency), date: formatLocalDate(a.lastBalanceOn) }) : '—');
  // #364: in the table, the date goes under the amount, so the column stays narrow.
  const balanceCell = (a: BankAccount) => (a.lastBalance && a.lastBalanceOn ? (
    <span className="tabular-nums">
      <span className="block">{formatCurrency(a.lastBalance, a.currency)}</span>
      <span className="block text-sm text-muted-foreground">{t('banks.balance_date', { date: formatLocalDate(a.lastBalanceOn) })}</span>
    </span>
  ) : '—');
  const edit = (a: BankAccount) => (a.canWrite ? (
    <span className="inline-flex items-center gap-1">
      <Button type="button" variant="outline" size="sm" aria-label={t('banks.edit_of', { name: accountLabel(t, a) })} onClick={() => onEdit(a)}>{t('banks.edit')}</Button>
      <RowMenu label={t('banks.actions_of_account', { name: accountLabel(t, a) })}
        items={onMerge && a.statementOnly && !a.envelopeId ? [{ label: t('banks.merge.open'), onSelect: () => onMerge(a) }] : []} />
    </span>
  ) : null);

  return (
    <SortableTable<BankAccount> caption={caption} rows={accounts} rowKey={(a) => a.id}
      columns={[
        // #364: every text column wraps, so the table fits the page and « Régler » is never cut.
        { id: 'name', header: t('banks.account'), sort: (a) => accountLabel(t, a), cell: name, wrap: true },
        { id: 'kind', header: t('banks.kind_label'), cell: kind, wrap: true },
        { id: 'target', header: t('banks.envelope'), cell: envelopeOf, wrap: true },
        { id: 'owner', header: t('banks.owners'), cell: owners, wrap: true },
        { id: 'balance', header: t('banks.balance'), cell: balanceCell, wrap: true },
        { id: 'actions', header: t('banks.actions'), align: 'end', cell: edit },
      ]}
      mobile={(a) => (
        <div className="space-y-1">
          <div className="flex items-start justify-between gap-2">{name(a)}{edit(a)}</div>
          <div className="flex flex-wrap justify-between gap-x-3 text-sm text-muted-foreground"><span>{kind(a)} · {envelopeOf(a)}</span><span className="tabular-nums">{balance(a)}</span></div>
          {owners(a)}
        </div>
      )} />
  );
}

const invalidateRules = (queryClient: QueryClient) => queryClient.invalidateQueries({ queryKey: ['get', RULES] });

/** « Règles mémorisées » (5C §6.3 step 3): the rules the person's own links kept; deleting one unlinks nothing already linked. */
function Rules() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const rules = $api.useQuery('get', RULES);
  // A real-estate target is a loan or a property: the two lists (unpaged, ended and archived ones included) tell which.
  const estate = { enabled: rules.data?.some((r) => r.module === 'realestate') === true };
  const loans = $api.useQuery('get', LOANS, { params: { query: { ended: true } } }, estate);
  const properties = $api.useQuery('get', PROPERTIES, { params: { query: { archived: true } } }, estate);
  const target = (r: BankRule) => {
    // Null when the person no longer reads the target: the rule links nothing until they do again.
    if (!r.itemName) return <span className="text-muted-foreground">{t('banks.rules.hidden')}</span>;
    const listed = (list: { items: { id: string }[] } | undefined) => list?.items.some((i) => i.id === r.itemId) === true;
    // Found in neither list (module off, still loading): the name alone, never a wrong page.
    const to = r.module === 'subscriptions' ? '/subscriptions/$id' : r.module === 'childcare' ? '/childcare/$id'
      : listed(loans.data) ? '/loans/$id' : listed(properties.data) ? '/properties/$id' : null;
    return to ? <Link to={to} params={{ id: r.itemId }} className="underline">{r.itemName}</Link> : r.itemName;
  };
  const lastUsed = (r: BankRule) => (r.lastUsedAt ? formatInstantDay(r.lastUsedAt) : t('banks.rules.never'));
  const actions = (r: BankRule, menuId: string) => (
    <RuleActions rule={r} menuId={menuId} />
  );

  return (
    <Section title={t('banks.rules.title')}>
      <p className="text-sm text-muted-foreground">{t('banks.rules.hint')}</p>
      {rules.error ? <ProblemMessage problem={present(toProblem(rules.error))} /> : null}
      {rules.data?.length === 0 ? <p>{t('banks.rules.empty')}</p> : null}
      {rules.data && rules.data.length > 0 ? (
        <SortableTable<BankRule> caption={t('banks.rules.title')} rows={rules.data} rowKey={(r) => r.id} initialSort={{ id: 'stem', desc: false }}
          columns={[
            { id: 'stem', header: t('banks.rules.stem'), sort: (r) => r.labelStem, cell: (r) => <span className="whitespace-normal">{r.labelStem}</span> },
            { id: 'account', header: t('banks.account'), sort: (r) => r.accountName ?? '', cell: (r) => r.accountName ?? '—' },
            { id: 'target', header: t('banks.rules.target'), sort: (r) => r.itemName ?? '', cell: target },
            { id: 'used', header: t('banks.rules.last_used'), sort: (r) => r.lastUsedAt ?? '', cell: lastUsed },
            { id: 'actions', header: t('banks.actions'), align: 'end', cell: (r) => actions(r, `rule-${r.id}`) },
          ]}
          mobile={(r) => (
            <div className="space-y-1">
              <div className="flex items-start justify-between gap-2"><span className="whitespace-normal">{r.labelStem}</span>{actions(r, `rule-${r.id}-mobile`)}</div>
              <p className="text-sm text-muted-foreground">{r.accountName ?? '—'} · {target(r)} · {lastUsed(r)}</p>
            </div>
          )} />
      ) : null}
    </Section>
  );
}

function RuleActions({ rule, menuId }: { rule: BankRule; menuId: string }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const remove = $api.useMutation('delete', RULE, { onSuccess: () => { toast.success(t('banks.rules.deleted')); void invalidateRules(queryClient); } });
  return (
    <RowActions menuId={menuId} menuLabel={t('banks.rules.actions_of', { stem: rule.labelStem })} items={[]}
      confirmation={t('banks.rules.delete_confirm', { stem: rule.labelStem })} remove={remove}
      onConfirm={() => remove.mutate({ params: { path: { id: rule.id } } })}
      present={(_, error) => present(toProblem(error))} invalidate={invalidateRules} />
  );
}

/**
 * #414: without a readable application of their own, « Relier une banque » gives way to the wizard. Issue #343: while the deprecated
 * installation application is half set up, the administrator is told which part is missing and the way to their page.
 */
function NotConfigured() {
  const { t } = useTranslation();
  const status = useBankingStatus().data;
  if (!status?.appIdSaved) {
    return (
      <div className="space-y-2">
        <p>{t('banks.no_application')}</p>
        <Link to="/settings/banks" search={{ tab: 'application', step: 1 }} className={buttonVariants()}>{t('banks.no_application_open')}</Link>
      </div>
    );
  }
  return (
    <p>
      {t('banks.not_configured_key')}{' '}
      <Link to="/admin/banking" className="underline underline-offset-4">{t('banks.open_admin_banking')}</Link>
    </p>
  );
}
