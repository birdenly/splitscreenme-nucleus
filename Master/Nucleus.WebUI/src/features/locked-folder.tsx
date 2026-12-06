import { useState } from 'react';
import { bridge, useBridgeEvent, type LockedFolderDetected } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { useToast } from '@/ui';
import { LockedFolderDialog } from '@/screens/library/LockedFolderDialog';

/** Listens for automatic content-cleanup lock events (e.g. opening the Lobby) and shows the LockHunter-style inspector. */
export function GlobalLockedFolderDialog() {
  const t = useT();
  const run = useRun();
  const toast = useToast();
  const [locked, setLocked] = useState<LockedFolderDetected | null>(null);

  useBridgeEvent('library.lockedFolder', (payload) => {
    setLocked(payload);
  });

  if (!locked) return null;

  return (
    <LockedFolderDialog
      state={{
        path: locked.path,
        processes: locked.processes,
        itemId: locked.gameId,
        actionLabel: t('library.lockedFolder.title'),
      }}
      onClose={() => setLocked(null)}
      onRetry={async () => {
        const stillLocked = await run(() => bridge.library.retryCleanContentFolderAsync({ gameId: locked.gameId }));
        if (stillLocked === undefined) return;
        if (stillLocked === null) {
          setLocked(null);
          toast(t('library.gameMenu.done', { action: t('library.lockedFolder.retryDelete') }));
        } else {
          setLocked(stillLocked);
        }
      }}
    />
  );
}
