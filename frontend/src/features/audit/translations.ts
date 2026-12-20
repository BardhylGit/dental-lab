import { registerTranslations } from '../../i18n';
import sqAudit from '../../i18n/sq.audit.json';

/**
 * The audit strings (`audit.*`: filters, columns, action, entity, field and value labels) live in their
 * own file and are added when the audit code loads, so they stay out of the main bundle. Every module
 * that uses an `audit.*` key imports this module (directly or through auditApi), which registers them
 * before anything renders. New audit actions still get their labels here, not in a feature module file.
 */
registerTranslations(sqAudit);
