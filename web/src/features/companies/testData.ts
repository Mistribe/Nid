import type { CompanyDetail, CompanySummary, FamilyView } from '@/api/companies';

export const COMPANY = '0192f0bb-0000-7000-8000-00000000f001';
export const ALICE = '01926b9e-0000-7000-8000-00000000000a';
export const BOB = '01926b9e-0000-7000-8000-00000000000b';
export const [PART_ALICE, PART_BOB, PART_PAUL] = ['a', 'b', 'c'].map((x) => `0192f0bb-0000-7000-8000-0000000000${x}1`) as [string, string, string];

export const PEOPLE = [
  { id: ALICE, kind: 'adult', displayName: 'Alice', email: null },
  { id: BOB, kind: 'adult', displayName: 'Bob', email: null },
];
const OWNERS = [{ personId: ALICE, shareBp: 5000 }, { personId: BOB, shareBp: 5000 }];

export const companySummary = (over: Partial<CompanySummary> = {}): CompanySummary => ({
  id: COMPANY, name: 'SCI Les Tilleuls', owners: OWNERS, visibility: 'shared', householdPart: '162000.00', asOf: '2025-12-30', stale: false, archived: false, ...over,
});

/** The SCI spec's example: a 300 000 € house, 100 000 € still owed to the bank, 10 000 € lent by Alice; figures as the server sends them. */
export const companyDetail = (over: Partial<CompanyDetail> = {}): CompanyDetail => ({
  id: COMPANY, name: 'SCI Les Tilleuls', houseLabel: 'Maison de famille', note: null, owners: OWNERS, visibility: 'shared', shareLevel: 'view',
  archived: false, canWrite: true, canChangePartners: true, version: 7,
  figures: { asOf: '2025-12-30', stale: false, houseValue: '300000.00', loanBalance: '100000.00', owedTotal: '10000.00', sharesValue: '190000.00', householdPart: '162000.00' },
  partners: [
    { id: PART_ALICE, personId: ALICE, name: null, shares: 400, percent: '40', sharesValue: '76000.00', owed: '10000.00', total: '86000.00' },
    { id: PART_BOB, personId: BOB, name: null, shares: 400, percent: '40', sharesValue: '76000.00', owed: '0.00', total: '76000.00' },
    { id: PART_PAUL, personId: null, name: 'Paul', shares: 200, percent: '20', sharesValue: '38000.00', owed: '0.00', total: '38000.00' },
  ],
  // Newest first, as the server lists them; Paul was owed money a year before.
  statements: [
    { id: 's2', asOf: '2025-12-30', houseValue: '300000.00', loanBalance: '100000.00', owed: [{ partnerId: PART_ALICE, amount: '10000.00' }], note: null },
    { id: 's1', asOf: '2024-12-31', houseValue: '290000.00', loanBalance: '110000.00', owed: [{ partnerId: PART_PAUL, amount: '2500.00' }], note: 'Relevé de la banque' },
  ],
  warnings: [], ...over,
});

/** Paul's situation before anything is recorded; the succession spec's first example is `PAULS_RELATIVES` with 150 000 € of other assets. */
export const familyView = (over: Partial<FamilyView> = {}): FamilyView => ({
  set: false, canEdit: true, version: 7, union: 'none', regime: null, sharesOfCouple: false, partnerSharesOfCouple: false, giftBetweenSpouses: false,
  relatives: [], otherAssets: null, knownAssets: null, ...over,
});
const relative = { partnerId: null, birthDate: null, ofCouple: false, gifts: [], willPercent: null };
export const PAULS_RELATIVES: FamilyView['relatives'] = [
  { ...relative, link: 'child', personId: ALICE, name: null },
  { ...relative, link: 'child', personId: null, name: 'Marc', gifts: [{ on: '2020-01-15', amount: '5000.00', exempt: false }] },
];
