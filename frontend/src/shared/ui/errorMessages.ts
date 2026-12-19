import type { TFunction } from 'i18next';
import { ApiError } from '../api/apiError';

type ErrorMessageKey =
  | 'errors.generic'
  | 'errors.network'
  | 'errors.invalidResponse'
  | 'errors.badRequest'
  | 'errors.validationFailed'
  | 'errors.unauthorized'
  | 'errors.forbidden'
  | 'errors.notFound'
  | 'errors.conflict'
  | 'errors.serverError'
  | 'errors.serviceUnavailable'
  | 'errors.invalidCredentials'
  | 'errors.passwordChangeRequired'
  | 'errors.antiforgery'
  | 'errors.lastAdministrator'
  | 'errors.roleInUse'
  | 'errors.roleNameTaken'
  | 'errors.userNameTaken'
  | 'errors.permissionDelegationForbidden'
  | 'errors.payloadTooLarge'
  | 'errors.customerBusinessIdentifierTaken'
  | 'errors.customerHasHistory'
  | 'errors.dentistHasHistory'
  | 'errors.customerInactive'
  | 'errors.dentistInactive'
  | 'errors.productCodeTaken'
  | 'errors.categoryNameTaken'
  | 'errors.categoryInUse'
  | 'errors.productHasHistory'
  | 'errors.productInactive'
  | 'errors.customerPriceExists'
  | 'errors.priceMissing'
  | 'errors.priceOverrideForbidden'
  | 'errors.assigneeInactive'
  | 'errors.idempotencyKeyReused'
  | 'errors.orderTransitionNotAllowed'
  | 'errors.orderNotEditable'
  | 'errors.unsupportedMediaType'
  | 'errors.attachmentTypeNotAllowed'
  | 'errors.attachmentContentInvalid'
  | 'errors.attachmentFileMissing'
  | 'errors.quotationNotEditable'
  | 'errors.quotationTransitionNotAllowed'
  | 'errors.quotationSourceOrderCancelled'
  | 'errors.quotationCreatedFromOrder'
  | 'errors.quotationAlreadyConverted'
  | 'errors.quotationNotIssued'
  | 'errors.laboratorySettingsIncomplete'
  | 'errors.documentPdfUnavailable'
  | 'errors.invoiceNotEditable'
  | 'errors.invoiceTransitionNotAllowed'
  | 'errors.invoiceKindMismatch'
  | 'errors.invoiceOrderNotEligible'
  | 'errors.invoiceOrderAlreadyInvoiced'
  | 'errors.invoiceOrdersMismatch'
  | 'errors.invoiceBillingDataChanged'
  | 'errors.invoiceNotIssued'
  | 'errors.orderInvoiced'
  | 'errors.invoiceHasActivePayments';

// Stable backend error codes (ErrorCodes) → Albanian messages. Unknown codes fall back by status.
const messageByCode: Readonly<Record<string, ErrorMessageKey>> = {
  bad_request: 'errors.badRequest',
  validation_failed: 'errors.validationFailed',
  unauthorized: 'errors.unauthorized',
  forbidden: 'errors.forbidden',
  not_found: 'errors.notFound',
  conflict: 'errors.conflict',
  concurrency_conflict: 'errors.conflict',
  invalid_credentials: 'errors.invalidCredentials',
  password_change_required: 'errors.passwordChangeRequired',
  antiforgery_validation_failed: 'errors.antiforgery',
  last_administrator: 'errors.lastAdministrator',
  role_in_use: 'errors.roleInUse',
  role_name_taken: 'errors.roleNameTaken',
  user_name_taken: 'errors.userNameTaken',
  permission_delegation_forbidden: 'errors.permissionDelegationForbidden',
  payload_too_large: 'errors.payloadTooLarge',
  customer_business_identifier_taken: 'errors.customerBusinessIdentifierTaken',
  customer_has_history: 'errors.customerHasHistory',
  dentist_has_history: 'errors.dentistHasHistory',
  customer_inactive: 'errors.customerInactive',
  dentist_inactive: 'errors.dentistInactive',
  product_code_taken: 'errors.productCodeTaken',
  category_name_taken: 'errors.categoryNameTaken',
  category_in_use: 'errors.categoryInUse',
  product_has_history: 'errors.productHasHistory',
  product_inactive: 'errors.productInactive',
  customer_price_exists: 'errors.customerPriceExists',
  price_missing: 'errors.priceMissing',
  price_override_forbidden: 'errors.priceOverrideForbidden',
  assignee_inactive: 'errors.assigneeInactive',
  idempotency_key_reused: 'errors.idempotencyKeyReused',
  order_transition_not_allowed: 'errors.orderTransitionNotAllowed',
  order_not_editable: 'errors.orderNotEditable',
  unsupported_media_type: 'errors.unsupportedMediaType',
  attachment_type_not_allowed: 'errors.attachmentTypeNotAllowed',
  attachment_content_invalid: 'errors.attachmentContentInvalid',
  attachment_file_missing: 'errors.attachmentFileMissing',
  quotation_not_editable: 'errors.quotationNotEditable',
  quotation_transition_not_allowed: 'errors.quotationTransitionNotAllowed',
  quotation_source_order_cancelled: 'errors.quotationSourceOrderCancelled',
  quotation_created_from_order: 'errors.quotationCreatedFromOrder',
  quotation_already_converted: 'errors.quotationAlreadyConverted',
  quotation_not_issued: 'errors.quotationNotIssued',
  laboratory_settings_incomplete: 'errors.laboratorySettingsIncomplete',
  document_pdf_unavailable: 'errors.documentPdfUnavailable',
  invoice_not_editable: 'errors.invoiceNotEditable',
  invoice_transition_not_allowed: 'errors.invoiceTransitionNotAllowed',
  invoice_kind_mismatch: 'errors.invoiceKindMismatch',
  invoice_order_not_eligible: 'errors.invoiceOrderNotEligible',
  invoice_order_already_invoiced: 'errors.invoiceOrderAlreadyInvoiced',
  invoice_orders_mismatch: 'errors.invoiceOrdersMismatch',
  invoice_billing_data_changed: 'errors.invoiceBillingDataChanged',
  invoice_not_issued: 'errors.invoiceNotIssued',
  order_invoiced: 'errors.orderInvoiced',
  invoice_has_active_payments: 'errors.invoiceHasActivePayments',
  internal_error: 'errors.serverError',
  service_unavailable: 'errors.serviceUnavailable',
};

/** A user-facing Albanian message for any error. Never shows server-provided text. */
export function describeError(error: unknown, t: TFunction): string {
  if (!(error instanceof ApiError)) {
    return t('errors.generic');
  }

  if (error.kind === 'network') {
    return t('errors.network');
  }

  if (error.kind === 'invalid-response') {
    return t('errors.invalidResponse');
  }

  const key = messageByCode[error.code];
  if (key !== undefined) {
    return t(key);
  }

  return t(error.status !== undefined && error.status >= 500 ? 'errors.serverError' : 'errors.generic');
}

/** The correlation id to show for support, when the error has one. */
export function correlationIdOf(error: unknown): string | undefined {
  return error instanceof ApiError ? error.correlationId : undefined;
}
