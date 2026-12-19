import dayjs from 'dayjs';
import 'dayjs/locale/sq';
import i18next from 'i18next';
import { initReactI18next } from 'react-i18next';
import sq from './sq.json';

/** Albanian is the only UI language in the MVP (D025); resources are bundled, never fetched. */
export const defaultLanguage = 'sq';

export const resources = { sq: { translation: sq } } as const;

void i18next.use(initReactI18next).init({
  lng: defaultLanguage,
  fallbackLng: defaultLanguage,
  resources,
  initAsync: false,
  interpolation: { escapeValue: false },
  returnNull: false,
});

/**
 * Adds a module's strings (a lazily loaded feature chunk) to the one `translation` namespace, so they
 * stay out of the main bundle. Its keys are typed (i18next.d.ts) and must only be used by code that
 * imports the module registering them.
 */
export function registerTranslations(bundle: Record<string, unknown>): void {
  // Deep merge without overwriting: registering the same module twice changes nothing.
  i18next.addResourceBundle(defaultLanguage, 'translation', bundle, true, false);
}

// Dates shown by Ant Design components (and any direct Day.js formatting) use Albanian names.
dayjs.locale(defaultLanguage);

export default i18next;
