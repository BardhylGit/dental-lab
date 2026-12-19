import type sq from './sq.json';
import type sqPayments from './sq.payments.json';

// Typed translation keys: using a key that doesn't exist in sq.json (or in a module file registered by
// its lazily loaded feature, such as sq.payments.json) is a compile error.
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: { translation: typeof sq & typeof sqPayments };
    returnNull: false;
  }
}
