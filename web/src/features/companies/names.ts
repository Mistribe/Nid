import type { TFunction } from 'i18next';
import { useTranslation } from 'react-i18next';
import { useApi } from '@/api/ApiProvider';
import { PERSONS } from '@/api/persons';
import { formatMoney } from '@/components/Money';
import '@/locales/companies';

/** An SCI is always in euros. */
export const euros = (amount: string) => formatMoney({ amount, currency: 'EUR' });

type Named = { personId?: string | null; name?: string | null };

/** A partner's name: a person of the household by the persons list, another one by their own name, said to be outside when `outside`. */
export function usePartnerName() {
  const { t } = useTranslation();
  const { $api } = useApi();
  const people = $api.useQuery('get', PERSONS).data;
  return (partner: Named, outside = false) => nameOf(t, partner, people?.find((p) => p.id === partner.personId)?.displayName, outside);
}

function nameOf(t: TFunction, partner: Named, person: string | undefined, outside: boolean): string {
  if (partner.personId) return person ?? '';
  return outside ? t('companies.outside', { name: partner.name ?? '' }) : partner.name ?? '';
}
