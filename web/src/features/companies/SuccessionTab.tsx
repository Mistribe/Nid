import { useQueryClient } from '@tanstack/react-query';
import { Link, useNavigate, useSearch } from '@tanstack/react-router';
import { AlertTriangle } from 'lucide-react';
import type { ReactNode } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { COMPANY_FAMILY, COMPANY_SUCCESSION, invalidateCompanies, type CompanyDetail, type Succession } from '@/api/companies';
import { present, toProblem } from '@/api/errors';
import { ConfirmAction } from '@/components/ConfirmAction';
import { Field } from '@/components/form/Field';
import { Folded } from '@/components/form/Folded';
import { SelectField } from '@/components/form/SelectField';
import { InfoTip } from '@/components/InfoTip';
import { formatLocalDate } from '@/components/LocalDate';
import { Section } from '@/components/page/Section';
import { Loading, StatLineSkeleton } from '@/components/page/skeletons';
import { SortableTable } from '@/components/page/SortableTable';
import { StatLine } from '@/components/page/StatLine';
import { ProblemMessage } from '@/components/ProblemMessage';
import { buttonVariants } from '@/components/ui/button';
import { directionOf, toFieldAmount } from '@/lib/amount';
import strings from '@/locales/fr.companies.json';
import { euros, usePartnerName } from './names';
import '@/locales/companies';

type Scenario = Succession['scenarios'][number];
type Heir = Scenario['heirs'][number];

const isWarning = (code: string): code is keyof typeof strings.succession.warning => Object.hasOwn(strings.succession.warning, code);
const isLink = (code: string): code is keyof typeof strings.family.link => Object.hasOwn(strings.family.link, code);
const shares = (count: number) => count.toLocaleString('fr-FR');

/** Succession spec: what would happen to a partner's shares if they died today. Every figure and every step is the server's. */
export function SuccessionTab({ company }: { company: CompanyDetail }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const nameOf = usePartnerName();
  const navigate = useNavigate();
  const { partner: asked } = useSearch({ strict: false });
  const partner = company.partners.find((p) => p.id === asked) ?? company.partners[0]!;
  const name = nameOf(partner);
  const answer = $api.useQuery('get', COMPANY_SUCCESSION, { params: { path: { id: company.id, partnerId: partner.id } } });
  const pick = (id: string) => void navigate({ to: '.', replace: true, resetScroll: false, search: ((prev: Record<string, unknown>) => ({ ...prev, partner: id })) as never });
  const succession = answer.data;

  return (
    <>
      <div className="flex flex-wrap items-end justify-between gap-3">
        <div className="w-full max-w-72">
          <Field label={t('succession.partner')}>
            {(c) => <SelectField {...c} value={partner.id} onValueChange={pick} options={company.partners.map((p) => ({ value: p.id, label: nameOf(p, true) }))} />}
          </Field>
        </div>
        {succession && succession.reason !== 'estate.situation_missing' && company.canChangePartners ? <Actions company={company} partnerId={partner.id} name={name} /> : null}
      </div>
      {answer.error ? <ProblemMessage problem={present(toProblem(answer.error))} />
        : !succession ? <Loading label={t('succession.loading')}><StatLineSkeleton items={5} /></Loading>
        : succession.reason ? <Missing reason={succession.reason} company={company} partnerId={partner.id} name={name} />
        : <Estimate succession={succession} company={company} household={!!partner.personId} name={name} />}
      <p className="text-sm text-muted-foreground">{t('succession.notary')}</p>
    </>
  );
}

function FamilyLink({ company, partnerId, primary, children }: { company: CompanyDetail; partnerId: string; primary?: boolean; children: ReactNode }) {
  return (
    <Link to="/companies/$id/partners/$partnerId/family" params={{ id: company.id, partnerId }} className={buttonVariants(primary ? {} : { variant: 'outline', size: 'sm' })}>{children}</Link>
  );
}

function Actions({ company, partnerId, name }: { company: CompanyDetail; partnerId: string; name: string }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const remove = $api.useMutation('delete', COMPANY_FAMILY, { onSuccess: () => { void invalidateCompanies(queryClient); toast.success(t('succession.deleted')); } });
  return (
    <div className="space-y-2">
      <div className="flex flex-wrap gap-2">
        <FamilyLink company={company} partnerId={partnerId}>{t('succession.edit')}</FamilyLink>
        <ConfirmAction label={t('succession.delete')} confirmation={t('succession.delete_confirm', { name })} pending={remove.isPending}
          onConfirm={() => remove.mutate({ params: { path: { id: company.id, partnerId }, query: { version: company.version } } })} />
      </div>
      {remove.error ? <ProblemMessage problem={present(toProblem(remove.error))} /> : null}
    </div>
  );
}

