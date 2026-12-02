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

// Dates shown by Ant Design components (and any direct Day.js formatting) use Albanian names.
dayjs.locale(defaultLanguage);

export default i18next;
