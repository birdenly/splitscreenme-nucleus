import { useEffect, useMemo, useRef, useState } from 'react';
import { bridge, useBridgeEvent, type ScreenLayout, type SetupDevice, type SetupScreen, type SplitTestSnapshot } from '@/bridge';
import { useT } from '@/i18n';
import { deviceIcon } from '@/lib/devices';
import { Button, cn, Dialog, Icon, Spinner } from '@/ui';

const GRID_OPTIONS: readonly { layout: ScreenLayout; label: string; slots: number }[] = [
  { layout: 'fourPlayers', label: '2 × 2', slots: 4 },
  { layout: 'sixPlayers', label: '2 × 3', slots: 6 },
  { layout: 'eightPlayers', label: '2 × 4', slots: 8 },
  { layout: 'sixteenPlayers', label: '4 × 4', slots: 16 },
];

function gridForCustomCount(count: number): { layout: ScreenLayout; label: string; slots: number } {
  if (count <= 1) return { layout: 'fullScreen', label: '1 × 1', slots: 1 };
  if (count <= 2) return { layout: 'dualVertical', label: '2 × 1', slots: 2 };
  if (count <= 4) return { layout: 'fourPlayers', label: '2 × 2', slots: 4 };
  if (count <= 6) return { layout: 'sixPlayers', label: '2 × 3', slots: 6 };
  if (count <= 8) return { layout: 'eightPlayers', label: '2 × 4', slots: 8 };
  return { layout: 'sixteenPlayers', label: '4 × 4', slots: 16 };
}

const formatDelta = (delta?: number) => {
  if (delta === undefined || delta === null) return null;
  const sign = delta >= 0 ? '+' : '';
  return `${sign}${delta.toFixed(1)}%`;
};

const formatPct = (val?: number) => (val === undefined || val === null ? 'N/A' : `${val.toFixed(1)}%`);

