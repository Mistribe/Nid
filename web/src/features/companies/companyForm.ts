import type { TFunction } from 'i18next';
import { z } from 'zod';
import type { CompanyDetail, CompanyStatement } from '@/api/companies';
import type { components } from '@/api/schema';
import { pastDate } from '@/components/form/pastDate';
import { directionOf, toFieldAmount, toWireAmount } from '@/lib/amount';
import { todayIso } from '@/lib/today';
import '@/locales/companies';
import '@/locales/investments';
import '@/locales/forms';

/** Zero or more, two decimals at most, below 10¹², a comma or a dot: the server's bounds. */
const AMOUNT = /^\d{1,12}(?:[.,]\d{1,2})?$/;
const SHARES = /^[1-9]\d{0,8}$/;

const required = (t: TFunction) => z.string().trim().min(1, t('edit.required')).max(100, t('investments_form.name_too_long'));
const note = (t: TFunction) => z.string().max(2000, t('investments_form.note_too_long'));

const partner = z.object({ partnerId: z.string(), kind: z.enum(['person', 'outside']), personId: z.string(), name: z.string(), shares: z.string() });
export type PartnerRow = z.infer<typeof partner>;

export const companyShape = (t: TFunction) => ({ name: required(t), houseLabel: required(t), note: note(t) });
export const partnersShape = { partners: z.array(partner) };
export type PartnersValues = { partners: PartnerRow[] };

/** Each amount as typed; `owed` by partner id, empty meaning nothing. */
export const statementShape = (t: TFunction) => ({
  statement: z.object({
    asOf: pastDate(t),
    houseValue: z.string().trim().regex(AMOUNT, t('company_form.amount_format')).refine((v) => directionOf(toWireAmount(v)) !== 'flat', t('company_form.amount_format')),
    loanBalance: z.string().trim().regex(AMOUNT, t('company_form.zero_format')),
    owed: z.record(z.string(), z.string()),
    note: note(t),
  }),
});
export type StatementValues = PartnersValues & { statement: { asOf: string; houseValue: string; loanBalance: string; owed: Record<string, string>; note: string } };

/** The partners' rules, the server's: whole shares, nobody twice, at least one person of the household. */
export function checkPartners({ partners }: PartnersValues, ctx: z.RefinementCtx, t: TFunction): void {
  const issue = (path: (string | number)[], message: string) => ctx.addIssue({ code: 'custom', path, message });
  const seen = new Set<string>();
  partners.forEach((p, i) => {
    if (!SHARES.test(p.shares.trim())) issue(['partners', i, 'shares'], t('company_form.shares_format'));
    if (p.kind === 'outside') {
      const name = required(t).safeParse(p.name);
      if (!name.success) issue(['partners', i, 'name'], name.error.issues[0]!.message);
    } else if (p.personId === '') issue(['partners', i, 'personId'], t('edit.required'));
    else if (seen.has(p.personId)) issue(['partners', i, 'personId'], t('company_form.twice_partner'));
    else seen.add(p.personId);
  });
  if (partners.every((p) => p.kind === 'outside')) issue(['partners'], t('company_form.household_required'));
}

/** Only the sums of the partners shown: one typed for a partner since removed is not sent, so it refuses nothing either. */
export function checkOwed({ partners, statement }: StatementValues, ctx: z.RefinementCtx, t: TFunction): void {
  for (const { partnerId } of partners) {
    const typed = statement.owed[partnerId]?.trim() ?? '';
    if (typed !== '' && !AMOUNT.test(typed)) ctx.addIssue({ code: 'custom', path: ['statement', 'owed', partnerId], message: t('company_form.zero_format') });
  }
}

let added = 0;
/** A new row. Its id only names the partner within one request: the server gives the real one (`crypto.randomUUID` is missing over plain HTTP). */
export const newPartner = (personId = ''): PartnerRow =>
  ({ partnerId: `00000000-0000-4000-8000-${String(++added).padStart(12, '0')}`, kind: 'person', personId, name: '', shares: '' });

export const partnerRows = (company: CompanyDetail): PartnerRow[] => company.partners.map((p) => (
  { partnerId: p.id, kind: p.personId ? 'person' : 'outside', personId: p.personId ?? '', name: p.name ?? '', shares: String(p.shares) }));

export const partnersBody = (rows: PartnerRow[]): components['schemas']['CompanyPartnerBody'][] => rows.map((p) => (
  { id: p.partnerId, ...(p.kind === 'person' ? { personId: p.personId } : { name: p.name.trim() }), shares: Number(p.shares.trim()) }));

/** `from`: the statement corrected, or the last one, whose figures a new one starts from on today's date. */
export const statementValues = (from: CompanyStatement | undefined, editing: boolean): StatementValues['statement'] => ({
  asOf: editing && from ? from.asOf : todayIso(), houseValue: toFieldAmount(from?.houseValue ?? ''), loanBalance: toFieldAmount(from?.loanBalance ?? ''),
  owed: Object.fromEntries((from?.owed ?? []).map((o) => [o.partnerId, toFieldAmount(o.amount)])), note: editing ? from?.note ?? '' : '',
});

export function statementBody({ partners, statement: s }: StatementValues): components['schemas']['CompanyStatementBody'] {
  return {
    asOf: s.asOf, houseValue: toWireAmount(s.houseValue.trim()), loanBalance: toWireAmount(s.loanBalance.trim()),
    owed: partners.flatMap(({ partnerId }) => {
      const amount = toWireAmount(s.owed[partnerId]?.trim() ?? '');
      return directionOf(amount) === 'flat' ? [] : [{ partnerId, amount }];
    }),
    ...(s.note.trim() ? { note: s.note } : {}),
  };
}

type PartnerPath = 'partners' | `partners.${number}.${'personId' | 'name' | 'shares'}`;
export function partnerPath(path: string): PartnerPath | undefined {
  if (path === 'partners') return path;
  const [, i, field] = /^partners\[(\d+)\]\.(personId|name|shares)$/.exec(path) ?? [];
  return i === undefined ? undefined : `partners.${Number(i)}.${field as 'shares'}`;
}

/** The creation names them under `statement`, the server's rules and a statement's own request do not. */
export function statementPath(path: string): 'statement.asOf' | 'statement.houseValue' | 'statement.loanBalance' | 'statement.note' | undefined {
  const field = (['asOf', 'houseValue', 'loanBalance', 'note'] as const).find((f) => path === f || path === `statement.${f}`);
  return field && `statement.${field}`;
}
