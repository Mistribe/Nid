import { useQueryClient } from '@tanstack/react-query';
import { useParams } from '@tanstack/react-router';
import { Plus } from 'lucide-react';
import { lazy, Suspense, useState } from 'react';
import { useTranslation } from 'react-i18next';
import { toast } from 'sonner';
import { useApi } from '@/api/ApiProvider';
import { ASSET, ASSET_ARCHIVE, ASSET_OWNERSHIP_COST, ASSET_UNARCHIVE, invalidateAssets } from '@/api/assets';
import { present, toProblem } from '@/api/errors';
import { AccessBadge } from '@/components/AccessBadge';
import { ErrorPage } from '@/components/ErrorPage';
import { LocalDate } from '@/components/LocalDate';
import { Money } from '@/components/Money';
import { OwnerChips } from '@/components/OwnerChips';
import { SharingBadges } from '@/components/ownership/SharingBadges';
import { SharingMenu } from '@/components/ownership/SharingMenu';
import { DetailTabs, useDetailTab } from '@/components/page/DetailTabs';
import { PageHeader } from '@/components/page/PageHeader';
import { PageSkeleton } from '@/components/page/skeletons';
import { StatLine } from '@/components/page/StatLine';
import { PageTrail } from '@/components/page/trail';
import { ProblemMessage } from '@/components/ProblemMessage';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { ItemDocuments } from '@/features/documents/ItemDocuments';
import { EditAssetDialog } from './EditAssetDialog';
import { energyText, kindText } from './format';
import { MileageDialog } from './MileageDialog';
import { AssetCostsSection } from './costs/AssetCostsSection';
import { AssetLoansSection } from './loans/AssetLoansSection';
import { AssetSubscriptionsSection } from './subscriptions/AssetSubscriptionsSection';
import { AssetValuationDialog } from './valuations/AssetValuationForm';
import { AssetValuationsSection } from './valuations/AssetValuationsSection';
import '@/locales/assets';
import '@/locales/deletion';
import '@/locales/documents';

const DeleteItemFlow = lazy(() => import('@/components/DeleteItemFlow'));
const TABS = ['valuations', 'costs', 'loans', 'subscriptions', 'documents'] as const;

/**
 * An asset: its value inline under the title (with « prix d’achat » while the purchase price stands in for a valuation), its
 * purchase and, for a metal, its weight and fineness, for a vehicle its registration, mileage, horsepower and energy; then the values and the documents. Editing, archiving and deleting are the header's.
 */