/** No estimate rather than a wrong one: why, and what to do about it. */
function Missing({ reason, company, partnerId, name }: { reason: string; company: CompanyDetail; partnerId: string; name: string }) {
  const { t } = useTranslation();
  const unset = reason === 'estate.situation_missing';
  const text = unset ? t('succession.reason.situation_missing', { name })
    : reason === 'estate.contract_unsupported' ? t('succession.reason.contract_unsupported')
    : reason === 'estate.no_heir' ? t('succession.reason.no_heir')
    : reason === 'estate.partner_birth_date_missing' ? t('succession.reason.partner_birth_date_missing') : t('succession.reason.unknown');
  return (
    <div className="space-y-3 rounded-lg border p-4">
      <p>{text}</p>
      {!unset ? null : company.canChangePartners ? <FamilyLink company={company} partnerId={partnerId} primary>{t('succession.fill')}</FamilyLink> : <p>{t('family.owners_only')}</p>}
    </div>
  );
}

function Estimate({ succession, company, household, name }: { succession: Succession; company: CompanyDetail; household: boolean; name: string }) {
  const { t } = useTranslation();
  const estate = succession.estate!;
  const choice = succession.scenarios.length > 1;
  // A code the server added later is left out: it has no sentence here.
  const notes = [...succession.warnings.filter(isWarning).map((code) => t(`succession.warning.${code}`, { date: formatLocalDate(company.figures.asOf) })),
    ...(household && !estate.otherAssetsTyped ? [t('succession.hidden_items')] : []), t('succession.articles')];
  return (
    <>
      <ul aria-label={t('succession.notes')} className="space-y-1">
        {notes.map((text) => <li key={text} className="flex items-start gap-2"><AlertTriangle aria-hidden="true" className="mt-1 size-4 shrink-0 text-status-warning" />{text}</li>)}
      </ul>
      <Section title={t('succession.estate', { name })}>
        <StatLine items={[
          { label: t('succession.shares'), value: euros(estate.sharesValue) },
          ...(directionOf(estate.owed) === 'flat' ? [] : [{ label: t('succession.owed'), value: euros(estate.owed) }]),
          { label: t('succession.other_assets'), value: euros(estate.otherAssets), hint: t(estate.otherAssetsTyped ? 'succession.typed' : 'succession.from_nid') },
          { label: t('succession.furniture'), value: euros(estate.furniture), tip: t('succession.furniture_tip') },
          { label: t('succession.funeral'), value: euros(`-${estate.funeral}`), tip: t('succession.funeral_tip') },
          { label: t('succession.net'), value: euros(estate.net), hint: t('succession.estimation') },
        ]} />
        {succession.assets.length > 0 ? (
          <Folded label={t('succession.see_assets')} hasError={false}>
            <ul aria-label={t('succession.other_assets')} className="max-w-xl space-y-1 text-sm">
              {succession.assets.map((a) => <li key={a.id} className="flex justify-between gap-4"><span>{a.name}</span><span className="tabular-nums">{a.amount ? euros(a.amount) : t('succession.no_value')}</span></li>)}
            </ul>
          </Folded>
        ) : null}
        {succession.lifeInsurance ? <p>{t('succession.life_insurance', { amount: euros(succession.lifeInsurance) })}</p> : null}
      </Section>
      {choice ? <p>{t('succession.choice')}</p> : null}
      <div className={choice ? 'grid gap-8 xl:grid-cols-2' : undefined}>
        {succession.scenarios.map((s) => <ScenarioView key={s.option} scenario={s} succession={succession} choice={choice} />)}
      </div>
      <Folded label={t('succession.not_counted')} hasError={false}><p className="text-sm">{t('succession.not_counted_list')}</p></Folded>
    </>
  );
}

