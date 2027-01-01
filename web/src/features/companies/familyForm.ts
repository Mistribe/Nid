import type { TFunction } from 'i18next';
import { z } from 'zod';
import type { CompanyDetail, FamilyBody, FamilyView } from '@/api/companies';
import { pastDate } from '@/components/form/pastDate';
import { directionOf, ISO_DATE, toFieldAmount, toWireAmount } from '@/lib/amount';
import { todayIso } from '@/lib/today';
import '@/locales/companies';
import '@/locales/forms';

const AMOUNT = /^\d{1,12}(?:[.,]\d{1,2})?$/;
const PERCENT = /^\d{1,3}(?:[.,]\d{1,2})?$/;

/** `who`: `person:<id>` (the household), `partner:<id>` (the SCI, outside the household) or `other`, known by `name`. `key` names the row in this form only. */
const relative = z.object({ key: z.string(), who: z.string(), name: z.string(), birthDate: z.string(), ofCouple: z.string() });
export type RelativeRow = z.infer<typeof relative>;
const gift = z.object({ to: z.string(), on: z.string(), amount: z.string(), exempt: z.boolean() });

const shape = z.object({
  union: z.string(), regime: z.string(), sharesOfCouple: z.string(), partnerSharesOfCouple: z.string(), spouse: relative,
  children: z.array(relative), parents: z.array(relative), siblings: z.array(relative),
  gifts: z.array(gift), giftBetweenSpouses: z.string(),
  /** The heir the will names: a row's key, `other` (then `willOther`) or nobody. */
  will: z.string(), willTo: z.string(), willLink: z.string(), willOther: relative, willPercent: z.string(),
  assets: z.string(), otherAssets: z.string(),
});
export type FamilyValues = z.infer<typeof shape>;
export type FamilyList = 'children' | 'parents' | 'siblings';

/** The step of each field: « Continuer » checks them, and a refusal of the server goes back to the one that holds its field. */
export const FAMILY_STEPS = {
  couple: ['union', 'regime', 'sharesOfCouple', 'partnerSharesOfCouple', 'spouse'],
  children: ['children', 'parents', 'siblings'],
  gifts: ['gifts', 'giftBetweenSpouses', 'will', 'willTo', 'willLink', 'willOther', 'willPercent'],
  assets: ['assets', 'otherAssets'],
} as const;

let added = 0;
export const newRelative = (key = `r${++added}`): RelativeRow => ({ key, who: '', name: '', birthDate: '', ofCouple: '' });
export const newGift = () => ({ to: '', on: '', amount: '', exempt: false });

const yesNo = (value: boolean) => (value ? 'yes' : 'no');

/** Whether the spouse is a partner of the SCI too: their shares may belong to the couple. */
export const isPartner = (company: CompanyDetail, who: string) =>
  who.startsWith('partner:') || company.partners.some((p) => p.personId && who === `person:${p.personId}`);

/** The people the steps before name, those an answer has since hidden left out. */
export function named(v: FamilyValues): { row: RelativeRow; link: string; path: string }[] {
  const rows = (link: string, list: FamilyList) => v[list].map((row, i) => ({ row, link, path: `${list}.${i}` }));
  return [
    ...(v.union === 'married' || v.union === 'pacs' ? [{ row: v.spouse, link: 'partner', path: 'spouse' }] : []),
    ...(v.children.length > 0 ? rows('child', 'children') : [...rows('parent', 'parents'), ...rows('sibling', 'siblings')]),
  ];
}

export function familyValues(view: FamilyView, company: CompanyDetail, outside: boolean): FamilyValues {
  // Answers to questions the recorded situation never asked stay blank, or changing the couple would answer them silently.
  const married = view.set && view.union === 'married';
  const community = married && view.regime === 'community';
  const rows = view.relatives.map((r) => ({
    link: r.link, gifts: r.gifts, willPercent: r.willPercent,
    row: { ...newRelative(), who: r.personId ? `person:${r.personId}` : r.partnerId ? `partner:${r.partnerId}` : 'other', name: r.partnerId ? '' : r.name ?? '',
      birthDate: r.birthDate ?? '', ofCouple: married ? yesNo(r.ofCouple) : '' },
  }));
  const of = (link: string) => rows.filter((r) => r.link === link).map((r) => r.row);
  const spouse = of('partner')[0] ?? newRelative('spouse');
  const values: FamilyValues = {
    union: view.set ? view.union : '', regime: view.regime ?? '', sharesOfCouple: community ? yesNo(view.sharesOfCouple) : '',
    partnerSharesOfCouple: community && isPartner(company, spouse.who) ? yesNo(view.partnerSharesOfCouple) : '', spouse,
    children: of('child'), parents: of('parent'), siblings: of('sibling'), giftBetweenSpouses: yesNo(view.giftBetweenSpouses),
    gifts: [], will: 'no', willTo: '', willLink: '', willOther: newRelative('will'), willPercent: '',
    assets: view.otherAssets != null || outside ? 'typed' : 'known', otherAssets: toFieldAmount(view.otherAssets ?? ''),
  };
  const shown = new Set(named(values).map((n) => n.row.key));
  values.gifts = rows.filter((r) => shown.has(r.row.key)).flatMap((r) => r.gifts.map((g) => ({ to: r.row.key, on: g.on, amount: toFieldAmount(g.amount), exempt: g.exempt })));
  const heir = rows.find((r) => r.willPercent != null);
  if (heir) {
    Object.assign(values, { will: 'yes', willPercent: toFieldAmount(heir.willPercent!) });
    if (shown.has(heir.row.key)) values.willTo = heir.row.key;
    else Object.assign(values, { willTo: 'other', willLink: heir.link, willOther: heir.row });
  }
  return values;
}

