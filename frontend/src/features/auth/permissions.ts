/**
 * The backend's fixed permission catalog (D026, `Permissions.cs`), with the exact identifiers and in
 * catalog order. The UI only mirrors permissions to show or hide what a user can do; the API is the
 * security boundary and checks every request.
 */
export const permissionCatalog = [
  'Dashboard.View',
  'Customers.View',
  'Customers.Manage',
  'Products.View',
  'Products.Manage',
  'Prices.View',
  'Prices.Manage',
  'Prices.ManageCustomerPrices',
  'Prices.Override',
  'Orders.View',
  'Orders.Create',
  'Orders.Edit',
  'Orders.UpdateStatus',
  'Orders.Assign',
  'Orders.Cancel',
  'Orders.Reopen',
  'Attachments.View',
  'Attachments.Manage',
  'Quotations.View',
  'Quotations.Manage',
  'Quotations.Issue',
  'Quotations.Cancel',
  'Invoices.View',
  'Invoices.Create',
  'Invoices.Cancel',
  'Payments.View',
  'Payments.Manage',
  'Payments.Reverse',
  'Materials.View',
  'Materials.Manage',
  'Materials.ViewCost',
  'Inventory.View',
  'Inventory.Manage',
  'Reports.View',
  'Users.Manage',
  'Roles.Manage',
  'Settings.Manage',
  'Audit.View',
] as const;

export type Permission = (typeof permissionCatalog)[number];

/** The functional module of a permission: the part before the dot (as the backend's GroupOf). */
export type PermissionGroup = Permission extends `${infer Group}.${string}` ? Group : never;

const known: ReadonlySet<string> = new Set(permissionCatalog);

export function isPermission(value: string): value is Permission {
  return known.has(value);
}

export function groupOf(permission: Permission): PermissionGroup {
  return permission.slice(0, permission.indexOf('.')) as PermissionGroup;
}

/** True when the granted set contains at least one of the required permissions. */
export function hasAnyPermission(granted: ReadonlySet<string>, required: Permission | readonly Permission[]): boolean {
  const list: readonly Permission[] = typeof required === 'string' ? [required] : required;
  return list.some((permission) => granted.has(permission));
}