export function AssetDetailPage() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const queryClient = useQueryClient();
  const { id } = useParams({ from: '/other-assets/$id' });
  const answer = $api.useQuery('get', ASSET, { params: { path: { id } } });
  // #650: a vehicle's monthly cost over the last 12 months, the same answer the « Frais » tab opens on.
  const ownership = $api.useQuery('get', ASSET_OWNERSHIP_COST, { params: { path: { id }, query: {} } }, { enabled: answer.data?.kind === 'vehicle' });
  const [tab, setTab] = useDetailTab(TABS);
  const [dialog, setDialog] = useState<'edit' | 'depreciation' | 'value' | 'mileage' | 'delete' | null>(null);
  const done = () => { void invalidateAssets(queryClient); };
  const archive = $api.useMutation('post', ASSET_ARCHIVE, { onSuccess: () => { done(); toast.success(t('assets_detail.archived_done')); } });
  const unarchive = $api.useMutation('post', ASSET_UNARCHIVE, { onSuccess: () => { done(); toast.success(t('assets_detail.unarchived_done')); } });
  const asset = answer.data;
  const crumbs = [{ label: t('nav.assets'), to: '/other-assets' as const }];

  if (answer.error) return <ErrorPage problem={present(toProblem(answer.error))} crumbs={crumbs} onRetry={() => void answer.refetch()} />;
  if (!asset) return <article className="space-y-6"><PageTrail crumbs={crumbs} /><PageSkeleton label={t('assets_detail.loading')} actions={2} stats={4} tabs={3} /></article>;

  const toggle = asset.archived ? unarchive : archive;
  // The linked contract (the insurance) due first: ISO dates sort as text.
  const contract = asset.subscriptions.filter((s) => s.nextDeadline).sort((a, b) => a.nextDeadline!.localeCompare(b.nextDeadline!))[0];
  const actions = (
    <>
      {asset.canWrite ? (
        <>
          <Button type="button" onClick={() => setDialog('value')}><Plus aria-hidden="true" />{t('assets_valuations.add')}</Button>
          <Button type="button" variant="outline" onClick={() => setDialog('edit')}>{t('assets_form.edit')}</Button>
        </>
      ) : null}
      <SharingMenu item={id} onAnnounce={toast.success} shared={asset.canWrite && asset.visibility === 'shared'} label={t('page.more_actions')}
        trailing={asset.canWrite ? [
          ...(asset.kind === 'vehicle' ? [{ label: t('assets_form.update_mileage'), onSelect: () => setDialog('mileage') }] : []),
          { label: t(asset.archived ? 'assets_detail.unarchive' : 'assets_detail.archive'), onSelect: () => { if (!toggle.isPending) toggle.mutate({ params: { path: { id } } }); } },
          { label: t('deletion.menu'), destructive: true, onSelect: () => setDialog('delete') },
        ] : []} />
    </>
  );
  const figures = [
    { label: t('assets_detail.value'),
      hint: asset.valueEstimated && asset.valueOn
        ? <>{t(asset.valueFromPurchase ? 'assets_detail.estimated_from_purchase' : 'assets_detail.estimated_from_value')} <LocalDate value={asset.valueOn} />{asset.valueBase ? <> (<Money value={asset.valueBase} />)</> : null}</>
        : asset.valueOn ? <LocalDate value={asset.valueOn} /> : undefined,
      value: asset.value ? <span className="inline-flex flex-wrap items-center gap-2"><Money value={asset.value} />{asset.valueEstimated ? <Badge variant="secondary">{t('assets_detail.estimated')}</Badge> : asset.valueFromPurchase ? <Badge variant="secondary">{t('assets_detail.from_purchase')}</Badge> : null}</span> : '—' },
    // #188: the server's figure, only while a readable loan finances the asset.
    ...(asset.netValue ? [{ label: t('assets_detail.net_value'), hint: asset.fxMissing ? <span className="text-status-warning-text">{t('assets_loans.fx_missing')}</span> : t('assets_detail.net_value_hint'), value: <Money value={asset.netValue} /> }] : []),
    ...(asset.kind === 'vehicle' && ownership.data ? [{ label: t('assets_ownership.monthly'), tip: t('assets_ownership.tip'),
      hint: <>{t('assets_ownership.monthly_hint')}{ownership.data.incomplete ? <> · <span className="text-status-warning-text">{t('assets_ownership.partial')}</span></> : null}</>,
      value: <><Money value={ownership.data.monthly} /> {t('assets_ownership.a_month')}</> }] : []),
    ...(asset.kind === 'vehicle' && ownership.data?.perKm ? [{ label: t('assets_ownership.per_km_label'),
      hint: ownership.data.incomplete ? <span className="text-status-warning-text">{t('assets_ownership.partial')}</span> : undefined, value: <Money value={ownership.data.perKm} /> }] : []),
    // #651: the dates not to miss, the server's: the next inspection (suggested or the household's), the next service, the linked contract's next deadline.
    ...(asset.nextInspection ? [{ label: t('assets_detail.next_inspection'),
      tip: t(`assets_detail.inspection_from_${asset.nextInspection.basis === 'registration' ? 'registration' : asset.nextInspection.basis === 'last_inspection' ? 'last' : 'household'}`),
      value: <span className="inline-flex flex-wrap items-center gap-2"><LocalDate value={asset.nextInspection.on} />{asset.nextInspection.overdue ? <Badge variant="destructive">{t('assets_detail.overdue')}</Badge> : null}</span> }] : []),
    ...(asset.nextServiceOn ? [{ label: t('assets_detail.next_service'), value: <LocalDate value={asset.nextServiceOn} /> }] : []),
    ...(contract?.nextDeadline ? [{ label: t('assets_detail.contract_deadline'), hint: contract.name, value: <LocalDate value={contract.nextDeadline} /> }] : []),
    ...(asset.depreciationRate != null ? [{ label: t('assets_detail.depreciation'), value: t('assets_detail.per_year', { value: asset.depreciationRate.toLocaleString('fr-FR') }) }] : []),
    ...(asset.purchasedOn ? [{ label: t('assets_detail.purchased_on'), value: <LocalDate value={asset.purchasedOn} /> }] : []),
    ...(asset.purchasePrice ? [{ label: t('assets_detail.purchased_for'), value: <Money value={asset.purchasePrice} /> }] : []),
    ...(asset.weightGrams != null ? [{ label: t('assets_detail.weight'), value: t('assets_detail.grams', { value: asset.weightGrams.toLocaleString('fr-FR') }) }] : []),
    ...(asset.fineness != null ? [{ label: t('assets_detail.fineness'), value: t('assets_detail.per_mille', { value: asset.fineness.toLocaleString('fr-FR') }) }] : []),
    ...(asset.registeredOn ? [{ label: t('assets_detail.registered_on'), value: <LocalDate value={asset.registeredOn} /> }] : []),
    ...(asset.mileageKm != null ? [{ label: t('assets_detail.mileage'), hint: asset.mileageOn ? <LocalDate value={asset.mileageOn} /> : undefined, value: t('assets_detail.km', { value: asset.mileageKm.toLocaleString('fr-FR') }) }] : []),
    ...(asset.fiscalHp != null ? [{ label: t('assets_detail.fiscal_hp'), value: t('assets_detail.cv', { value: asset.fiscalHp }) }] : []),
    ...(asset.energy ? [{ label: t('assets_detail.energy'), value: energyText(t, asset.energy) }] : []),
  ];

  return (
    <article className="space-y-6">
      <PageHeader crumbs={crumbs} title={asset.name} actions={actions}
        meta={(
          <>
            <span className="text-sm text-muted-foreground">{kindText(t, asset.kind)}</span>
            <AccessBadge access={asset.visibility === 'private' ? 'private' : 'shared'} /><SharingBadges item={id} />
            {asset.archived ? <Badge variant="secondary">{t('assets_detail.archived')}</Badge> : null}
            <OwnerChips owners={asset.owners} />
          </>
        )}>
        <section aria-label={t('assets_detail.figures')}><StatLine items={figures} /></section>
      </PageHeader>
      {asset.canWrite ? null : <p>{t('assets_detail.read_only')}</p>}
      {/* #778: an old purchase price is all Nid knows of the value: ask for a newer one (or, for a vehicle, the depreciation rule). */}
      {asset.valueStale ? (
        <div className="flex flex-wrap items-center gap-x-4 gap-y-2 rounded-lg border bg-muted/40 px-3 py-2 text-sm">
          <p>{t(asset.kind === 'vehicle' ? 'assets_detail.stale_vehicle' : 'assets_detail.stale')}</p>
          {asset.canWrite ? (
            <span className="flex flex-wrap gap-2">
              <Button type="button" size="sm" variant="outline" onClick={() => setDialog('value')}>{t('assets_valuations.add')}</Button>
              {asset.kind === 'vehicle' ? <Button type="button" size="sm" variant="outline" onClick={() => setDialog('depreciation')}>{t('assets_detail.stale_depreciation')}</Button> : null}
            </span>
          ) : null}
        </div>
      ) : null}
      {archive.error || unarchive.error ? <ProblemMessage problem={present(toProblem(archive.error ?? unarchive.error))} /> : null}
      {asset.note ? <p>{asset.note}</p> : null}
      {asset.canWrite && dialog === 'delete' ? <Suspense fallback={null}><DeleteItemFlow kind="assets.delete_asset" id={id} onClose={() => setDialog(null)} /></Suspense> : null}
      {asset.canWrite && (dialog === 'edit' || dialog === 'depreciation') ? <EditAssetDialog asset={asset} depreciation={dialog === 'depreciation'} onClose={() => setDialog(null)} onDone={(m) => { setDialog(null); toast.success(m); }} /> : null}
      {asset.canWrite && dialog === 'mileage' ? <MileageDialog asset={asset} onClose={() => setDialog(null)} onDone={(m) => { setDialog(null); toast.success(m); }} /> : null}
      {asset.canWrite && dialog === 'value' ? <AssetValuationDialog asset={asset} onClose={() => setDialog(null)} onDone={(m) => { setDialog(null); toast.success(m); }} /> : null}
      <DetailTabs value={tab} onChange={setTab} tabs={[
        { id: 'valuations', label: t('assets_detail.tab_valuations'), content: <AssetValuationsSection asset={asset} /> },
        // #649: the running costs are a vehicle's; another asset shows them only while it still holds some (history).
        ...(asset.kind === 'vehicle' || asset.hasCosts ? [{ id: 'costs' as const, label: t('assets_costs.tab'), content: <AssetCostsSection asset={asset} onTab={setTab} /> }] : []),
        { id: 'loans', label: t('assets_loans.tab'), content: <AssetLoansSection asset={asset} /> },
        { id: 'subscriptions', label: t('assets_subscriptions.tab'), content: <AssetSubscriptionsSection asset={asset} /> },
        { id: 'documents', label: t('documents_item.title'), content: <ItemDocuments itemId={asset.id} canWrite={asset.canWrite} defaultRole="invoice" /> },
      ]} />
    </article>
  );
}
