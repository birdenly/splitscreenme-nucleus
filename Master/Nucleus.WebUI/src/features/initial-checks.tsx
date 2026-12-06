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
  const [busyId, setBusyId] = useState<string | null>(null);
  const [expandedInfo, setExpandedInfo] = useState<Record<string, boolean>>({});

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

  const runCommand = async (item: EnvironmentCheck) => {
    if (item.actionCommand !== 'enableDeveloperMode') return;
    setBusyId(item.id);
    try {
      const updated = await bridge.app.enableDeveloperMode();
      setChecks((prev) => (prev ? prev.map((c) => (c.id === updated.id ? updated : c)) : prev));
    } catch {
      // User declined UAC or operation failed: keep existing status.
    } finally {
      setBusyId(null);
    }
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
              const infoOpen = Boolean(expandedInfo[item.id]);
              return (
                <li
                  key={item.id}
                  className="grid gap-2 rounded-ctl border border-edge bg-pane-2 px-3.5 py-2.5"
                >
                  <div className="flex items-start justify-between gap-3">
                    <div className="flex min-w-0 items-start gap-3">
                      <span className={cn('mt-0.5 grid size-6 shrink-0 place-items-center rounded-full', style.badge)}>
                        <Icon name={style.icon} className="size-3.5" />
                      </span>
                      <div className="min-w-0">
                        <div className="flex items-center gap-1.5 text-small font-semibold text-ink">
                          <span>{item.title}</span>
                          {item.infoText && (
                            <button
                              type="button"
                              aria-label={t('initialChecks.learnMore')}
                              aria-expanded={infoOpen}
                              onClick={() => setExpandedInfo((prev) => ({ ...prev, [item.id]: !prev[item.id] }))}
                              className="inline-flex size-4 items-center justify-center rounded-full border border-line text-11 font-bold text-ink-3 hover:border-line-strong hover:text-ink"
                              title={item.infoText}
                            >
                              i
                            </button>
                          )}
                        </div>
                        <div className="text-12 leading-snug text-ink-3 break-words">{item.detail}</div>
                      </div>
                    </div>
                    {item.actionCommand ? (
                      <Button
                        variant="ghost"
                        className="shrink-0"
                        disabled={busyId === item.id}
                        onClick={() => void runCommand(item)}
                        data-nav
                      >
                        {busyId === item.id && <Spinner />}
                        {item.actionLabel ?? t('initialChecks.learnMore')}
                      </Button>
                    ) : item.actionUrl ? (
                      <Button
                        variant="ghost"
                        className="shrink-0"
                        onClick={() => void bridge.app.openExternal({ url: item.actionUrl! })}
                        data-nav
                      >
                        {item.actionLabel ?? t('initialChecks.learnMore')}
                      </Button>
                    ) : null}
                  </div>
                  {item.infoText && infoOpen && (
                    <p className="ml-9 rounded-ctl border border-line bg-pane px-3 py-2 text-12 leading-relaxed text-ink-2">
                      {item.infoText}
                    </p>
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
