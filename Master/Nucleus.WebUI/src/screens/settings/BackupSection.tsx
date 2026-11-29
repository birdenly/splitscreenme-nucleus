// Backup & PC Transfer section in Settings: export/import settings, handlers, profiles, and game list.
import { useRef, useState } from 'react';
import { bridge, useBridgeEvent, type BackupProgress, type BackupResult } from '@/bridge';
import { useI18n } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { Button, Dialog, Icon, Pane, Spinner, useToast } from '@/ui';

export function BackupSection() {
  const { t, format } = useI18n();
  const run = useRun();
  const toast = useToast();
  const [busy, setBusy] = useState<'export' | 'import' | null>(null);
  const [progress, setProgress] = useState<BackupProgress | null>(null);
  const [lastImport, setLastImport] = useState<BackupResult | null>(null);
  const controllerRef = useRef<AbortController | null>(null);

  useBridgeEvent('settings.backupProgress', (p) => {
    if (controllerRef.current) {
      setProgress(p);
    }
  });

  const start = async (kind: 'export' | 'import') => {
    const controller = new AbortController();
    controllerRef.current = controller;
    setBusy(kind);
    setProgress(null);
    try {
      const res = await run(
        () =>
          kind === 'export'
            ? bridge.settings.exportBackup({ signal: controller.signal, timeoutMs: 0 })
            : bridge.settings.importBackup({ signal: controller.signal, timeoutMs: 0 }),
      );
      if (res && !res.cancelled) {
        if (kind === 'export') {
          toast(t('settings.backup.exported', { count: res.fileCount, path: res.archivePath }));
        } else {
          setLastImport(res);
          toast(t('settings.backup.imported', { count: res.fileCount }));
        }
      }
    } finally {
      if (controllerRef.current === controller) {
        controllerRef.current = null;
      }
      setBusy(null);
      setProgress(null);
    }
  };

  const cancel = () => {
    controllerRef.current?.abort();
    controllerRef.current = null;
    setBusy(null);
    setProgress(null);
  };

  const share = progress && progress.total > 0 ? Math.min(1, progress.done / progress.total) : 0;

  return (
    <Pane as="section" id="set-backup" aria-labelledby="set-backup-title" className="scroll-mt-0 px-7 pt-6 pb-6">
      <h2 id="set-backup-title" className="type-h3">
        {t('settings.backup.title')}
      </h2>
      <p className="mt-1 mb-4 text-small text-ink-3">{t('settings.backup.description')}</p>
      <div className="flex flex-wrap gap-2.5">
        <Button variant="ghost" onClick={() => void start('export')} disabled={busy !== null} data-nav>
          <Icon name="download" />
          {t('settings.backup.export')}
        </Button>
        <Button variant="ghost" onClick={() => void start('import')} disabled={busy !== null} data-nav>
          <Icon name="folder" />
          {t('settings.backup.import')}
        </Button>
      </div>
      {lastImport && lastImport.missingGameExecutables.length > 0 && (
        <div className="mt-4 rounded-ctl border border-warn/40 bg-warn/10 p-3.5 text-13">
          <p className="font-semibold text-warn">{t('settings.backup.missingExecutablesTitle')}</p>
          <ul className="mt-1.5 list-disc pl-5 text-ink-2">
            {lastImport.missingGameExecutables.map((entry) => (
              <li key={entry} className="break-all">
                {entry}
              </li>
            ))}
          </ul>
          <p className="mt-2 text-ink-3">{t('settings.backup.missingExecutablesHint')}</p>
        </div>
      )}
      <Dialog
        open={busy !== null}
        onClose={cancel}
        closeOnBackdrop={false}
        title={busy === 'import' ? t('settings.backup.importingTitle') : t('settings.backup.exportingTitle')}
        className="w-[min(440px,92vw)]"
      >
        <div className="grid gap-4" role="status" aria-live="polite">
          <div className="flex items-center gap-3 text-small text-ink-2">
            <Spinner className="size-5 shrink-0" />
            <span>{busy === 'import' ? t('settings.backup.importingMessage') : t('settings.backup.exportingMessage')}</span>
          </div>
          {progress && progress.total > 0 && (
            <div className="grid gap-1.5">
              <div className="flex justify-between text-12 text-ink-3">
                <span className="data">
                  {format.number(progress.done)} / {format.number(progress.total)}
                </span>
                <span className="data">{format.percent(share)}</span>
              </div>
              <div className="h-2 overflow-hidden rounded-full bg-pane-3" aria-hidden="true">
                <div
                  className="h-full origin-left bg-ink transition-transform duration-(--dur-2)"
                  style={{ transform: `scaleX(${share})` }}
                />
              </div>
            </div>
          )}
          <div className="flex justify-end">
            <Button variant="ghost" onClick={cancel} data-nav>
              {t('common.cancel')}
            </Button>
          </div>
        </div>
      </Dialog>
    </Pane>
  );
}