/** The server's own rules, said before sending; each on its field. */
export const familySchema = (t: TFunction, company: CompanyDetail, outside: boolean) => shape.superRefine((v, ctx) => {
  const issue = (path: string, message: string) => ctx.addIssue({ code: 'custom', path: path.split('.').map((p) => (/^\d+$/.test(p) ? Number(p) : p)), message });
  const needed = (path: keyof FamilyValues) => { if (v[path] === '') issue(path, t('edit.required')); };
  const seen = new Set<string>();
  const person = (row: RelativeRow, path: string) => {
    if (row.who === '') issue(`${path}.who`, t('edit.required'));
    else if (row.who !== 'other') { if (seen.has(row.who)) issue(`${path}.who`, t('family.twice')); seen.add(row.who); }
    else if (row.name.trim() === '') issue(`${path}.name`, t('edit.required'));
    else if (row.name.trim().length > 100) issue(`${path}.name`, t('family.name_too_long'));
  };
  const people = named(v);
  const married = v.union === 'married';
  needed('union');
  if (married) {
    needed('regime');
    if (v.regime === 'community') { needed('sharesOfCouple'); if (isPartner(company, v.spouse.who)) needed('partnerSharesOfCouple'); }
    const { birthDate, who } = v.spouse;
    if (birthDate === '' ? who !== '' && !who.startsWith('person:') : !ISO_DATE.test(birthDate)) issue('spouse.birthDate', t('edit.required'));
    else if (birthDate > todayIso()) issue('spouse.birthDate', t('field_error.core_date_in_future'));
    v.children.forEach((c, i) => { if (c.ofCouple === '') issue(`children.${i}.ofCouple`, t('edit.required')); });
  }
  people.forEach(({ row, path }) => person(row, path));
  if (v.children.length === 0 && v.parents.length > 2) issue('parents.2.who', t('family.two_parents'));
  v.gifts.forEach((g, i) => {
    if (!people.some((p) => p.row.key === g.to)) issue(`gifts.${i}.to`, t('edit.required'));
    const on = pastDate(t).safeParse(g.on);
    if (!on.success) issue(`gifts.${i}.on`, on.error.issues[0]!.message);
    if (!AMOUNT.test(g.amount.trim()) || directionOf(toWireAmount(g.amount.trim())) === 'flat') issue(`gifts.${i}.amount`, t('company_form.amount_format'));
  });
  if (v.will === 'yes') {
    if (v.willTo === 'other') { needed('willLink'); person(v.willOther, 'willOther'); }
    else if (!people.some((p) => p.row.key === v.willTo)) issue('willTo', t('edit.required'));
    const percent = v.willPercent.trim().replace(',', '.');
    if (!PERCENT.test(percent) || Number(percent) <= 0 || Number(percent) > 100) issue('willPercent', t('family.percent_format'));
  }
  if ((outside || v.assets === 'typed') && !AMOUNT.test(v.otherAssets.trim())) issue('otherAssets', t('company_form.zero_format'));
});

/** The request, and where each of its fields is in this form: what an answer hides is not sent. */
export function familyBody(v: FamilyValues, company: CompanyDetail, version: number): { body: FamilyBody; pathOf: (server: string) => string | undefined } {
  const married = v.union === 'married';
  const community = married && v.regime === 'community';
  const will = v.will === 'yes';
  const people = [...named(v), ...(will && v.willTo === 'other' ? [{ row: { ...v.willOther, key: 'other' }, link: v.willLink, path: 'willOther' }] : [])];
  const giftsOf = people.map(({ row }) => v.gifts.flatMap((g, i) => (g.to === row.key ? [{ g, i }] : [])));
  const body: FamilyBody = {
    version, union: v.union, regime: married ? v.regime : null, sharesOfCouple: community && v.sharesOfCouple === 'yes',
    partnerSharesOfCouple: community && isPartner(company, v.spouse.who) && v.partnerSharesOfCouple === 'yes', giftBetweenSpouses: married && v.giftBetweenSpouses === 'yes',
    relatives: people.map(({ row, link }, n) => ({
      link, ...(row.who === 'other' ? { name: row.name.trim() } : row.who.startsWith('person:') ? { personId: row.who.slice(7) } : { partnerId: row.who.slice(8) }),
      ...(link === 'partner' && married && row.birthDate ? { birthDate: row.birthDate } : {}), ofCouple: link === 'child' && married && row.ofCouple === 'yes',
      gifts: giftsOf[n]!.map(({ g }) => ({ on: g.on, amount: toWireAmount(g.amount.trim()), exempt: g.exempt })),
      ...(will && v.willTo === row.key ? { willPercent: toWireAmount(v.willPercent.trim()) } : {}),
    })),
    otherAssets: v.assets === 'typed' ? toWireAmount(v.otherAssets.trim()) : null,
  };
  const pathOf = (server: string) => {
    const [, r, field, g, sub] = /^relatives\[(\d+)\]\.(\w+)(?:\[(\d+)\]\.(\w+))?$/.exec(server) ?? [];
    if (r === undefined) return ['union', 'regime', 'otherAssets'].includes(server) ? server : undefined;
    const at = people[Number(r)];
    if (!at) return undefined;
    if (field === 'gifts') { const own = giftsOf[Number(r)]![Number(g)]; return own && sub ? `gifts.${own.i}.${sub}` : undefined; }
    if (field === 'willPercent') return 'willPercent';
    if (field === 'link') return at.path === 'willOther' ? 'willLink' : undefined;
    return `${at.path}.${field === 'personId' || field === 'partnerId' ? 'who' : field}`;
  };
  return { body, pathOf };
}
