// Locked folder inspector & unlocker dialog (LockHunter-style): lists processes holding file handles and offers
// Kill Process, Retry Delete, or Delete on Reboot.
import { useEffect, useState } from 'react';
import { bridge } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { Button, Dialog, Icon, useToast } from '@/ui';

export interface LockingProcess {
  pid: number;
  processName: string;
  appName: string;
}

export interface LockedFolderState {
  path: string;
  processes: LockingProcess[];
  itemId: string;
  actionLabel: string;
}

export function LockedFolderDialog({
  state,
  onClose,
  onRetry,
}: {
  state: LockedFolderState | null;
  onClose: () => void;
  onRetry: () => Promise<void>;
}) {
  const t = useT();
  const run = useRun();
  const toast = useToast();
  const [killedPids, setKilledPids] = useState<ReadonlySet<number>>(new Set());
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setKilledPids(new Set());
  }, [state?.path]);

  if (!state) return null;

  const kill = async (pid: number) => {
    setBusy(true);
    try {
      const ok = await run(() => bridge.library.killLockingProcess({ pid }));
      if (ok !== undefined) {
        setKilledPids((prev) => new Set(prev).add(pid));
        toast(t('library.lockedFolder.killed', { pid }));
      }
    } finally {
      setBusy(false);
    }
  };

  const scheduleReboot = async () => {
    setBusy(true);
    try {
      const count = await run(() => bridge.library.scheduleDeleteOnReboot({ path: state.path }));
      if (count !== undefined) {
        toast(t('library.lockedFolder.scheduledReboot', { count }));
        onClose();
      }
    } finally {
      setBusy(false);
    }
  };

  const unlock = async () => {
    setBusy(true);
    try {
      const closed = await run(() => bridge.library.unlockFolder({ path: state.path }));
      if (closed === undefined) return;
      if (closed > 0) {
        toast(t('library.lockedFolder.unlocked', { count: closed }));
        await onRetry();
      } else {
        toast(t('library.lockedFolder.unlockNone'), { icon: 'warning' });
      }
    } finally {
      setBusy(false);
    }
  };

  const retry = async () => {
    setBusy(true);
    try {
      await onRetry();
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={onClose} title={t('library.lockedFolder.title')} icon="warning" className="w-[min(560px,92vw)]">
      <p className="text-14 text-ink-2">{t('library.lockedFolder.description')}</p>
      <p className="mt-2 break-all rounded-ctl bg-pane-2 px-3 py-2 font-mono text-12 text-ink-3">{state.path}</p>

      {state.processes.length === 0 ? (
        <p className="mt-3 text-13 text-ink-3">{t('library.lockedFolder.noneFound')}</p>
      ) : (
        <ul className="m-0 mt-3 grid list-none gap-2 p-0">
          {state.processes.map((proc) => {
            const killed = killedPids.has(proc.pid);
            return (
              <li key={proc.pid} className="flex items-center justify-between gap-3 rounded-ctl bg-pane-2 px-3.5 py-2.5">
                <div className="min-w-0">
                  <div className="truncate text-14 font-semibold text-ink">{proc.appName || proc.processName}</div>
                  <div className="text-12 text-ink-3">
                    {t('library.lockedFolder.processDetail', { name: proc.processName, pid: proc.pid })}
                  </div>
                </div>
                <Button variant="danger" size="sm" onClick={() => void kill(proc.pid)} disabled={busy || killed} data-nav>
                  <Icon name={killed ? 'check' : 'x'} />
                  {killed ? t('library.lockedFolder.terminated') : t('library.lockedFolder.killProcess')}
                </Button>
              </li>
            );
          })}
        </ul>
      )}

      <div className="mt-5 flex flex-wrap justify-end gap-2">
        <Button variant="ghost" onClick={() => void scheduleReboot()} disabled={busy} data-nav>
          <Icon name="clock" />
          {t('library.lockedFolder.deleteOnReboot')}
        </Button>
        <Button variant="default" onClick={() => void unlock()} disabled={busy} data-nav>
          <Icon name="unlock" />
          {t('library.lockedFolder.unlock')}
        </Button>
        <Button variant="primary" onClick={() => void retry()} disabled={busy} data-nav>
          <Icon name="refresh" />
          {t('library.lockedFolder.retryDelete')}
        </Button>
      </div>
    </Dialog>
  );
}
