import type { components } from '@/api/schema';

export type TaxEstimate = components['schemas']['TaxEstimateView'];
export type TaxProfile = components['schemas']['TaxProfileView'];
export type TaxInputs = components['schemas']['TaxInputsView'];
export type TaxNotice = components['schemas']['TaxNoticeView'];
export type TaxResult = components['schemas']['TaxResultView'];
export type PinelCommitment = components['schemas']['PinelCommitment'];
/** Issue #233: the 2042 boxes the estimate fills, and what the household enters itself. */
export type TaxDeclaration = components['schemas']['TaxDeclarationView'];

export const TAX = '/api/v1/tax' as const;
/** The estimate starts with the 2025 incomes: the server refuses an earlier year, which shows its notices only. */
export const FIRST_ESTIMATE_YEAR = 2020;
export const TAX_PROFILE = '/api/v1/tax/profile/{year}' as const;
/** The withholding rates really applied in a year, sent whole. */
export const TAX_WITHHOLDING = '/api/v1/tax/withholding/{year}' as const;
export type WithholdingRateChange = components['schemas']['WithholdingRateChangeView'];
export const TAX_SIMULATE = '/api/v1/tax/simulate' as const;
/** Issue #410: what changed since the year before, line by line. */
export const TAX_CHANGES = '/api/v1/tax/changes' as const;

export const STATUSES = ['non_executive', 'executive', 'public'] as const;

export type Rental2044 = components['schemas']['Rental2044View'];

export const TAX_2044 = '/api/v1/tax/2044' as const;

export type SaleTax = components['schemas']['SaleTaxView'];
export type SaleItemView = components['schemas']['SaleItemView'];

export const TAX_SALE = '/api/v1/tax/sale' as const;

export const TAX_HISTORY = '/api/v1/tax/history' as const;
export type TaxYear = components['schemas']['TaxYearView'];
export type TaxStep = components['schemas']['TaxStepView'];
export type TaxBracket = components['schemas']['TaxBracketView'];
export type TaxPrevious = components['schemas']['TaxPreviousView'];
export type TaxDifferences = components['schemas']['TaxDifferencesView'];
