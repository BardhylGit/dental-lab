import { Alert, App, Button, Form, Input, Modal, Space, Typography } from 'antd';
import { useState } from 'react';
import { useTranslation } from 'react-i18next';
import { useCan } from '../auth/AuthProvider';
import { availableActions, maxReasonLength, statusTarget, type LifecycleAction } from './lifecycle';
import { describeOrderError, isConflict, needsRefresh } from './orderErrors';
import { useOrderTransitionMutation, type Order } from './ordersApi';

/**
 * The lifecycle buttons of an order (T16 endpoints): only the actions its status and the user's
 * permissions allow. Each request carries the version shown; a conflict is explained and offers a
 * reload, never a silent replay. Cancel and reopen ask for a reason in a confirmation dialog.
 */
export function OrderLifecycleActions({ order, onReload }: { order: Order; onReload: () => void }) {
  const { t } = useTranslation();
  const { message } = App.useApp();
  const can = useCan();
  const transition = useOrderTransitionMutation(order.id);
  const [error, setError] = useState<unknown>(undefined);
  const [reasonFor, setReasonFor] = useState<'cancel' | 'reopen' | undefined>(undefined);
  const actions = availableActions(order.status, can, order.invoiced === true);

  if (actions.length === 0 && error === undefined) {
    return null;
  }

  const handlers = {
    onSuccess: (saved: Order) => {
      setError(undefined);
      setReasonFor(undefined);
      void message.success(t('orders.lifecycle.done', { status: t(`orders.status.${saved.status}`) }));
    },
    onError: (failure: unknown) => {
      setError(failure);
      setReasonFor(undefined);
      if (needsRefresh(failure)) {
        onReload();
      }
    },
  };

  const run = (action: LifecycleAction) => {
    setError(undefined);
    if (action === 'cancel' || action === 'reopen') {
      setReasonFor(action);
      return;
    }

    transition.mutate({ kind: 'status', status: statusTarget[action], version: order.version }, handlers);
  };

  return (
    <Space orientation="vertical" size={8} style={{ width: '100%' }}>
      <Space wrap aria-label={t('orders.lifecycle.title')} role="group">
        {actions.map((action) => (
          <Button key={action} danger={action === 'cancel'} type={action === 'cancel' ? 'default' : 'primary'} ghost={action !== 'cancel'} disabled={transition.isPending} onClick={() => run(action)}>
            {t(`orders.lifecycle.${action}`)}
          </Button>
        ))}
      </Space>
      {error !== undefined && (
        <Alert
          type="error"
          showIcon
          role="alert"
          title={describeOrderError(error, t)}
          action={
            isConflict(error) ? (
              <Button
                size="small"
                onClick={() => {
                  setError(undefined);
                  onReload();
                }}
              >
                {t('common.reload')}
              </Button>
            ) : undefined
          }
        />
      )}
      {reasonFor !== undefined && (
        <ReasonDialog
          kind={reasonFor}
          pending={transition.isPending}
          onCancel={() => setReasonFor(undefined)}
          onConfirm={(reason) => transition.mutate({ kind: reasonFor, reason, version: order.version }, handlers)}
        />
      )}
    </Space>
  );
}

/** Confirmation with a mandatory reason (≤ 500 characters) that must not contain patient data. */
function ReasonDialog({ kind, pending, onCancel, onConfirm }: { kind: 'cancel' | 'reopen'; pending: boolean; onCancel: () => void; onConfirm: (reason: string) => void }) {
  const { t } = useTranslation();
  const [reason, setReason] = useState('');
  const [touched, setTouched] = useState(false);
  const blank = reason.trim().length === 0;

  return (
    <Modal
      open
      title={t(`orders.lifecycle.${kind}Title`)}
      okText={t(`orders.lifecycle.${kind}Confirm`)}
      okButtonProps={{ danger: kind === 'cancel', loading: pending }}
      cancelText={t('common.cancel')}
      onCancel={onCancel}
      onOk={() => {
        setTouched(true);
        if (!blank) {
          onConfirm(reason.trim());
        }
      }}
    >
      <Typography.Paragraph>{t(`orders.lifecycle.${kind}Explain`)}</Typography.Paragraph>
      <Form layout="vertical" component={false}>
        <Form.Item
          label={t('orders.lifecycle.reason')}
          htmlFor="order-reason"
          required
          validateStatus={touched && blank ? 'error' : undefined}
          help={touched && blank ? t('orders.validation.reason') : undefined}
          extra={t('orders.lifecycle.reasonPrivacy')}
        >
          <Input.TextArea id="order-reason" rows={3} value={reason} maxLength={maxReasonLength} showCount onChange={(event) => setReason(event.target.value)} />
        </Form.Item>
      </Form>
    </Modal>
  );
}
