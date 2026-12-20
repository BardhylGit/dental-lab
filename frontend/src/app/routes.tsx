import type { ComponentType, ReactNode } from 'react';
import { lazy, Suspense } from 'react';
import type { RouteObject } from 'react-router';
import { ChangePasswordPage } from '../features/auth/ChangePasswordPage';
import { PublicOnly, RequireAuth, RequirePermission } from '../features/auth/guards';
import { LoginPage } from '../features/auth/LoginPage';
import type { Permission } from '../features/auth/permissions';
import { HomePage } from '../features/home/HomePage';
import { RouteErrorBoundary } from '../shared/ui/RouteErrorBoundary';
import { LoadingState, NotFoundPage } from '../shared/ui/States';
import { AppLayout } from './AppLayout';

/** A route-level code-split page: a separate local chunk, fetched the first time it renders. */
function lazyPage<TModule>(load: () => Promise<TModule>, pick: (module: TModule) => ComponentType) {
  return lazy(() => load().then((module) => ({ default: pick(module) })));
}

const UsersPage = lazyPage(() => import('../features/identity/UsersPage'), (module) => module.UsersPage);
const RolesPage = lazyPage(() => import('../features/identity/RolesPage'), (module) => module.RolesPage);
const RoleEditorPage = lazyPage(() => import('../features/identity/RoleEditorPage'), (module) => module.RoleEditorPage);
const CustomersPage = lazyPage(() => import('../features/customers/CustomersPage'), (module) => module.CustomersPage);
const CustomerEditorPage = lazyPage(() => import('../features/customers/CustomerEditorPage'), (module) => module.CustomerEditorPage);
const ProductsPage = lazyPage(() => import('../features/catalog/ProductsPage'), (module) => module.ProductsPage);
const ProductEditorPage = lazyPage(() => import('../features/catalog/ProductEditorPage'), (module) => module.ProductEditorPage);
const OrdersPage = lazyPage(() => import('../features/orders/OrdersPage'), (module) => module.OrdersPage);
const OrderCreatePage = lazyPage(() => import('../features/orders/OrderCreatePage'), (module) => module.OrderCreatePage);
const OrderDetailsPage = lazyPage(() => import('../features/orders/OrderDetailsPage'), (module) => module.OrderDetailsPage);
const QuotationsPage = lazyPage(() => import('../features/quotations/QuotationsPage'), (module) => module.QuotationsPage);
const QuotationCreatePage = lazyPage(() => import('../features/quotations/QuotationCreatePage'), (module) => module.QuotationCreatePage);
const QuotationFromOrderPage = lazyPage(() => import('../features/quotations/QuotationFromOrderPage'), (module) => module.QuotationFromOrderPage);
const QuotationDetailsPage = lazyPage(() => import('../features/quotations/QuotationDetailsPage'), (module) => module.QuotationDetailsPage);
const InvoicesPage = lazyPage(() => import('../features/invoices/InvoicesPage'), (module) => module.InvoicesPage);
const InvoiceCreatePage = lazyPage(() => import('../features/invoices/InvoiceCreatePage'), (module) => module.InvoiceCreatePage);
const InvoiceDetailsPage = lazyPage(() => import('../features/invoices/InvoiceDetailsPage'), (module) => module.InvoiceDetailsPage);
const PaymentsPage = lazyPage(() => import('../features/payments/PaymentsPage'), (module) => module.PaymentsPage);
const PaymentCreatePage = lazyPage(() => import('../features/payments/PaymentCreatePage'), (module) => module.PaymentCreatePage);
const PaymentDetailsPage = lazyPage(() => import('../features/payments/PaymentDetailsPage'), (module) => module.PaymentDetailsPage);
const InventoryIndex = lazyPage(() => import('../features/inventory/InventoryShared'), (module) => module.InventoryIndex);
const StockPage = lazyPage(() => import('../features/inventory/StockPage'), (module) => module.StockPage);
const StockDetailsPage = lazyPage(() => import('../features/inventory/StockDetailsPage'), (module) => module.StockDetailsPage);
const MovementsPage = lazyPage(() => import('../features/inventory/MovementsPage'), (module) => module.MovementsPage);
const MovementCreatePage = lazyPage(() => import('../features/inventory/MovementCreatePage'), (module) => module.MovementCreatePage);
const MaterialsPage = lazyPage(() => import('../features/inventory/MaterialsPage'), (module) => module.MaterialsPage);
const MaterialEditorPage = lazyPage(() => import('../features/inventory/MaterialEditorPage'), (module) => module.MaterialEditorPage);
const SuppliersPage = lazyPage(() => import('../features/inventory/SuppliersPage'), (module) => module.SuppliersPage);
const SettingsPage = lazyPage(() => import('../features/settings/SettingsPage'), (module) => module.SettingsPage);
const AuditPage = lazyPage(() => import('../features/audit/AuditPage'), (module) => module.AuditPage);

