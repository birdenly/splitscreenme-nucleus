// Backup & PC Transfer section in Settings: export/import settings, handlers, profiles, and game list.
import { useState } from 'react';
import { bridge, type BackupResult } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { Button, Icon, Pane, useToast } from '@/ui';

export function BackupSection() {
  const t = useT();
  const run = useRun();
  const toast = useToast();
  const [busy, setBusy] = useState<'export' | 'import' | null>(null);
  const [lastImport, setLastImport] = useState<BackupResult | null>(null);

  const onExport = async () => {
    setBusy('export');
    try {
      const res = await run(() => bridge.settings.exportBackup());
      if (res && !res.cancelled) {
        toast(t('settings.backup.exported', { count: res.fileCount, path: res.archivePath }));
      }
    } finally {
      setBusy(null);
    }
  };

  const onImport = async () => {
    setBusy('import');
    try {
      const res = await run(() => bridge.settings.importBackup());
      if (res && !res.cancelled) {
        setLastImport(res);
        toast(t('settings.backup.imported', { count: res.fileCount }));
      }
    } finally {
      setBusy(null);
    }
  };

  return (
    <Pane as="section" id="set-backup" aria-labelledby="set-backup-title" className="scroll-mt-0 px-7 pt-6 pb-6">
      <h2 id="set-backup-title" className="type-h3">
        {t('settings.backup.title')}
      </h2>
      <p className="mt-1 mb-4 text-small text-ink-3">{t('settings.backup.description')}</p>
      <div className="flex flex-wrap gap-2.5">
        <Button variant="ghost" onClick={() => void onExport()} disabled={busy !== null} data-nav>
          <Icon name="download" />
          {t('settings.backup.export')}
        </Button>
        <Button variant="ghost" onClick={() => void onImport()} disabled={busy !== null} data-nav>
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
    </Pane>
  );
}