function ScenarioView({ scenario, succession, choice }: { scenario: Scenario; succession: Succession; choice: boolean }) {
  const { t } = useTranslation();
  const nameOf = usePartnerName();
  const title = !choice ? t('succession.heirs') : scenario.option === 'usufruct' ? t('succession.option_usufruct') : t('succession.option_quarter');
  const split = scenario.heirs.some((h) => h.use || h.bare);
  const linkOf = (h: Heir) => (isLink(h.link) ? t(`family.link.${h.link}`) : '');
  const part = (h: Heir) => [h.full, h.bare ? t(h.bare === '1' ? 'succession.bare_all' : 'succession.bare', { part: h.bare }) : null, h.use ? t(h.use === '1' ? 'succession.use_all' : 'succession.use', { part: h.use }) : null]
    .filter(Boolean).join(' + ').replaceAll('.', ',');
  const allowance = (h: Heir) => (h.link === 'partner' ? t('succession.exempt') : euros(h.allowance));
  return (
    <Section title={title}>
      <div className="space-y-4">
        {split && succession.partnerAge != null && succession.usufructPercent ? (
          <p className="text-sm text-muted-foreground">
            {t('succession.usufruct_rate', { age: succession.partnerAge, percent: succession.usufructPercent })}{' '}
            <span className="inline-flex gap-1 align-middle">
              <InfoTip label={t('succession.usufruct')}>{t('succession.usufruct_tip')}</InfoTip>
              <InfoTip label={t('succession.bare_ownership')}>{t('succession.bare_tip')}</InfoTip>
            </span>
          </p>
        ) : null}
        <SortableTable caption={title} rows={scenario.heirs.map((heir, i) => ({ heir, i }))} rowKey={(r) => String(r.i)}
          columns={[
            { id: 'name', header: t('succession.col_heir'), wrap: true, cell: ({ heir }) => <>{nameOf(heir)}<span className="block text-sm text-muted-foreground">{linkOf(heir)}</span></> },
            { id: 'part', header: t('succession.col_part'), wrap: true, cell: ({ heir }) => part(heir) },
            { id: 'received', header: t('succession.col_received'), align: 'end', cell: ({ heir }) => euros(heir.received) },
            { id: 'allowance', header: t('family.allowance'), align: 'end', cell: ({ heir }) => allowance(heir) },
            { id: 'duties', header: t('succession.col_duties'), align: 'end', cell: ({ heir }) => euros(heir.duties) },
          ]}
          mobile={({ heir }) => (
            <div className="flex flex-wrap items-start justify-between gap-2">
              <span>{nameOf(heir)}<span className="block text-sm text-muted-foreground">{linkOf(heir)}, {part(heir)}</span></span>
              <span className="text-right tabular-nums">{euros(heir.received)}<span className="block text-sm text-muted-foreground">{t('succession.duties_line', { amount: euros(heir.duties) })}</span></span>
            </div>
          )} />
        <p className="font-medium">{t('succession.total_duties')} <span className="tabular-nums">{euros(scenario.duties)}</span></p>
        <div className="space-y-1">
          <h3 className="font-medium">{t('succession.after')}</h3>
          <ul aria-label={t('succession.after')} className="space-y-1">
            {scenario.split.map((l, i) => {
              const own = l.shares === 0 ? null : l.bare === 0 ? shares(l.shares) : l.bare === l.shares ? t('succession.after_bare', { count: l.bare, shown: shares(l.bare) })
                : t('succession.after_part_bare', { count: l.bare, total: shares(l.shares), shown: shares(l.bare) });
              const use = l.useOf > 0 ? t('succession.after_use', { count: l.useOf, shown: shares(l.useOf) }) : null;
              return <li key={i}>{nameOf(l)} : {[own, use].filter(Boolean).join(' + ')}</li>;
            })}
          </ul>
        </div>
        <Folded label={t('succession.steps')} hasError={false}>
          {scenario.heirs.map((h, i) => (
            <div key={i} className="max-w-xl text-sm">
              <h4 className="font-medium">{nameOf(h)}</h4>
              <dl className="[&>div]:flex [&>div]:justify-between [&>div]:gap-4 [&_dd]:tabular-nums">
                <div><dt>{t('succession.col_received')}</dt><dd>{euros(h.received)}</dd></div>
                {directionOf(h.giftsCounted) === 'flat' ? null : <div><dt>{t('succession.past_gifts')}</dt><dd>{euros(h.giftsCounted)}</dd></div>}
                <div><dt>{t('family.allowance')}</dt><dd>{allowance(h)}</dd></div>
                <div><dt>{t('succession.taxable')}</dt><dd>{euros(h.taxable)}</dd></div>
                {h.brackets.map((b, n) => <div key={n}><dt>{t('succession.bracket', { rate: toFieldAmount(b.ratePercent), amount: euros(b.amount) })}</dt><dd>{euros(b.duties)}</dd></div>)}
                <div className="font-medium"><dt>{t('succession.col_duties')}</dt><dd>{euros(h.duties)}</dd></div>
              </dl>
            </div>
          ))}
        </Folded>
      </div>
    </Section>
  );
}
