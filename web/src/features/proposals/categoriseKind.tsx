import { useTranslation } from 'react-i18next';
import { formatLocalDate } from '@/components/LocalDate';
import { formatMoney } from '@/components/Money';
import { Section } from '@/components/page/Section';
import { SortableTable } from '@/components/page/SortableTable';
import { notEditable, type KindUi } from './kindParts';
import '@/locales/proposals';

type CategorisePayload = { lines: { transactionId: string; categoryId: string }[] };
type Line = { transactionId: string; bookedOn: string; label: string; accountName: string; amount: string; currency: string; current: string | null; proposed: string | null; applies: boolean };
type CategorisePreview = { count?: number; hidden?: number; lines?: Line[] };

/** A phone lists the lines instead: the proposed category is never a column to scroll to. */
function Lines({ caption, lines }: { caption: string; lines: Line[] }) {
  const { t } = useTranslation();
  const none = t('proposal.preview.none');
  return (
    <SortableTable<Line> caption={caption} rows={lines} rowKey={(l) => l.transactionId}
      columns={[
        { id: 'date', header: t('proposal.categorise.date'), cell: (l) => formatLocalDate(l.bookedOn, 'short') },
        // A bank label may be one long reference: it breaks anywhere, so it never sets the table's width.
        { id: 'label', header: t('proposal.categorise.label'), wrap: true, className: 'min-w-32 wrap-anywhere', cell: (l) => l.label },
        { id: 'account', header: t('proposal.categorise.account'), wrap: true, className: 'min-w-28', cell: (l) => l.accountName },
        { id: 'amount', header: t('proposal.categorise.amount'), align: 'end', cell: (l) => formatMoney(l) },
        { id: 'current', header: t('proposal.categorise.current'), wrap: true, cell: (l) => l.current ?? none },
        { id: 'proposed', header: t('proposal.categorise.proposed'), wrap: true, className: 'min-w-28', cell: (l) => <strong className="font-medium">{l.proposed ?? none}</strong> },
      ]}
      mobile={(l) => (
        <div className="space-y-1">
          <p className="flex justify-between gap-3"><span className="min-w-0 wrap-anywhere">{l.label}</span><span className="shrink-0 tabular-nums">{formatMoney(l)}</span></p>
          <p className="text-sm text-muted-foreground">{formatLocalDate(l.bookedOn, 'short')} · {l.accountName}</p>
          <p className="text-sm text-muted-foreground">{t('proposal.categorise.current_is', { name: l.current ?? none })}</p>
          <p className="text-sm font-medium">{t('proposal.categorise.proposed_is', { name: l.proposed ?? none })}</p>
        </div>
      )} />
  );
}

/** Spec §Hints and the assistant: the lines the viewer reads, as the server gives them, those approving changes apart from the others. */
function CategorisePreviewView({ preview }: { preview: unknown }) {
  const { t } = useTranslation();
  const { count = 0, hidden = 0, lines = [] } = preview as CategorisePreview;
  const applied = lines.filter((l) => l.applies);
  const left = lines.filter((l) => !l.applies);
  // Counts of lines, not amounts; a hidden line is never applied.
  const unchanged = count - applied.length;
  const told = [
    applied.length > 0 ? t('proposal.categorise.will_apply', { count: applied.length }) : null,
    unchanged > 0 ? t('proposal.categorise.will_leave', { count: unchanged }) : null,
    hidden > 0 ? t('proposal.categorise.hidden', { count: hidden }) : null,
  ];
  return (
    <div className="space-y-6">
      <p>{told.filter(Boolean).join(' ')}</p>
      {applied.length > 0 ? <Lines caption={t('proposal.categorise.to_apply')} lines={applied} /> : null}
      {left.length > 0 ? (
        <Section title={t('proposal.categorise.left')}>
          <p className="text-sm text-muted-foreground">{t('proposal.categorise.left_why')}</p>
          <Lines caption={t('proposal.categorise.left')} lines={left} />
        </Section>
      ) : null}
    </div>
  );
}

export const categorise: KindUi = {
  label: 'proposals.kind.categorise',
  summary: (t, p) => t('proposals.summary.categorise', { count: ((p.editedPayload ?? p.payload) as CategorisePayload).lines.length }),
  Preview: CategorisePreviewView,
  ...notEditable((t) => t('proposal.categorise.as_proposed')),
  nothing: (t, _values, _original, preview) =>
    (preview as CategorisePreview | null)?.lines?.every((l) => !l.applies) ? t('proposal.categorise.nothing') : undefined,
  targetless: true,
  link: () => undefined,
  // appliedRefs holds the lines categorised; the payload's others were skipped. Counts of lines, not amounts.
  outcome: (t, p) => {
    const total = ((p.editedPayload ?? p.payload) as CategorisePayload).lines.length;
    return `${t('proposal.categorise.applied', { count: p.appliedRefs.length })}, ${t('proposal.categorise.unchanged', { count: total - p.appliedRefs.length })}`;
  },
};