export function SplitTestSetupDialog({
  open,
  gameId,
  gameName,
  screens,
  devices,
  onClose,
}: {
  open: boolean;
  gameId: string;
  gameName: string;
  screens: readonly SetupScreen[];
  devices: readonly SetupDevice[];
  onClose: () => void;
}) {
  const t = useT();
  const [selected, setSelected] = useState<ScreenLayout | 'custom'>('fourPlayers');
  const [dualOrientation, setDualOrientation] = useState<'dualHorizontal' | 'dualVertical'>('dualVertical');
  const [customCount, setCustomCount] = useState(5);
  const [screenIndex, setScreenIndex] = useState<number>(() => screens.find((s) => s.isPrimary)?.index ?? screens[0]?.index ?? 0);

  const availableDevices = useMemo(() => {
    const physical = devices.filter((d) => !d.isVirtual);
    return physical.length > 0 ? physical : [...devices];
  }, [devices]);

  const [selectedDeviceIds, setSelectedDeviceIds] = useState<string[]>(() => {
    const first = availableDevices[0];
    return first ? [first.id] : [];
  });
  const [starting, setStarting] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [activeDeviceIds, setActiveDeviceIds] = useState<ReadonlySet<string>>(() => new Set());
  const pulseTimers = useRef<Record<string, ReturnType<typeof setTimeout>>>({});

  useEffect(() => {
    if (open) return;
    setActiveDeviceIds(new Set());
    Object.values(pulseTimers.current).forEach(clearTimeout);
    pulseTimers.current = {};
  }, [open]);

  useBridgeEvent('setup.deviceActivity', ({ deviceId, active }) => {
    if (!open) return;
    const existing = pulseTimers.current[deviceId];
    if (existing) clearTimeout(existing);

    if (active) {
      setActiveDeviceIds((prev) => {
        if (prev.has(deviceId)) return prev;
        const next = new Set(prev);
        next.add(deviceId);
        return next;
      });
      pulseTimers.current[deviceId] = setTimeout(() => {
        setActiveDeviceIds((prev) => {
          if (!prev.has(deviceId)) return prev;
          const next = new Set(prev);
          next.delete(deviceId);
          return next;
        });
        delete pulseTimers.current[deviceId];
      }, 900);
    } else {
      pulseTimers.current[deviceId] = setTimeout(() => {
        setActiveDeviceIds((prev) => {
          if (!prev.has(deviceId)) return prev;
          const next = new Set(prev);
          next.delete(deviceId);
          return next;
        });
        delete pulseTimers.current[deviceId];
      }, 450);
    }
  });

  const resolvedCustom = gridForCustomCount(Math.max(1, Math.min(16, customCount || 1)));
  const activeScreenIndex = screens.some((s) => s.index === screenIndex) ? screenIndex : (screens[0]?.index ?? 0);

  const isControllerKind = (kind: SetupDevice['kind']) =>
    kind !== 'rawKeyboard' && kind !== 'rawMouse' && kind !== 'keyboard';

  const toggleDevice = (id: string) => {
    const clicked = availableDevices.find((d) => d.id === id);
    if (!clicked) return;

    setSelectedDeviceIds((prev) => {
      if (prev.includes(id)) return prev.filter((x) => x !== id);

      if (isControllerKind(clicked.kind)) {
        const withoutControllers = prev.filter((existingId) => {
          const d = availableDevices.find((item) => item.id === existingId);
          return d ? !isControllerKind(d.kind) : false;
        });
        return [...withoutControllers, id];
      }

      const isMouse = clicked.kind === 'rawMouse';
      const withoutSameKmSlot = prev.filter((existingId) => {
        const d = availableDevices.find((item) => item.id === existingId);
        if (!d) return false;
        if (isControllerKind(d.kind)) return true;
        return isMouse ? d.kind !== 'rawMouse' : d.kind === 'rawMouse';
      });
      return [...withoutSameKmSlot, id];
    });
  };

  const start = async () => {
    setStarting(true);
    setError(null);
    try {
      const targetLayout = selected === 'custom' ? resolvedCustom.layout : selected;
      const clampedCustom = Math.max(1, Math.min(16, customCount || 1));
      await bridge.session.startSplitTest({
        gameId,
        screenIndex: activeScreenIndex,
        layout: targetLayout,
        instanceCount: selected === 'custom' ? clampedCustom : undefined,
        deviceIds: selectedDeviceIds,
      });
      onClose();
    } catch (e: unknown) {
      setError(e instanceof Error ? e.message : String(e));
    } finally {
      setStarting(false);
    }
  };

  return (
    <Dialog
      open={open}
      onClose={() => !starting && onClose()}
      title={t('splitCalculator.setup.title')}
      icon="sliders"
      className="w-[min(600px,92vw)]"
    >
      <div className="grid gap-4">
        <p className="text-12 leading-relaxed text-ink-2">
          {t('splitCalculator.setup.intro')}
        </p>
        <p className="text-13 font-semibold text-ink">
          {t('splitCalculator.setup.description', { game: gameName })}
        </p>

        <div className="grid gap-2">
          <div className="grid grid-cols-3 gap-2">
            <div
              className={cn(
                'grid gap-1 rounded-ctl border px-3 py-2 text-left transition',
                selected === 'dualVertical' || selected === 'dualHorizontal'
                  ? 'border-ink bg-pane-3 text-ink'
                  : 'border-line bg-pane-2 text-ink-2 hover:border-line-strong hover:text-ink',
                starting && 'pointer-events-none opacity-60',
              )}
            >
              <button
                type="button"
                data-nav
                data-autofocus
                disabled={starting}
                onClick={() => setSelected(dualOrientation)}
                className="flex items-baseline justify-between gap-1 border-0 bg-transparent p-0 text-left text-inherit"
              >
                <span className="text-14 font-bold">2 × 1</span>
                <span className="text-11 text-ink-3">{t('splitCalculator.setup.slots', { count: 2 })}</span>
              </button>
              <div className="flex gap-1">
                {(['dualHorizontal', 'dualVertical'] as const).map((orient) => {
                  const activeOrient = dualOrientation === orient;
                  return (
                    <button
                      key={orient}
                      type="button"
                      data-nav
                      disabled={starting}
                      onClick={() => {
                        setDualOrientation(orient);
                        setSelected(orient);
                      }}
                      className={cn(
                        'flex-1 rounded px-1.5 py-0.5 text-11 font-medium transition',
                        activeOrient && (selected === 'dualVertical' || selected === 'dualHorizontal')
                          ? 'bg-ink text-on-light'
                          : activeOrient
                            ? 'bg-pane-3 text-ink'
                            : 'bg-pane text-ink-3 hover:text-ink',
                      )}
                    >
                      {t(orient === 'dualHorizontal' ? 'splitCalculator.setup.horizontal' : 'splitCalculator.setup.vertical')}
                    </button>
                  );
                })}
              </div>
            </div>
            {GRID_OPTIONS.map((opt) => (
              <button
                key={opt.layout}
                type="button"
                data-nav
                disabled={starting}
                onClick={() => setSelected(opt.layout)}
                className={cn(
                  'grid gap-0.5 rounded-ctl border px-3 py-2 text-left transition',
                  selected === opt.layout
                    ? 'border-ink bg-pane-3 text-ink'
                    : 'border-line bg-pane-2 text-ink-2 hover:border-line-strong hover:text-ink',
                )}
              >
                <span className="text-14 font-bold">{opt.label}</span>
                <span className="text-12 text-ink-3">
                  {t('splitCalculator.setup.slots', { count: opt.slots })}
                </span>
              </button>
            ))}
            <button
              type="button"
              data-nav
              disabled={starting}
              onClick={() => setSelected('custom')}
              className={cn(
                'grid gap-0.5 rounded-ctl border px-3 py-2 text-left transition',
                selected === 'custom'
                  ? 'border-ink bg-pane-3 text-ink'
                  : 'border-line bg-pane-2 text-ink-2 hover:border-line-strong hover:text-ink',
              )}
            >
              <span className="text-14 font-bold">{t('splitCalculator.setup.custom')}</span>
              <span className="text-12 text-ink-3">
                {t('splitCalculator.setup.slots', { count: customCount })}
              </span>
            </button>
          </div>

          {selected === 'custom' && (
            <div className="flex flex-wrap items-center justify-between gap-3 rounded-ctl border border-line bg-pane-2 px-3 py-2">
              <div className="flex items-center gap-2.5 text-13 text-ink">
                <span>{t('splitCalculator.setup.customCount')}</span>
                <div className="inline-flex items-center gap-1">
                  <Button
                    type="button"
                    size="sm"
                    variant="ghost"
                    data-nav
                    disabled={starting || customCount <= 1}
                    aria-label="-"
                    onClick={() => setCustomCount((c) => Math.max(1, c - 1))}
                  >
                    −
                  </Button>
                  <span className="data min-w-[2.25rem] text-center text-14 font-bold text-ink">{customCount}</span>
                  <Button
                    type="button"
                    size="sm"
                    variant="ghost"
                    data-nav
                    disabled={starting || customCount >= 16}
                    aria-label="+"
                    onClick={() => setCustomCount((c) => Math.min(16, c + 1))}
                  >
                    +
                  </Button>
                </div>
              </div>
              <span className="text-12 text-ink-3">
                {t('splitCalculator.setup.customHint', {
                  count: customCount,
                  grid: resolvedCustom.label,
                  empty: Math.max(0, resolvedCustom.slots - customCount),
                })}
              </span>
            </div>
          )}
        </div>

        {screens.length > 0 && (
          <div className="grid gap-1.5">
            <span className="text-12 font-semibold text-ink-2">{t('splitCalculator.setup.monitor')}</span>
            <div className="flex flex-wrap gap-2">
              {screens.map((s) => (
                <button
                  key={s.index}
                  type="button"
                  data-nav
                  disabled={starting}
                  onClick={() => setScreenIndex(s.index)}
                  className={cn(
                    'flex items-center gap-1.5 rounded-ctl border px-3 py-1.5 text-12 transition',
                    activeScreenIndex === s.index
                      ? 'border-ink bg-pane-3 text-ink'
                      : 'border-line bg-pane-2 text-ink-2 hover:border-line-strong hover:text-ink',
                  )}
                >
                  <Icon name="monitor" className="size-3.5" />
                  <span>
                    {t('splitCalculator.setup.monitorItem', {
                      number: s.displayIndex + 1,
                      width: s.bounds.width,
                      height: s.bounds.height,
                    })}
                    {s.isPrimary ? ` (${t('splitCalculator.setup.monitorPrimary')})` : ''}
                  </span>
                </button>
              ))}
            </div>
          </div>
        )}

        <div className="grid gap-1.5">
          <span className="text-12 font-semibold text-ink-2">{t('splitCalculator.setup.devices')}</span>
          {availableDevices.length === 0 ? (
            <p className="text-12 text-ink-3">{t('splitCalculator.setup.noDevices')}</p>
          ) : (
            <div className="flex flex-wrap gap-2">
              {availableDevices.map((d) => {
                const picked = selectedDeviceIds.includes(d.id);
                const active = activeDeviceIds.has(d.id);
                return (
                  <button
                    key={d.id}
                    type="button"
                    data-nav
                    disabled={starting}
                    onClick={() => toggleDevice(d.id)}
                    className={cn(
                      'flex items-center gap-1.5 rounded-ctl border px-3 py-1.5 text-12 transition',
                      picked
                        ? 'border-ink bg-pane-3 text-ink'
                        : 'border-line bg-pane-2 text-ink-2 hover:border-line-strong hover:text-ink',
                      active && 'border-ok ring-2 ring-ok/60 bg-ok/15 text-ink',
                    )}
                  >
                    <span
                      className={cn(
                        'size-2 shrink-0 rounded-full transition-opacity',
                        active ? 'bg-ok opacity-100 animate-pulse' : 'bg-ok opacity-0',
                      )}
                    />
                    <Icon name={deviceIcon(d.kind)} className="size-3.5" />
                    <span className="max-w-[200px] truncate">{d.name}</span>
                  </button>
                );
              })}
            </div>
          )}
        </div>

        <div className="rounded-ctl border border-warn/30 bg-warn/10 px-3.5 py-2.5 text-12 leading-relaxed text-warn">
          {t('splitCalculator.disclaimer')}
        </div>

        {error && (
          <p className="rounded-ctl border border-danger/40 bg-danger/10 px-3 py-2 text-12 text-danger">
            {error}
          </p>
        )}

        <div className="flex justify-end gap-2 pt-1">
          <Button variant="ghost" disabled={starting} onClick={onClose}>
            {t('common.cancel')}
          </Button>
          <Button variant="primary" disabled={starting} onClick={() => void start()}>
            {starting ? <Spinner /> : <Icon name="play" />}
            {t('splitCalculator.setup.start')}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}

export function SplitTestLiveDialog({
  splitTest,
  onStopSession,
}: {
  splitTest?: SplitTestSnapshot;
  onStopSession: () => void;
}) {
  const t = useT();
  const [busy, setBusy] = useState(false);

  if (!splitTest || splitTest.phase === 'idle') return null;

  const isLaunching = splitTest.phase === 'launching';
  const isWaiting = splitTest.phase === 'waitingForNext';
  const isFinished = splitTest.phase === 'finished';
  const canAddMore = isWaiting && splitTest.currentInstance < splitTest.maxSlots;

  const runAction = async (fn: () => Promise<unknown>) => {
    setBusy(true);
    try {
      await fn();
    } finally {
      setBusy(false);
    }
  };

  return (
    <Dialog
      open
      onClose={() => {
        if (isFinished) onStopSession();
      }}
      title={t('splitCalculator.live.title', {
        current: splitTest.currentInstance,
        max: splitTest.maxSlots,
      })}
      icon="sliders"
      className="w-[min(600px,92vw)]"
    >
      <div className="grid gap-4">
        {isLaunching && (
          <div className="flex items-center gap-2.5 rounded-ctl border border-line bg-pane-2 px-3.5 py-3 text-13 text-ink-2">
            <Spinner />
            <span>
              {t('splitCalculator.live.launching', { number: splitTest.currentInstance + 1 })}
            </span>
          </div>
        )}

        <div className="grid grid-cols-3 gap-2.5">
          <MetricBox
            label="CPU"
            value={formatPct(splitTest.liveCpuPercent)}
            delta={formatDelta(splitTest.liveCpuDelta)}
            level={splitTest.liveCpuPercent >= 95 ? 'danger' : splitTest.liveCpuPercent >= 85 ? 'warning' : 'normal'}
          />
          <MetricBox
            label="RAM"
            value={formatPct(splitTest.liveRamPercent)}
            delta={formatDelta(splitTest.liveRamDelta)}
            level={splitTest.liveRamPercent >= 95 ? 'danger' : splitTest.liveRamPercent >= 85 ? 'warning' : 'normal'}
          />
          <MetricBox
            label="GPU"
            value={formatPct(splitTest.liveGpuPercent)}
            delta={formatDelta(splitTest.liveGpuDelta)}
            level={(splitTest.liveGpuPercent ?? 0) >= 95 ? 'danger' : (splitTest.liveGpuPercent ?? 0) >= 85 ? 'warning' : 'normal'}
          />
        </div>

        {!isFinished && splitTest.loadLevel === 'danger' && (
          <div className="flex items-start gap-2.5 rounded-ctl border border-danger/40 bg-danger/10 px-3.5 py-2.5 text-12 leading-relaxed text-danger">
            <Icon name="warning" className="mt-0.5 size-4 shrink-0" />
            <span>{t('splitCalculator.live.highLoadWarning')}</span>
          </div>
        )}
        {!isFinished && splitTest.loadLevel === 'warning' && (
          <div className="flex items-start gap-2.5 rounded-ctl border border-warn/40 bg-warn/10 px-3.5 py-2.5 text-12 leading-relaxed text-warn">
            <Icon name="warning" className="mt-0.5 size-4 shrink-0" />
            <span>{t('splitCalculator.live.warnLoadWarning')}</span>
          </div>
        )}

        {splitTest.history.length > 0 && (
          <div className="grid max-h-40 gap-1 overflow-y-auto rounded-ctl border border-line bg-pane-2 p-2.5 text-12">
            {splitTest.history.map((h) => (
              <div key={h.instanceCount} className="flex items-center justify-between gap-2 text-ink-2">
                <span className="font-semibold text-ink">
                  {h.instanceCount === 0
                    ? t('splitCalculator.live.noInstances')
                    : t('splitCalculator.live.instanceRow', { count: h.instanceCount })}
                </span>
                <span className="font-mono text-11">
                  CPU {formatPct(h.cpuPercent)}
                  {h.cpuDelta !== undefined ? ` (${formatDelta(h.cpuDelta)})` : ''} · RAM {formatPct(h.ramPercent)}
                  {h.ramDelta !== undefined ? ` (${formatDelta(h.ramDelta)})` : ''} · GPU {formatPct(h.gpuPercent)}
                  {h.gpuDelta !== undefined ? ` (${formatDelta(h.gpuDelta)})` : ''}
                </span>
              </div>
            ))}
          </div>
        )}

        {isFinished && splitTest.summary && (
          <div className="grid gap-2 rounded-ctl border border-line-strong bg-pane-3 p-3.5">
            <div className="text-14 font-bold text-ink">
              {t('splitCalculator.summary.safeResult', {
                safe: splitTest.summary.safeInstances,
                unsafe: splitTest.summary.safeInstances + 1,
              })}
            </div>
            <div className="text-12 text-ink-2">
              {t('splitCalculator.summary.avgIncrease', {
                cpu: formatDelta(splitTest.summary.avgCpuDelta) ?? '0%',
                ram: formatDelta(splitTest.summary.avgRamDelta) ?? '0%',
                gpu:
                  splitTest.summary.avgGpuDelta !== undefined && splitTest.summary.avgGpuDelta !== null
                    ? formatDelta(splitTest.summary.avgGpuDelta) ?? 'N/A'
                    : 'N/A',
              })}
            </div>
          </div>
        )}

        <div className="rounded-ctl border border-warn/30 bg-warn/10 px-3 py-2 text-11 leading-relaxed text-warn">
          {t('splitCalculator.disclaimer')}
        </div>

        <div className="flex flex-wrap items-center justify-between gap-2 pt-1">
          <Button variant="ghost" onClick={() => void bridge.window.minimize()}>
            {t('splitCalculator.live.minimize')}
          </Button>
          <div className="flex flex-wrap justify-end gap-2">
            {isWaiting && (
              <>
                <Button variant="ghost" disabled={busy} onClick={() => void runAction(() => bridge.session.finishSplitTest())}>
                  {t('splitCalculator.live.finish')}
                </Button>
                {canAddMore && (
                  <Button variant="primary" disabled={busy} onClick={() => void runAction(() => bridge.session.continueSplitTest())}>
                    {busy ? <Spinner /> : <Icon name="play" />}
                    {t('splitCalculator.live.nextInstance', { number: splitTest.currentInstance + 1 })}
                  </Button>
                )}
              </>
            )}
            {isFinished && (
              <Button variant="primary" disabled={busy} onClick={onStopSession}>
                {t('splitCalculator.summary.stopAndClose')}
              </Button>
            )}
          </div>
        </div>
      </div>
    </Dialog>
  );
}

function MetricBox({
  label,
  value,
  delta,
  level,
}: {
  label: string;
  value: string;
  delta: string | null;
  level: 'normal' | 'warning' | 'danger';
}) {
  return (
    <div
      className={cn(
        'grid gap-0.5 rounded-ctl border px-3 py-2',
        level === 'danger'
          ? 'border-danger/50 bg-danger/10'
          : level === 'warning'
            ? 'border-warn/50 bg-warn/10'
            : 'border-line bg-pane-2',
      )}
    >
      <span className="text-11 font-semibold uppercase tracking-wide text-ink-3">{label}</span>
      <span className={cn('text-16 font-bold', level === 'danger' ? 'text-danger' : level === 'warning' ? 'text-warn' : 'text-ink')}>
        {value}
      </span>
      <span className="text-11 text-ink-2">{delta ?? '—'}</span>
    </div>
  );
}
