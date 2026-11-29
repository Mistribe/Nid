import type { CloudProfile, UseSetting } from '@/api/ai';

/** A cloud provider: its key is one for all its profiles, one profile per model. */
export type CloudProvider = { id: string; profiles: CloudProfile[]; keyHint: string | null; capabilities: string[]; enabled: number };

/** What a provider serves, in the order of « Usages »: the same words in the same order on every row. */
const ORDER = ['chat', 'embed', 'decide'];
const rank = (profile: CloudProfile) => Math.min(...profile.capabilities.map((c) => ORDER.indexOf(c)));

/** The server's profiles by provider, each where its first profile comes; its models in that order too. */
export function groupProviders(profiles: CloudProfile[]): CloudProvider[] {
  const byProvider = new Map<string, CloudProfile[]>();
  for (const profile of profiles) byProvider.set(profile.provider, [...(byProvider.get(profile.provider) ?? []), profile]);
  return [...byProvider].map(([id, own]) => ({
    id, profiles: [...own].sort((a, b) => rank(a) - rank(b)),
    keyHint: own[0]!.keyHint ?? null,
    capabilities: [...new Set(own.flatMap((p) => p.capabilities))].sort((a, b) => ORDER.indexOf(a) - ORDER.indexOf(b)),
    enabled: own.filter((p) => p.enabled).length,
  }));
}

/** Whether a provider's profiles are all under the same terms: said once, then. */
export function sameTerms(profiles: CloudProfile[]): boolean {
  const terms = (p: CloudProfile) => JSON.stringify([p.trainsOnData, p.humanReview, p.retentionDays, p.termsUrl, p.reviewedOn, p.reviewDue]);
  return profiles.every((p) => terms(p) === terms(profiles[0]!));
}

/** Whether a use, as it is set, may send something to the profile (the routes of LlmGateway, LlmEmbedder and LlmDecider). */
export function reaches(use: UseSetting, profile: CloudProfile): boolean {
  if (use.use === 'embed' || use.use === 'decide')
    return profile.capabilities.includes(use.use) && use.mode === 'self_hosted_then_cloud' && use.model === profile.model;
  return profile.capabilities.includes('chat') && (use.mode === 'cloud' || (use.mode === 'self_hosted_then_cloud' && use.model !== null));
}
