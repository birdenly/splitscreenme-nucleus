// First launch: environment health checks shown right after the language picker, displaying each check
// with a checkmark, warning or error icon and actionable links (OneDrive FAQ, antivirus FAQ, runtimes).
import { useEffect, useState } from 'react';
import { bridge, type EnvironmentCheck, type EnvironmentCheckStatus } from '@/bridge';
import { useI18n } from '@/i18n';
import { Button, cn, Dialog, Icon, Spinner } from '@/ui';

const DONE_KEY = 'nucleus.initialChecksDone';

const STATUS_STYLE: Record<EnvironmentCheckStatus, { icon: 'check' | 'warning' | 'x'; badge: string }> = {
  ok: { icon: 'check', badge: 'bg-ok/15 text-ok' },
  warning: { icon: 'warning', badge: 'bg-warn/15 text-warn' },
  problem: { icon: 'x', badge: 'bg-danger/15 text-danger' },
};

/** First-launch environment checks dialog. Waits until the language picker has finished. */
export function FirstRunSetupChecksDialog() {
  const { t, state } = useI18n();
  const [done, setDone] = useState(() => {
    try {
      return globalThis.localStorage?.getItem(DONE_KEY) === '1';
    } catch {
      return false;
    }
  });
  const [checks, setChecks] = useState<EnvironmentCheck[] | null>(null);
  const [running, setRunning] = useState(false);

  const open = Boolean(state?.chosen) && !done;

  const runChecks = async () => {
    setRunning(true);
    try {
      const result = await bridge.app.checkEnvironment();
      setChecks(result);
    } finally {
      setRunning(false);
    }
  };

  useEffect(() => {
    if (!open || checks !== null || running) return;
    void runChecks();
  }, [open, checks, running]);

  const dismiss = () => {
    try {
      globalThis.localStorage?.setItem(DONE_KEY, '1');
    } catch {
      // Ignore storage errors.
    }
    setDone(true);
  };

  return (
    <Dialog
      open={open}
      onClose={dismiss}
      title={t('initialChecks.title')}
      icon="sliders"
      className="w-[min(600px,92vw)]"
    >
      <div className="grid gap-4">
        <p className="text-15 leading-[1.55] text-ink-2">{t('initialChecks.description')}</p>
        {running && !checks ? (
          <div className="flex items-center gap-3 py-6 text-small text-ink-2">
            <Spinner />
            <span>{t('initialChecks.running')}</span>
          </div>
        ) : (
          <ul className="m-0 grid list-none gap-2 p-0">
            {(checks ?? []).map((item) => {
              const style = STATUS_STYLE[item.status];
              return (
                <li
                  key={item.id}
                  className="flex items-start justify-between gap-3 rounded-ctl border border-edge bg-pane-2 px-3.5 py-2.5"
                >
                  <div className="flex min-w-0 items-start gap-3">
                    <span className={cn('mt-0.5 grid size-6 shrink-0 place-items-center rounded-full', style.badge)}>
                      <Icon name={style.icon} className="size-3.5" />
                    </span>
                    <div className="min-w-0">
                      <div className="text-small font-semibold text-ink">{item.title}</div>
                      <div className="text-12 leading-snug text-ink-3 break-words">{item.detail}</div>
                    </div>
                  </div>
                  {item.actionUrl && (
                    <Button
                      variant="ghost"
                      className="shrink-0"
                      onClick={() => void bridge.app.openExternal({ url: item.actionUrl! })}
                      data-nav
                    >
                      {item.actionLabel ?? t('initialChecks.learnMore')}
                    </Button>
                  )}
                </li>
              );
            })}
          </ul>
        )}
        <div className="flex justify-end gap-2">
          <Button onClick={() => void runChecks()} disabled={running} data-nav>
            {t('initialChecks.recheck')}
          </Button>
          <Button variant="primary" onClick={dismiss} disabled={running} data-nav>
            {t('initialChecks.continue')}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
