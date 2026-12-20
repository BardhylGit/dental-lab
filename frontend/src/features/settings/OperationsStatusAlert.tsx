import { Alert, Typography } from 'antd';
import { useTranslation } from 'react-i18next';
import { useCan } from '../auth/AuthProvider';
import './operationsTranslations';
import { useOperationsStatusQuery, type OperationsTaskStatus } from './settingsApi';

const timestamp = new Intl.DateTimeFormat('sq-AL', { dateStyle: 'short', timeStyle: 'short', timeZone: 'Europe/Tirane' });

/**
 * The administrators' alert for backups and maintenance (T34, D031): shown to users with
 * Settings.Manage when a scheduled task failed, is overdue, missing or unreadable, or reported
 * warnings. Shows codes and times from the server only; nothing when everything is fine, when the
 * server doesn't monitor backups, or when the status can't be loaded (the server logs and the
 * Windows Event Log remain the primary record).
 */
export function OperationsStatusAlert() {
  const { t } = useTranslation();
  const can = useCan();
  const allowed = can(['Settings.Manage']);
  const status = useOperationsStatusQuery(allowed);

  if (!allowed || status.data === undefined || !status.data.monitored || status.data.overall === 'ok') {
    return null;
  }

  const problems = status.data.tasks.filter((task) => task.state !== 'ok');
  const describe = (task: OperationsTaskStatus) => {
    const parts = [`${t(`operations.task.${task.task}`)}: ${t(`operations.state.${task.state}`)}`];
    if (task.code !== null) {
      parts.push(t('operations.code', { code: task.code }));
    }
    if (task.warnings.length > 0) {
      parts.push(t('operations.warnings', { codes: task.warnings.join(', ') }));
    }
    parts.push(
      task.lastSuccessAtUtc === null
        ? t('operations.neverSucceeded')
        : t('operations.lastSuccess', { time: timestamp.format(new Date(task.lastSuccessAtUtc)) }),
    );
    return parts.join(' · ');
  };

  return (
    <Alert
      role="alert"
      showIcon
      type={status.data.overall === 'error' ? 'error' : 'warning'}
      style={{ marginBottom: 16 }}
      message={t(status.data.overall === 'error' ? 'operations.titleError' : 'operations.titleWarning')}
      description={
        <>
          <ul style={{ margin: 0, paddingInlineStart: 20 }}>
            {problems.map((task) => (
              <li key={task.task}>{describe(task)}</li>
            ))}
          </ul>
          <Typography.Text type="secondary">{t('operations.hint')}</Typography.Text>
        </>
      }
    />
  );
}
