import { zodResolver } from '@hookform/resolvers/zod';
import { useQueryClient } from '@tanstack/react-query';
import { useNavigate, useParams } from '@tanstack/react-router';
import { PlusIcon, XIcon } from 'lucide-react';
import { useRef, useState, type ReactNode } from 'react';
import { Controller, FormProvider, useFieldArray, useForm, useFormContext, type FieldPath } from 'react-hook-form';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { COMPANY, COMPANY_FAMILY, invalidateCompanies, type CompanyDetail, type FamilyView } from '@/api/companies';
import { present, toProblem } from '@/api/errors';
import { PERSONS } from '@/api/persons';
import { ErrorPage } from '@/components/ErrorPage';
import { ComboboxField } from '@/components/form/ComboboxField';
import { DateField } from '@/components/form/DateField';
import { Field } from '@/components/form/Field';
import { fieldErrorsOf } from '@/components/form/fieldErrors';
import { Segmented } from '@/components/form/Segmented';
import { SelectField } from '@/components/form/SelectField';
import { useSubmitErrors } from '@/components/form/useSubmitErrors';
import { InfoTip } from '@/components/InfoTip';
import { FormPage } from '@/components/page/FormPage';
import { PageSkeleton } from '@/components/page/skeletons';
import { StepForm } from '@/components/page/StepForm';
import { PageTrail } from '@/components/page/trail';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Button } from '@/components/ui/button';
import { Checkbox } from '@/components/ui/checkbox';
import { Input } from '@/components/ui/input';
import { presentRefusal } from '@/features/loans/refusal';
import { todayIso } from '@/lib/today';
import { FAMILY_STEPS, familyBody, familySchema, familyValues, isPartner, named, newGift, newRelative, type FamilyList, type FamilyValues } from './familyForm';
import { euros, usePartnerName } from './names';
import '@/locales/companies';
import '@/locales/loans';

type Path = FieldPath<FamilyValues>;

/** Succession spec, « The family situation »: what the estimate needs to know of one partner's family, in four steps. */
export function FamilyPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const { id, partnerId } = useParams({ from: '/companies/$id/partners/$partnerId/family' });
  const company = $api.useQuery('get', COMPANY, { params: { path: { id } } });
  // Not kept once the page closes: the form starts from the first answer it gets, which must not be the one from before a save.
  const family = $api.useQuery('get', COMPANY_FAMILY, { params: { path: { id, partnerId } } }, { gcTime: 0 });
  const nameOf = usePartnerName();
  const partner = company.data?.partners.find((p) => p.id === partnerId);
  const crumbs = [{ label: t('nav.properties'), to: '/properties' as const }, ...(company.data ? [{ label: company.data.name, to: '/companies/$id' as const, params: { id } }] : [])];
  const error = company.error ?? family.error;

  if (error) return <ErrorPage problem={present(toProblem(error))} crumbs={crumbs} onRetry={() => { void company.refetch(); void family.refetch(); }} />;
  if (!company.data || !family.data || !partner) return <article className="space-y-6"><PageTrail crumbs={crumbs} /><PageSkeleton label={t('family.loading')} /></article>;
  return (
    <FormPage crumbs={crumbs} title={t('family.title', { name: nameOf(partner) })}>
      {family.data.canEdit
        ? <FamilyForm company={company.data} partner={partner} name={nameOf(partner)} view={family.data} />
        : <p>{t('family.owners_only')}</p>}
    </FormPage>
  );
}

