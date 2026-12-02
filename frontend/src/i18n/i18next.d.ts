import type sq from './sq.json';

// Typed translation keys: using a key that doesn't exist in sq.json is a compile error.
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: { translation: typeof sq };
    returnNull: false;
  }
}
