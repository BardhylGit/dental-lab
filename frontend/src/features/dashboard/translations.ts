import { registerTranslations } from '../../i18n';
import sqDashboard from '../../i18n/sq.dashboard.json';

/**
 * The dashboard strings (`dashboard.*`) live in their own file and are added when the dashboard code
 * loads, so they stay out of the main bundle. Every module that uses a `dashboard.*` key imports this
 * module (directly or through dashboardApi), which registers them before anything renders.
 */
registerTranslations(sqDashboard);
