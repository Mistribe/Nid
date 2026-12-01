import type { TFunction } from 'i18next';
import fr from '@/locales/fr.properties.json';
import '@/locales/properties';

const PREFIX = 'realestate.dvf_';

/** The French sentence for a refusal of the DVF suggestion (the server's codes, checked in this order), or undefined for any other code. */
export function dvfRefusal(t: TFunction, code: string | undefined): string | undefined {
  const key = code?.startsWith(PREFIX) ? code.slice(PREFIX.length) : undefined;
  return key !== undefined && Object.hasOwn(fr.property_dvf.refusal, key)
    ? t(`property_dvf.refusal.${key as keyof typeof fr.property_dvf.refusal}`)
    : undefined;
}
