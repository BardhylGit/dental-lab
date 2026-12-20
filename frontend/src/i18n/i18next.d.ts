import type sq from './sq.json';
import type sqAudit from './sq.audit.json';
import type sqDashboard from './sq.dashboard.json';
import type sqInventory from './sq.inventory.json';
import type sqOperations from './sq.operations.json';
import type sqPayments from './sq.payments.json';

// Typed translation keys: using a key that doesn't exist in sq.json (or in a module file registered by
// its lazily loaded feature, such as sq.payments.json, sq.inventory.json, sq.audit.json,
// sq.dashboard.json or sq.operations.json) is a compile error.
declare module 'i18next' {
  interface CustomTypeOptions {
    defaultNS: 'translation';
    resources: { translation: typeof sq & typeof sqPayments & typeof sqInventory & typeof sqAudit & typeof sqDashboard & typeof sqOperations };
    returnNull: false;
  }
}
