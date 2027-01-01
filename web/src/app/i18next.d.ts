import type fr from '@/locales/fr.json';
import type admin from '@/locales/fr.admin.json';
import type ai from '@/locales/fr.ai.json';
import type banks from '@/locales/fr.banks.json';
import type calendar from '@/locales/fr.calendar.json';
import type archiving from '@/locales/fr.archiving.json';
import type companies from '@/locales/fr.companies.json';
import type deletion from '@/locales/fr.deletion.json';
import type documents from '@/locales/fr.documents.json';
import type exportStrings from '@/locales/fr.export.json';
import type importStrings from '@/locales/fr.import.json';
import type forms from '@/locales/fr.forms.json';
import type childcare from '@/locales/fr.childcare.json';
import type goals from '@/locales/fr.goals.json';
import type assets from '@/locales/fr.assets.json';
import type guides from '@/locales/fr.guides.json';
import type notifications from '@/locales/fr.notifications.json';
import type palette from '@/locales/fr.palette.json';
import type income from '@/locales/fr.income.json';
import type investments from '@/locales/fr.investments.json';
import type loans from '@/locales/fr.loans.json';
import type properties from '@/locales/fr.properties.json';
import type proposals from '@/locales/fr.proposals.json';
import type reports from '@/locales/fr.reports.json';
import type routine from '@/locales/fr.routine.json';
import type scenarios from '@/locales/fr.scenarios.json';
import type series from '@/locales/fr.series.json';
import type settings from '@/locales/fr.settings.json';
import type retirement from '@/locales/fr.retirement.json';
import type security from '@/locales/fr.security.json';
import type spending from '@/locales/fr.spending.json';
import type subscriptions from '@/locales/fr.subscriptions.json';
import type board from '@/locales/fr.subscriptions-board.json';
import type tax from '@/locales/fr.tax.json';
import type taxAssessments from '@/locales/fr.tax-assessments.json';

// The module bundles join `translation` when their pages load (src/locales/<module>.ts), under the same keys.
type Lazy = typeof admin & typeof ai & typeof banks & typeof calendar & typeof childcare & typeof archiving & typeof companies & typeof deletion & typeof documents & typeof exportStrings & typeof importStrings & typeof forms & typeof goals & typeof assets & typeof guides & typeof scenarios & typeof notifications & typeof palette & typeof income & typeof investments
  & typeof loans & typeof properties & typeof proposals & typeof reports & typeof routine & typeof security & typeof series & typeof settings & typeof retirement & typeof spending & typeof subscriptions & typeof tax & typeof taxAssessments;

declare module 'i18next' {
  interface CustomTypeOptions {
    resources: { translation: typeof fr & Lazy; 'subscriptions-board': typeof board };
  }
}
