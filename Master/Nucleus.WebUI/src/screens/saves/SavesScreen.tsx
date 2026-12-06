import { useCallback, useEffect, useMemo, useState, type ReactNode } from 'react';
import { bridge, BridgeError, type GameSavesInfo, type SaveSlotInfo, type SavesSnapshot } from '@/bridge';
import { useI18n } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { useLibrary } from '@/lib/library';
import { useScreenChrome } from '@/shell/chrome';
import { LockedFolderDialog, type LockedFolderState, type LockingProcess } from '@/screens/library/LockedFolderDialog';
import { Button, Dialog, Icon, MiniSelect, Pane, Spinner, Switch, cn, useConfirm, useToast } from '@/ui';

const SYSTEM_PROFILE_TOKEN = '__system__';

function formatBytes(bytes: number): string {
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${(bytes / 1024).toFixed(1)} KB`;
  if (bytes < 1024 * 1024 * 1024) return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
  return `${(bytes / (1024 * 1024 * 1024)).toFixed(2)} GB`;
}

export default function SavesScreen() {
  const { t } = useI18n();
  const run = useRun();
  const confirm = useConfirm();
  const toast = useToast();
  const { data: library = [] } = useLibrary();

  const coverById = useMemo(() => new Map(library.map((g) => [g.id.toLowerCase(), g.coverUrl])), [library]);

  const [snapshot, setSnapshot] = useState<SavesSnapshot | null>(null);
  const [loading, setLoading] = useState(true);
  const [selectedGameId, setSelectedGameId] = useState<string | null>(null);
  const [query, setQuery] = useState('');
  const [busyPath, setBusyPath] = useState<string | null>(null);
  const [transferSlot, setTransferSlot] = useState<{ game: GameSavesInfo; slot: SaveSlotInfo } | null>(null);
  const [lockedState, setLockedState] = useState<(LockedFolderState & { owner: string }) | null>(null);
  const [openSaves, setOpenSaves] = useState(true);
  const [openConfigs, setOpenConfigs] = useState(true);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const data = await run(() => bridge.saves.list());
      if (data) {
        setSnapshot(data);
        setSelectedGameId((current) =>
          current && data.games.some((g) => g.gameId === current) ? current : (data.games[0]?.gameId ?? null),
        );
      }
    } finally {
      setLoading(false);
    }
  }, [run]);

  useEffect(() => {
    void load();
  }, [load]);

  useScreenChrome([{ label: t('shell.rail.saves') }], {
    base: [
      { button: 'A', label: t('common.select') },
      { button: 'Y', label: t('saves.refresh'), action: () => void load() },
    ],
  });

  const filteredGames = useMemo(() => {
    const games = snapshot?.games ?? [];
    const q = query.trim().toLowerCase();
    if (!q) return games;
    return games.filter((g) => g.gameName.toLowerCase().includes(q));
  }, [snapshot, query]);

  const selectedGame = useMemo(() => {
    const games = snapshot?.games ?? [];
    return games.find((g) => g.gameId === selectedGameId) ?? filteredGames[0] ?? null;
  }, [snapshot, selectedGameId, filteredGames]);

  const { saveSlots, configSlots } = useMemo(() => {
    const slots = selectedGame?.slots ?? [];
    return {
      saveSlots: slots.filter((s) => s.kind !== 'userConfig' && s.kind !== 'documentsConfig'),
      configSlots: slots.filter((s) => s.kind === 'userConfig' || s.kind === 'documentsConfig'),
    };
  }, [selectedGame]);

  const kindLabel = (kind: string) => {
    switch (kind) {
      case 'documents':
        return t('saves.kind.documents');
      case 'userConfig':
        return t('saves.kind.userConfig');
      case 'documentsConfig':
        return t('saves.kind.documentsConfig');
      case 'goldberg':
        return t('saves.kind.goldberg');
      case 'gse':
        return t('saves.kind.gse');
      default:
        return t('saves.kind.userProfile');
    }
  };

  const openFolder = async (slot: SaveSlotInfo) => {
    setBusyPath(slot.path);
    try {
      await run(() => bridge.saves.openFolder({ path: slot.path }));
    } finally {
      setBusyPath(null);
    }
  };

  const deleteFolder = async (game: GameSavesInfo, slot: SaveSlotInfo) => {
    const owner = slot.isSystemProfile ? t('saves.mainPc') : slot.playerName;
    const ok = await confirm({
      title: t('saves.deleteTitle'),
      message: slot.recycleBin
        ? t('saves.deleteConfirmRecycle', { player: owner, game: game.gameName, path: slot.path })
        : t('saves.deleteConfirmPermanent', { player: owner, game: game.gameName, path: slot.path }),
      confirmLabel: t('saves.delete'),
      danger: true,
    });
    if (!ok) return;

    setBusyPath(slot.path);
    try {
      const updated = await bridge.saves.deleteFolderAsync({ path: slot.path });
      setSnapshot(updated);
      setLockedState(null);
      toast(t('saves.deletedToast', { player: owner }));
    } catch (err) {
      const data = err instanceof BridgeError ? (err.data as { reason?: string; path?: string; lockingProcesses?: LockingProcess[] } | undefined) : undefined;
      if (data?.reason === 'filesLocked' && data.path) {
        setLockedState({
          path: data.path,
          processes: data.lockingProcesses ?? [],
          itemId: slot.path,
          actionLabel: t('saves.delete'),
          owner,
        });
      } else {
        await run(() => Promise.reject(err));
      }
    } finally {
      setBusyPath(null);
    }
  };

  return (
    <div className="grid content-start gap-gutter">
      <Pane as="header" className="flex flex-wrap items-end gap-6 px-8 pt-8 pb-7">
        <div className="grid gap-2">
          <h1 className="type-h1">{t('saves.title')}</h1>
          <p className="max-w-[72ch] text-ink-2">{t('saves.intro')}</p>
        </div>
        <Button className="ml-auto" variant="ghost" onClick={() => void load()} disabled={loading} data-nav>
          {loading ? <Spinner /> : <Icon name="refresh" />}
          {t('saves.refresh')}
        </Button>
      </Pane>

      <Pane role="note" className="flex items-start gap-3.5 border border-warn/30 bg-warn/8 px-6 py-4 text-13 leading-[1.5] text-ink-2">
        <Icon name="warning" className="mt-0.5 size-5 shrink-0 text-warn" />
        <div className="grid gap-1">
          <b className="text-14 font-semibold text-ink">{t('saves.transferWarningTitle')}</b>
          <p className="m-0">{t('saves.transferWarningBody')}</p>
        </div>
      </Pane>

      <div className="grid gap-gutter lg:grid-cols-[minmax(260px,340px)_minmax(0,1fr)]">
        <Pane as="section" aria-labelledby="saves-games-title" className="grid content-start gap-3 px-5 pt-5 pb-4">
          <div className="flex items-baseline gap-2.5">
            <h2 id="saves-games-title" className="type-h3">
              {t('saves.gamesTitle')}
            </h2>
            <span className="data text-14 text-ink-3">{filteredGames.length}</span>
          </div>

          <input
            type="search"
            value={query}
            onChange={(e) => setQuery(e.target.value)}
            placeholder={t('saves.searchPlaceholder')}
            aria-label={t('saves.searchPlaceholder')}
            className="h-9 w-full rounded-ctl border border-line bg-pane-2 px-3 text-13 text-ink placeholder:text-ink-3 focus:border-ink focus:outline-none"
          />

          {loading && !snapshot ? (
            <div className="flex items-center gap-2.5 py-8 text-ink-2" role="status">
              <Spinner /> {t('common.loading')}
            </div>
          ) : filteredGames.length === 0 ? (
            <p className="py-6 text-13 text-ink-3">{t('saves.emptyGames')}</p>
          ) : (
            <ul className="m-0 grid max-h-[56vh] list-none gap-2 overflow-y-auto p-0 pr-1 [scrollbar-gutter:stable]">
              {filteredGames.map((game) => {
                const active = selectedGame?.gameId === game.gameId;
                const coverUrl = coverById.get(game.gameId.toLowerCase());
                return (
                  <li key={game.gameId}>
                    <button
                      type="button"
                      data-nav
                      onClick={() => setSelectedGameId(game.gameId)}
                      className={cn(
                        'grid w-full grid-cols-[44px_minmax(0,1fr)_auto] items-center gap-3 rounded-ctl border-0 px-3 py-2.5 text-left transition-colors',
                        active ? 'bg-ink text-on-light' : 'bg-pane-2 text-ink hover:bg-pane-3',
                      )}
                    >
                      <GameThumb src={coverUrl} title={game.gameName} active={active} />
                      <div className="grid min-w-0 gap-0.5">
                        <span className="truncate text-15 font-semibold">{game.gameName}</span>
                        <span className={cn('data text-12', active ? 'text-on-light/75' : 'text-ink-3')}>
                          {t('saves.slotCount', { count: game.slots.length })}
                        </span>
                      </div>
                      <Icon name="chev-r" className={cn('size-4', active ? 'text-on-light/70' : 'text-ink-3')} />
                    </button>
                  </li>
                );
              })}
            </ul>
          )}
        </Pane>

        <Pane as="section" aria-labelledby="saves-slots-title" className="grid content-start gap-4 px-6 pt-6 pb-5">
          {!selectedGame ? (
            <p className="py-8 text-ink-3">{t('saves.selectGamePrompt')}</p>
          ) : (
            <>
              <div className="flex flex-wrap items-baseline justify-between gap-2 border-b border-line pb-3">
                <h2 id="saves-slots-title" className="type-h2">
                  {selectedGame.gameName}
                </h2>
                <span className="data text-13 text-ink-3">
                  {t('saves.slotCount', { count: selectedGame.slots.length })}
                </span>
              </div>

              {selectedGame.slots.length === 0 ? (
                <p className="py-6 text-13 text-ink-2">{t('saves.noSlotsForGame')}</p>
              ) : (
                <div className="grid gap-3">
                  {saveSlots.length > 0 && (
                    <SlotSection
                      title={t('saves.section.saves')}
                      count={saveSlots.length}
                      open={openSaves}
                      onToggle={() => setOpenSaves((v) => !v)}
                    >
                      {saveSlots.map((slot) => (
                        <SlotRow
                          key={slot.id}
                          slot={slot}
                          owner={slot.isSystemProfile ? t('saves.mainPc') : slot.playerName}
                          kindLabel={kindLabel(slot.kind)}
                          busy={busyPath === slot.path}
                          onOpen={() => void openFolder(slot)}
                          onTransfer={() => setTransferSlot({ game: selectedGame, slot })}
                          onDelete={() => void deleteFolder(selectedGame, slot)}
                        />
                      ))}
                    </SlotSection>
                  )}
                  {configSlots.length > 0 && (
                    <SlotSection
                      title={t('saves.section.configs')}
                      count={configSlots.length}
                      open={openConfigs}
                      onToggle={() => setOpenConfigs((v) => !v)}
                    >
                      {configSlots.map((slot) => (
                        <SlotRow
                          key={slot.id}
                          slot={slot}
                          owner={slot.isSystemProfile ? t('saves.mainPc') : slot.playerName}
                          kindLabel={kindLabel(slot.kind)}
                          busy={busyPath === slot.path}
                          onOpen={() => void openFolder(slot)}
                          onTransfer={() => setTransferSlot({ game: selectedGame, slot })}
                          onDelete={() => void deleteFolder(selectedGame, slot)}
                        />
                      ))}
                    </SlotSection>
                  )}
                </div>
              )}
            </>
          )}
        </Pane>
      </div>

      {transferSlot && snapshot && (
        <TransferSaveDialog
          game={transferSlot.game}
          slot={transferSlot.slot}
          knownPlayers={snapshot.knownPlayers}
          onClose={() => setTransferSlot(null)}
          onTransferred={(updated, targetLabel) => {
            setSnapshot(updated);
            setTransferSlot(null);
            toast(t('saves.transferSuccess', { target: targetLabel }));
          }}
        />
      )}

      <LockedFolderDialog
        state={lockedState}
        onClose={() => setLockedState(null)}
        onRetry={async () => {
          if (!lockedState) return;
          try {
            const updated = await bridge.saves.deleteFolderAsync({ path: lockedState.path });
            setSnapshot(updated);
            const owner = lockedState.owner;
            setLockedState(null);
            toast(t('saves.deletedToast', { player: owner }));
          } catch (err) {
            const data = err instanceof BridgeError ? (err.data as { reason?: string; path?: string; lockingProcesses?: LockingProcess[] } | undefined) : undefined;
            if (data?.reason === 'filesLocked' && data.path) {
              setLockedState({ ...lockedState, processes: data.lockingProcesses ?? [] });
            } else {
              await run(() => Promise.reject(err));
            }
          }
        }}
      />
    </div>
  );
}

function GameThumb({ src, title, active }: { src?: string; title: string; active: boolean }) {
  const [failed, setFailed] = useState(false);
  if (!src || failed) {
    return (
      <span
        aria-hidden="true"
        className={cn(
          'grid aspect-[2/3] w-11 shrink-0 place-items-center rounded-md border',
          active ? 'border-on-light/20 bg-on-light/10 text-on-light/70' : 'border-line bg-pane-3 text-ink-3',
        )}
      >
        <Icon name="library" className="size-4" />
      </span>
    );
  }
  return (
    <img
      src={src}
      alt={title}
      onError={() => setFailed(true)}
      className="aspect-[2/3] w-11 shrink-0 rounded-md bg-pane-3 object-cover"
    />
  );
}

function SlotSection({
  title,
  count,
  open,
  onToggle,
  children,
}: {
  title: string;
  count: number;
  open: boolean;
  onToggle: () => void;
  children: ReactNode;
}) {
  return (
    <div className="grid gap-2">
      <button
        type="button"
        data-nav
        aria-expanded={open}
        onClick={onToggle}
        className="flex w-full cursor-pointer items-center gap-2.5 rounded-ctl border border-line bg-pane-2 px-3.5 py-2.5 text-left text-14 font-semibold text-ink transition-colors hover:bg-pane-3"
      >
        <Icon name="chev-r" className={cn('size-4 text-ink-3 transition-transform duration-150', open && 'rotate-90')} />
        <span className="flex-1 truncate">{title}</span>
        <span className="data rounded-tag bg-pane-3 px-2 py-0.5 text-12 text-ink-2">{count}</span>
      </button>
      {open && <ul className="m-0 grid list-none gap-2 p-0 pl-2">{children}</ul>}
    </div>
  );
}

function SlotRow({
  slot,
  owner,
  kindLabel,
  busy,
  onOpen,
  onTransfer,
  onDelete,
}: {
  slot: SaveSlotInfo;
  owner: string;
  kindLabel: string;
  busy: boolean;
  onOpen: () => void;
  onTransfer: () => void;
  onDelete: () => void;
}) {
  const { t } = useI18n();
  return (
    <li className="grid gap-3 rounded-ctl border border-line bg-pane-2 px-4 py-3.5 sm:grid-cols-[minmax(0,1fr)_auto] sm:items-center">
      <div className="grid min-w-0 gap-1">
        <div className="flex flex-wrap items-center gap-2">
          <b className="text-15 font-bold text-ink">{owner}</b>
          <span
            className={cn(
              'rounded-tag px-2 py-0.5 text-11 font-semibold',
              slot.isSystemProfile ? 'bg-white/12 text-ink' : 'bg-pane-3 text-ink-2',
            )}
          >
            {kindLabel}
          </span>
          <span className="data text-12 text-ink-3">
            {t('saves.fileStats', { count: slot.fileCount, size: formatBytes(slot.sizeBytes) })}
          </span>
        </div>
        <span className="data truncate text-12 text-ink-3" title={slot.path}>
          {slot.path}
        </span>
      </div>

      <div className="flex flex-wrap items-center gap-1.5">
        <Button size="sm" variant="ghost" disabled={busy} onClick={onOpen} data-nav>
          <Icon name="folder" />
          {t('saves.openFolder')}
        </Button>
        <Button size="sm" variant="default" disabled={busy} onClick={onTransfer} data-nav>
          <Icon name="swap" />
          {t('saves.transfer')}
        </Button>
        <Button size="sm" variant="ghost" disabled={busy} onClick={onDelete} data-nav className="text-danger hover:text-danger">
          <Icon name="trash" />
          {t('saves.delete')}
        </Button>
      </div>
    </li>
  );
}

function TransferSaveDialog({
  game,
  slot,
  knownPlayers,
  onClose,
  onTransferred,
}: {
  game: GameSavesInfo;
  slot: SaveSlotInfo;
  knownPlayers: string[];
  onClose: () => void;
  onTransferred: (updated: SavesSnapshot, targetLabel: string) => void;
}) {
  const { t } = useI18n();
  const run = useRun();

  const canTargetSystem =
    (slot.kind === 'userProfile' || slot.kind === 'documents' || slot.kind === 'userConfig' || slot.kind === 'documentsConfig') &&
    !slot.isSystemProfile;
  const targets = useMemo(() => {
    const list: { value: string; label: string }[] = [];
    if (canTargetSystem) {
      list.push({ value: SYSTEM_PROFILE_TOKEN, label: t('saves.mainPc') });
    }
    for (const player of knownPlayers) {
      if (!slot.isSystemProfile && player.toLowerCase() === slot.playerName.toLowerCase()) continue;
      list.push({ value: player, label: player });
    }
    return list;
  }, [canTargetSystem, knownPlayers, slot, t]);

  const [target, setTarget] = useState(targets[0]?.value ?? '');
  const [backup, setBackup] = useState(true);
  const [busy, setBusy] = useState(false);

  const sourceOwner = slot.isSystemProfile ? t('saves.mainPc') : slot.playerName;

  const submit = async () => {
    if (!target) return;
    setBusy(true);
    try {
      const updated = await run(() =>
        bridge.saves.transferSave({
          gameId: game.gameId,
          sourcePath: slot.path,
          kind: slot.kind,
          targetPlayer: target,
          backupDestination: backup,
        }),
      );
      if (updated) {
        const label = targets.find((x) => x.value === target)?.label ?? target;
        onTransferred(updated, label);
      }
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog open onClose={onClose} title={t('saves.transferTitle')} icon="swap" className="w-[min(480px,92vw)]">
      <div className="grid gap-4">
        <div className="grid gap-1 rounded-ctl bg-pane-2 px-3.5 py-2.5 text-13">
          <span className="text-ink-3">{t('saves.transferSource')}</span>
          <b className="text-14 text-ink">
            {game.gameName} ({sourceOwner})
          </b>
        </div>

        <div className="grid gap-2 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
          <label htmlFor="save-transfer-target" className="text-14 font-[650] text-ink">
            {t('saves.transferTarget')}
          </label>
          <MiniSelect
            id="save-transfer-target"
            value={target}
            disabled={busy || targets.length === 0}
            onChange={(e) => setTarget(e.target.value)}
          >
            {targets.map((option) => (
              <option key={option.value} value={option.value}>
                {option.label}
              </option>
            ))}
          </MiniSelect>
        </div>

        <label className="flex cursor-pointer items-center justify-between gap-4 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
          <span className="grid gap-0.5">
            <b className="text-14 font-[650] text-ink">{t('saves.backupDestinationLabel')}</b>
            <span className="text-12 text-ink-3">{t('saves.backupDestinationHint')}</span>
          </span>
          <Switch checked={backup} disabled={busy} onChange={setBackup} aria-label={t('saves.backupDestinationLabel')} />
        </label>

        <div className="flex items-center justify-end gap-2 pt-1">
          <Button variant="ghost" size="sm" data-nav disabled={busy} onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button variant="primary" size="sm" data-nav disabled={busy || !target} onClick={() => void submit()}>
            {busy ? <Spinner /> : <Icon name="swap" />}
            {t('saves.transferConfirm')}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