function FamilyForm({ company, partner, name, view }: { company: CompanyDetail; partner: CompanyDetail['partners'][number]; name: string; view: FamilyView }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const navigate = useNavigate();
  const outside = !partner.personId;
  // The version read with the values shown: a later refetch must not let this form overwrite what it did not show.
  const [read] = useState(view);
  const form = useForm<FamilyValues>({ resolver: zodResolver(familySchema(t, company, outside)), defaultValues: familyValues(read, company, outside) });
  const [reveal, setReveal] = useState<{ step: string } | null>(null);
  const pathOf = useRef<(server: string) => string | undefined>(() => undefined);
  const errors = useSubmitErrors(form.setError, (path) => pathOf.current(path) as Path | undefined);
  const save = $api.useMutation('put', COMPANY_FAMILY);
  const values = form.watch();
  const married = values.union === 'married';

  const submit = form.handleSubmit((v) => {
    errors.clear();
    const { body, pathOf: placed } = familyBody(v, company, read.version);
    pathOf.current = placed;
    save.mutate({ params: { path: { id: company.id, partnerId: partner.id } }, body }, {
      onSuccess: () => {
        void invalidateCompanies(queryClient);
        toast.success(t('family.saved'));
        void navigate({ to: '/companies/$id', params: { id: company.id }, search: { tab: 'succession', partner: partner.id } });
      },
      onError: (error) => {
        errors.onError(error);
        const roots = fieldErrorsOf(error).map((f) => placed(f.path)?.split('.')[0]);
        const step = (Object.keys(FAMILY_STEPS) as (keyof typeof FAMILY_STEPS)[]).find((s) => roots.some((r) => (FAMILY_STEPS[s] as readonly (string | undefined)[]).includes(r)));
        setReveal(step ? { step } : null);
      },
    });
  });

  const people = { company, partnerId: partner.id, personId: partner.personId ?? null };
  return (
    <FormProvider {...form}>
      {errors.problem ? <ProblemMessage problem={presentRefusal(t, save.error)} /> : null}
      <StepForm trigger={(fields) => form.trigger(fields as Path[])} pending={save.isPending} reveal={reveal} submitLabel={t('family.submit')} onSubmit={() => void submit()}
        steps={[
          { id: 'couple', title: t('family.step_couple'), fields: [...FAMILY_STEPS.couple], content: (
            <>
              <p className="text-sm text-muted-foreground">{t('family.who_sees')}</p>
              <Choice name="union" label={t('family.union', { name })} options={[['none', t('family.union_none')], ['pacs', t('family.union_pacs')], ['married', t('family.union_married')]]} />
              <p className="text-sm text-muted-foreground">{t('family.union_hint')}</p>
              {married ? (
                <Choice name="regime" label={t('family.regime')} tip={<InfoTip label={t('family.community')}>{t('family.community_tip')}</InfoTip>}
                  options={[['community', t('family.regime_community')], ['separation', t('family.regime_separation')], ['other', t('family.regime_other')]]} />
              ) : null}
              {married && values.regime === 'other' ? <p role="status" className="rounded-lg border bg-muted/40 px-3 py-2 text-sm">{t('family.regime_other_note')}</p> : null}
              {married || values.union === 'pacs' ? (
                <Person {...people} at="spouse" legend={t(married ? 'family.spouse' : 'family.pacs_partner')}>
                  {married ? (
                    <Controller name="spouse.birthDate" render={({ field, fieldState }) => (
                      <Field label={t('family.birth_date')} error={fieldState.error?.message} hint={values.spouse.who.startsWith('person:') ? t('family.birth_date_known') : undefined}>
                        {(c) => <DateField {...c} value={field.value as string} onChange={field.onChange} max={todayIso()} />}
                      </Field>
                    )} />
                  ) : null}
                </Person>
              ) : null}
              {married && values.regime === 'community' ? (
                <>
                  <Choice name="sharesOfCouple" label={t('family.shares_of', { name })} options={[['yes', t('family.of_couple')], ['no', t('family.of_one', { name })]]} />
                  {isPartner(company, values.spouse.who)
                    ? <Choice name="partnerSharesOfCouple" label={t('family.partner_shares_of')} options={[['yes', t('family.of_couple')], ['no', t('family.of_spouse')]]} /> : null}
                  <p className="text-sm text-muted-foreground">{t('family.shares_hint')}</p>
                </>
              ) : null}
            </>
          ) },
          { id: 'children', title: t('family.step_children'), fields: [...FAMILY_STEPS.children], content: (
            <>
              <People {...people} list="children" title={t('family.children')} add={t('family.add_child')} legend={(n) => t('family.child', { n })} ofCouple={married} />
              {values.children.length === 0 ? (
                <>
                  <p className="text-sm text-muted-foreground">{t('family.no_child')}</p>
                  <People {...people} list="parents" title={t('family.parents')} add={t('family.add_parent')} legend={(n) => t('family.parent', { n })} max={2} />
                  <People {...people} list="siblings" title={t('family.siblings')} add={t('family.add_sibling')} legend={(n) => t('family.sibling', { n })} />
                </>
              ) : <p className="text-sm text-muted-foreground">{t('family.grandchildren')}</p>}
            </>
          ) },
          { id: 'gifts', title: t('family.step_gifts'), fields: [...FAMILY_STEPS.gifts], content: <GiftsAndWill {...people} married={married} name={name} /> },
          { id: 'assets', title: t('family.step_assets'), fields: [...FAMILY_STEPS.assets], content: (
            <>
              <p className="text-sm text-muted-foreground">{t('family.assets_hint', { name })}</p>
              {outside ? null : (
                <Choice name="assets" label={t('family.assets')} options={[['known', t('family.assets_known', { amount: euros(read.knownAssets ?? '0') })], ['typed', t('family.assets_typed')]]} />
              )}
              {outside || values.assets === 'typed' ? <Text name="otherAssets" label={t('family.other_assets')} hint={t('family.other_assets_hint')} decimal /> : <p className="text-sm text-muted-foreground">{t('family.assets_known_hint')}</p>}
            </>
          ) },
        ]} />
    </FormProvider>
  );
}

