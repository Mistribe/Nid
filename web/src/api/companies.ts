import type { QueryClient } from '@tanstack/react-query';
import type { components } from '@/api/schema';
import { DASHBOARD } from './dashboard';
import { SERIES_POINTS } from './series';

export type CompanyList = components['schemas']['CompanyList'];
export type CompanySummary = components['schemas']['CompanySummary'];
export type CompanyDetail = components['schemas']['CompanyDetail'];
export type CompanyPartner = components['schemas']['CompanyPartnerView'];
export type CompanyStatement = components['schemas']['CompanyStatementView'];

export const COMPANIES = '/api/v1/realestate/companies' as const;
export const COMPANY = '/api/v1/realestate/companies/{id}' as const;
export const COMPANY_STATEMENTS = '/api/v1/realestate/companies/{id}/statements' as const;
export const COMPANY_STATEMENT = '/api/v1/realestate/companies/{id}/statements/{statementId}' as const;
export const COMPANY_ARCHIVE = '/api/v1/realestate/companies/{id}/archive' as const;
export const COMPANY_UNARCHIVE = '/api/v1/realestate/companies/{id}/unarchive' as const;

/** Every write on an SCI invalidates the list, every detail and the home's net worth with its curves. */
export function invalidateCompanies(queryClient: QueryClient): Promise<void> {
  return Promise.all([COMPANIES, COMPANY, DASHBOARD, SERIES_POINTS].map((path) => queryClient.invalidateQueries({ queryKey: ['get', path] }))).then(() => undefined);
}
