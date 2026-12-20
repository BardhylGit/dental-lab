import { registerTranslations } from '../../i18n';
import sqOperations from '../../i18n/sq.operations.json';

/**
 * The strings of the administrators' operations alert (`operations.*`, T34) live in their own file and
 * are added when the alert's lazy chunk loads, so they stay out of the main bundle.
 */
registerTranslations(sqOperations);