/** A question with a few short answers; its error under it, as `Field` does for an input. */
function Choice({ name, label, options, tip }: { name: Path; label: string; options: [string, string][]; tip?: ReactNode }) {
  return (
    <Controller name={name} render={({ field, fieldState }) => (
      <div className="space-y-1">
        <div className="flex items-center gap-1.5 text-sm"><span aria-hidden="true">{label}</span>{tip}</div>
        <Segmented aria-label={label} {...(fieldState.error ? { 'aria-invalid': true as const } : {})} value={field.value as string} onValueChange={field.onChange}
          options={options.map(([value, text]) => ({ value, label: text }))} />
        {fieldState.error ? <p role="alert" className="text-sm text-destructive">{fieldState.error.message}</p> : null}
      </div>
    )} />
  );
}

function Text({ name, label, hint, decimal, tip }: { name: Path; label: string; hint?: string; decimal?: boolean; tip?: ReactNode }) {
  return (
    <Controller name={name} render={({ field, fieldState }) => (
      <Field label={label} hint={hint} tip={tip} error={fieldState.error?.message}>
        {(c) => <Input {...c} {...(decimal ? { inputMode: 'decimal' as const } : {})} value={field.value as string} onChange={field.onChange} onBlur={field.onBlur} />}
      </Field>
    )} />
  );
}

type PeopleProps = { company: CompanyDetail; partnerId: string; personId: string | null };

/** Someone of the household, another partner of the SCI, or a name. */
function Person({ company, partnerId, personId, at, legend, onRemove, children }: PeopleProps & {
  at: 'spouse' | 'willOther' | `${FamilyList}.${number}`; legend: string; onRemove?: () => void; children?: ReactNode;
}) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const persons = $api.useQuery('get', PERSONS).data ?? [];
  const { watch } = useFormContext<FamilyValues>();
  const who = watch(`${at}.who` as 'spouse.who');
  const options = [
    ...persons.filter((p) => p.id !== personId).map((p) => ({ value: `person:${p.id}`, label: p.displayName })),
    ...company.partners.filter((p) => !p.personId && p.id !== partnerId).map((p) => ({ value: `partner:${p.id}`, label: t('family.partner_option', { name: p.name ?? '' }) })),
    { value: 'other', label: t('family.someone_else') },
  ];
  return (
    <fieldset className="space-y-3 rounded-lg border p-3">
      <legend className="px-1 text-sm font-medium">{legend}</legend>
      <div className="flex items-start gap-2">
        <div className="grid min-w-0 flex-1 gap-3 sm:grid-cols-2">
          <Controller name={`${at}.who` as Path} render={({ field, fieldState }) => (
            <Field label={t('family.who')} error={fieldState.error?.message}>
              {(c) => <ComboboxField {...c} value={field.value as string} onValueChange={field.onChange} options={options} placeholder={t('family.pick')}
                searchPlaceholder={t('form.search')} empty={t('form.no_result')} />}
            </Field>
          )} />
          {who === 'other' ? <Text name={`${at}.name` as Path} label={t('family.name')} /> : null}
        </div>
        {onRemove ? <Button type="button" variant="ghost" size="icon" className="mt-6" aria-label={t('family.remove', { name: legend })} onClick={onRemove}><XIcon aria-hidden="true" /></Button> : null}
      </div>
      {children}
    </fieldset>
  );
}

function People({ list, title, add, legend, ofCouple = false, max = 50, ...people }: PeopleProps & {
  list: FamilyList; title: string; add: string; legend: (n: number) => string; ofCouple?: boolean; max?: number;
}) {
  const { t } = useTranslation();
  const { control } = useFormContext<FamilyValues>();
  const { fields, append, remove } = useFieldArray({ control, name: list });
  return (
    <section aria-label={title} className="space-y-3">
      <h2 className="font-medium">{title}</h2>
      {fields.map((field, i) => (
        <Person key={field.id} {...people} at={`${list}.${i}`} legend={legend(i + 1)} onRemove={() => remove(i)}>
          {ofCouple ? <Choice name={`${list}.${i}.ofCouple`} label={t('family.of_couple_child')} options={[['yes', t('family.yes')], ['no', t('family.no')]]} /> : null}
        </Person>
      ))}
      {fields.length < max ? <Button type="button" variant="ghost" size="sm" onClick={() => append(newRelative())}><PlusIcon aria-hidden="true" />{add}</Button> : null}
    </section>
  );
}

