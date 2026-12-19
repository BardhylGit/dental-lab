import { registerTranslations } from '../../i18n';
import sqPayments from '../../i18n/sq.payments.json';

/**
 * The payment strings (`payments.*`) live in their own file and are added when the payment code
 * loads, so they stay out of the main bundle. Every module that uses a `payments.*` key imports this
 * module (directly or through paymentsApi), which registers them before anything renders.
 */
registerTranslations(sqPayments);