/**
 * A protected, lazily loaded page. The permission check runs first, so a user without the
 * permission (or without a session: the whole branch sits under RequireAuth) never downloads the
 * page's code. While the chunk loads the shared loading state is shown.
 */
function guarded(anyOf: Permission | readonly Permission[], page: ReactNode) {
  return (
    <RequirePermission anyOf={anyOf}>
      <Suspense fallback={<LoadingState />}>{page}</Suspense>
    </RequirePermission>
  );
}

/**
 * Application routes.
 * - `/login` is public (a signed-in user is sent on); everything else requires a session.
 * - With a pending password change, every protected route leads to `/change-password`.
 * - Pages that need a permission show the access-denied page without it (the API also refuses).
 * - Administration pages are code-split (separate local chunks, no CDN).
 * Page errors render inside the layout (the inner errorElement); a failure of the layout itself
 * falls back to the outer one.
 */
export const appRoutes: RouteObject[] = [
  {
    path: '/login',
    errorElement: <RouteErrorBoundary />,
    element: (
      <PublicOnly>
        <LoginPage />
      </PublicOnly>
    ),
  },
  {
    element: <RequireAuth />,
    errorElement: <RouteErrorBoundary />,
    children: [
      { path: '/change-password', element: <ChangePasswordPage /> },
      {
        path: '/',
        element: <AppLayout />,
        children: [
          {
            errorElement: <RouteErrorBoundary />,
            children: [
              { index: true, element: <HomePage /> },
              { path: 'users', element: guarded('Users.Manage', <UsersPage />) },
              { path: 'roles', element: guarded('Roles.Manage', <RolesPage />) },
              { path: 'roles/new', element: guarded('Roles.Manage', <RoleEditorPage />) },
              { path: 'roles/:roleId', element: guarded('Roles.Manage', <RoleEditorPage />) },
              { path: 'customers', element: guarded('Customers.View', <CustomersPage />) },
              { path: 'customers/new', element: guarded('Customers.Manage', <CustomerEditorPage />) },
              { path: 'customers/:customerId', element: guarded('Customers.View', <CustomerEditorPage />) },
              { path: 'products', element: guarded('Products.View', <ProductsPage />) },
              { path: 'products/new', element: guarded('Products.Manage', <ProductEditorPage />) },
              { path: 'products/:productId', element: guarded('Products.View', <ProductEditorPage />) },
              { path: 'orders', element: guarded('Orders.View', <OrdersPage />) },
              { path: 'orders/new', element: guarded('Orders.Create', <OrderCreatePage />) },
              { path: 'orders/:orderId', element: guarded('Orders.View', <OrderDetailsPage />) },
              { path: 'quotations', element: guarded('Quotations.View', <QuotationsPage />) },
              { path: 'quotations/new', element: guarded('Quotations.Manage', <QuotationCreatePage />) },
              { path: 'quotations/from-order/:orderId', element: guarded('Quotations.Manage', <QuotationFromOrderPage />) },
              { path: 'quotations/:quotationId', element: guarded('Quotations.View', <QuotationDetailsPage />) },
              { path: 'invoices', element: guarded('Invoices.View', <InvoicesPage />) },
              { path: 'invoices/new', element: guarded('Invoices.Create', <InvoiceCreatePage />) },
              { path: 'invoices/:invoiceId', element: guarded('Invoices.View', <InvoiceDetailsPage />) },
              { path: 'payments', element: guarded('Payments.View', <PaymentsPage />) },
              { path: 'payments/new', element: guarded('Payments.Manage', <PaymentCreatePage />) },
              { path: 'payments/:paymentId', element: guarded('Payments.View', <PaymentDetailsPage />) },
              { path: 'inventory', element: guarded(['Inventory.View', 'Materials.View'], <InventoryIndex />) },
              { path: 'inventory/stock', element: guarded('Inventory.View', <StockPage />) },
              { path: 'inventory/stock/:materialId', element: guarded('Inventory.View', <StockDetailsPage />) },
              { path: 'inventory/movements', element: guarded('Inventory.View', <MovementsPage />) },
              { path: 'inventory/movements/new', element: guarded('Inventory.Manage', <MovementCreatePage />) },
              { path: 'inventory/materials', element: guarded('Materials.View', <MaterialsPage />) },
              { path: 'inventory/materials/new', element: guarded('Materials.Manage', <MaterialEditorPage />) },
              { path: 'inventory/materials/:materialId', element: guarded('Materials.View', <MaterialEditorPage />) },
              { path: 'inventory/suppliers', element: guarded('Materials.View', <SuppliersPage />) },
              { path: 'settings', element: guarded('Settings.Manage', <SettingsPage />) },
              { path: 'audit', element: guarded('Audit.View', <AuditPage />) },
              { path: '*', element: <NotFoundPage /> },
            ],
          },
        ],
      },
    ],
  },
];