function GiftsAndWill({ married, name, ...people }: PeopleProps & { married: boolean; name: string }) {
  const { t } = useTranslation();
  const { $api } = useApi();
  const persons = $api.useQuery('get', PERSONS).data ?? [];
  const { control, watch } = useFormContext<FamilyValues>();
  const { fields, append, remove } = useFieldArray({ control, name: 'gifts' });
  const values = watch();
  const nameOf = (who: string, typed: string) => (who === 'other' ? typed : who.startsWith('person:') ? persons.find((p) => `person:${p.id}` === who)?.displayName
    : people.company.partners.find((p) => `partner:${p.id}` === who)?.name) ?? '';
  const heirs = named(values).map(({ row }) => ({ value: row.key, label: nameOf(row.who, row.name) }));
  const links = (['parent', 'sibling', 'nephew_niece', 'relative', 'other'] as const).map((link) => ({ value: link, label: t(`family.link.${link}`) }));
  return (
    <>
      <section aria-label={t('family.gifts')} className="space-y-3">
        <h2 className="flex items-center gap-1.5 font-medium">{t('family.gifts')}<InfoTip label={t('family.allowance')}>{t('family.allowance_tip')}</InfoTip></h2>
        <p className="text-sm text-muted-foreground">{t('family.gifts_hint', { name })}</p>
        {fields.map((field, i) => (
          <fieldset key={field.id} className="space-y-3 rounded-lg border p-3">
            <legend className="px-1 text-sm font-medium">{t('family.gift', { n: i + 1 })}</legend>
            <div className="flex items-start gap-2">
              <div className="grid min-w-0 flex-1 gap-3 sm:grid-cols-3">
                <Controller name={`gifts.${i}.to`} render={({ field: to, fieldState }) => (
                  <Field label={t('family.gift_to')} error={fieldState.error?.message}>{(c) => <SelectField {...c} value={to.value as string} onValueChange={to.onChange} options={heirs} placeholder={t('family.pick')} />}</Field>
                )} />
                <Controller name={`gifts.${i}.on`} render={({ field: on, fieldState }) => (
                  <Field label={t('family.gift_on')} error={fieldState.error?.message}>{(c) => <DateField {...c} value={on.value as string} onChange={on.onChange} max={todayIso()} />}</Field>
                )} />
                <Text name={`gifts.${i}.amount`} label={t('family.gift_amount')} decimal />
              </div>
              <Button type="button" variant="ghost" size="icon" className="mt-6" aria-label={t('family.remove', { name: t('family.gift', { n: i + 1 }) })} onClick={() => remove(i)}><XIcon aria-hidden="true" /></Button>
            </div>
            <Controller name={`gifts.${i}.exempt`} render={({ field: exempt }) => (
              <Field inline label={t('family.gift_exempt')} tip={<InfoTip label={t('family.gift_exempt')}>{t('family.gift_exempt_tip')}</InfoTip>}>
                {(c) => <Checkbox {...c} checked={exempt.value as boolean} onCheckedChange={(x) => exempt.onChange(x === true)} />}
              </Field>
            )} />
          </fieldset>
        ))}
        {heirs.length === 0 ? <p className="text-sm text-muted-foreground">{t('family.nobody')}</p>
          : <Button type="button" variant="ghost" size="sm" onClick={() => append(newGift())}><PlusIcon aria-hidden="true" />{t('family.add_gift')}</Button>}
      </section>
      <section aria-label={t('family.will_title')} className="space-y-3">
        <h2 className="flex items-center gap-1.5 font-medium">{t('family.will_title')}<InfoTip label={t('family.reserve')}>{t('family.reserve_tip')}</InfoTip></h2>
        <p className="text-sm">{t(people.company.visibility === 'private' ? 'family.will_private' : 'family.will_shared')}</p>
        {married ? <Choice name="giftBetweenSpouses" label={t('family.between_spouses')} options={[['no', t('family.no')], ['yes', t('family.yes')]]} /> : null}
        <Choice name="will" label={t('family.will')} options={[['no', t('family.no')], ['yes', t('family.yes')]]} />
        {values.will === 'yes' ? (
          <>
            <div className="grid gap-3 sm:grid-cols-2">
              <Controller name="willTo" render={({ field: to, fieldState }) => (
                <Field label={t('family.will_to')} error={fieldState.error?.message}>
                  {(c) => <SelectField {...c} value={to.value as string} onValueChange={to.onChange} options={[...heirs, { value: 'other', label: t('family.someone_else') }]} placeholder={t('family.pick')} />}
                </Field>
              )} />
              <Text name="willPercent" label={t('family.will_percent')} hint={t('family.will_hint')} decimal />
            </div>
            {values.willTo === 'other' ? (
              <Person {...people} at="willOther" legend={t('family.will_other')}>
                <Controller name="willLink" render={({ field: link, fieldState }) => (
                  <Field label={t('family.link_label', { name })} hint={t('family.link_hint')} error={fieldState.error?.message}>{(c) => <SelectField {...c} value={link.value as string} onValueChange={link.onChange} options={links} placeholder={t('family.pick')} />}</Field>
                )} />
              </Person>
            ) : null}
          </>
        ) : null}
      </section>
    </>
  );
}
