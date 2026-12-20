import { registerTranslations } from '../../i18n';
import sqInventory from '../../i18n/sq.inventory.json';

/**
 * The inventory strings (`inventory.*`: stock, movements, materials, suppliers) live in their own file
 * and are added when the inventory code loads, so they stay out of the main bundle. Every module that
 * uses an `inventory.*` key imports this module (directly or through inventoryApi).
 */
registerTranslations(sqInventory);
