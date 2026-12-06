import { useEffect, useRef, useState } from 'react';
import { bridge, type InstanceAudioState, type SessionInstance } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { Button, Dialog, Icon, PlayerTag, Spinner, cn } from '@/ui';
import { nicknameOf } from './model';

interface InstanceAudioDialogProps {
  instance: SessionInstance | null;
  onClose: () => void;
}

export function InstanceAudioDialog({ instance, onClose }: InstanceAudioDialogProps) {
  const t = useT();
  const run = useRun();
  const [state, setState] = useState<InstanceAudioState | null>(null);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);
  const [outputsOpen, setOutputsOpen] = useState(false);
  const volumeTimer = useRef<number | null>(null);

  const playerNumber = instance?.playerNumber ?? 0;

  useEffect(() => {
    setOutputsOpen(false);
    return () => {
      if (volumeTimer.current !== null) {
        window.clearTimeout(volumeTimer.current);
        volumeTimer.current = null;
      }
    };
  }, [playerNumber]);

  useEffect(() => {
    if (playerNumber <= 0) {
      setState(null);
      return;
    }

    let cancelled = false;
    setLoading(true);
    void run(() => bridge.session.getInstanceAudio({ playerNumber }))
      .then((res) => {
        if (!cancelled && res) setState(res);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [playerNumber, run]);

  const apply = async (patch: { muted?: boolean; volume?: number; outputDeviceId?: string }) => {
    if (!instance) return;
    setBusy(true);
    try {
      const updated = await run(() =>
        bridge.session.setInstanceAudio({
          playerNumber: instance.playerNumber,
          ...patch,
        }),
      );
      if (updated) setState(updated);
    } finally {
      setBusy(false);
    }
  };

  const reset = () => void apply({ muted: false, volume: 100, outputDeviceId: 'Default' });

  const name = instance ? nicknameOf(instance, t) : '';
  const muted = state?.muted ?? instance?.audioMuted ?? false;
  const volume = state?.volume ?? instance?.audioVolume ?? 100;
  const outputDeviceId = state?.outputDeviceId ?? instance?.audioOutputId ?? 'Default';
  const outputs =
    state?.outputs && state.outputs.length > 0
      ? state.outputs
      : [{ value: 'Default', label: t('common.default') }];
  const activeOutputLabel = outputs.find((o) => o.value === outputDeviceId)?.label ?? t('common.default');

  return (
    <Dialog
      open={Boolean(instance)}
      onClose={() => {
        if (outputsOpen) {
          setOutputsOpen(false);
          return;
        }
        onClose();
      }}
      title={t('session.audio.title')}
      icon={muted ? 'mute' : 'speaker'}
      className="w-[min(460px,92vw)]"
    >
      {instance && (
        <div className="grid gap-4">
          <div className="flex items-center justify-between gap-3 rounded-ctl bg-pane-2 px-3.5 py-2.5">
            <div className="flex min-w-0 items-center gap-2.5">
              <PlayerTag n={playerNumber} />
              <b className="truncate text-15 font-bold text-ink">{name}</b>
            </div>
            {instance.processId !== undefined && (
              <span className="data shrink-0 text-12 text-ink-3">
                {t('session.instance.pid', { pid: String(instance.processId) })}
              </span>
            )}
          </div>

          {loading && !state ? (
            <div className="grid place-items-center py-6 text-13 text-ink-2">
              <span className="inline-flex items-center gap-2">
                <Spinner /> {t('common.loading')}
              </span>
            </div>
          ) : (
            <>
              <button
                type="button"
                role="switch"
                aria-checked={muted}
                disabled={busy}
                data-nav
                data-autofocus
                onClick={() => void apply({ muted: !muted })}
                className="flex w-full cursor-pointer items-center justify-between gap-4 rounded-ctl border border-line bg-pane-2 px-3.5 py-3 text-left transition-colors hover:bg-pane-3 disabled:cursor-not-allowed disabled:opacity-60"
              >
                <span className="flex items-center gap-2.5">
                  <Icon name={muted ? 'mute' : 'speaker'} className={cn('size-4', muted ? 'text-warn' : 'text-ink')} />
                  <b className="text-14 font-[650] text-ink">{t('session.audio.muteLabel')}</b>
                </span>
                <span
                  aria-hidden="true"
                  className={cn(
                    'relative inline-flex h-6 w-11 shrink-0 items-center rounded-full border transition-colors',
                    muted ? 'border-ink bg-ink' : 'border-line bg-pane-3',
                  )}
                >
                  <span
                    className={cn(
                      'inline-block size-4 rounded-full transition-transform',
                      muted ? 'translate-x-5 bg-on-light' : 'translate-x-1 bg-ink-2',
                    )}
                  />
                </span>
              </button>

              <div className="grid gap-2 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
                <div className="flex items-baseline justify-between gap-2">
                  <label htmlFor="instance-audio-volume" className="text-14 font-[650] text-ink">
                    {t('session.audio.volumeLabel')}
                  </label>
                  <span className="data text-13 font-[650] text-ink-2">{volume}%</span>
                </div>
                <input
                  id="instance-audio-volume"
                  type="range"
                  min={0}
                  max={100}
                  step={1}
                  value={volume}
                  data-nav
                  onChange={(e) => {
                    const nextVol = Number(e.target.value);
                    setState((prev) => (prev ? { ...prev, volume: nextVol } : prev));
                    if (volumeTimer.current !== null) window.clearTimeout(volumeTimer.current);
                    volumeTimer.current = window.setTimeout(() => {
                      volumeTimer.current = null;
                      void apply({ volume: nextVol });
                    }, 120);
                  }}
                  onMouseUp={(e) => {
                    if (volumeTimer.current !== null) {
                      window.clearTimeout(volumeTimer.current);
                      volumeTimer.current = null;
                    }
                    void apply({ volume: Number(e.currentTarget.value) });
                  }}
                  onTouchEnd={(e) => {
                    if (volumeTimer.current !== null) {
                      window.clearTimeout(volumeTimer.current);
                      volumeTimer.current = null;
                    }
                    void apply({ volume: Number(e.currentTarget.value) });
                  }}
                  className="w-full accent-ink"
                />
              </div>

              <div className="grid gap-2 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
                <span className="text-14 font-[650] text-ink">{t('session.audio.outputLabel')}</span>
                <button
                  type="button"
                  disabled={busy}
                  data-nav
                  aria-expanded={outputsOpen}
                  onClick={() => setOutputsOpen((v) => !v)}
                  className="flex w-full cursor-pointer items-center justify-between gap-2 rounded-ctl border border-line bg-pane-3 px-3 py-2 text-left text-13 text-ink transition-colors hover:border-ink/40 disabled:cursor-not-allowed disabled:opacity-60"
                >
                  <span className="truncate">{activeOutputLabel}</span>
                  <Icon name="chev-r" className={cn('size-4 shrink-0 text-ink-3 transition-transform duration-150', outputsOpen && 'rotate-90')} />
                </button>
                {outputsOpen && (
                  <ul className="m-0 grid max-h-44 list-none gap-1 overflow-y-auto p-0 pt-1">
                    {outputs.map((o) => {
                      const selected = o.value === outputDeviceId;
                      return (
                        <li key={o.value}>
                          <button
                            type="button"
                            disabled={busy}
                            data-nav
                            onClick={() => {
                              setOutputsOpen(false);
                              if (!selected) void apply({ outputDeviceId: o.value });
                            }}
                            className={cn(
                              'flex w-full cursor-pointer items-center justify-between gap-2 rounded-ctl border-0 px-3 py-2 text-left text-13 transition-colors',
                              selected ? 'bg-ink font-semibold text-on-light' : 'bg-pane text-ink hover:bg-pane-3',
                            )}
                          >
                            <span className="truncate">{o.label}</span>
                            {selected && <Icon name="check" className="size-4 shrink-0" />}
                          </button>
                        </li>
                      );
                    })}
                  </ul>
                )}
              </div>

              {state && !state.hasAudioSession && (
                <p className="m-0 text-12 leading-[1.45] text-ink-3">{t('session.audio.pendingHint')}</p>
              )}
            </>
          )}

          <div className="flex items-center justify-between gap-2 pt-1">
            <Button variant="ghost" size="sm" data-nav disabled={busy || loading} onClick={reset}>
              <Icon name="refresh" />
              {t('session.audio.reset')}
            </Button>
            <Button variant="primary" size="sm" data-nav onClick={onClose}>
              {t('common.close')}
            </Button>
          </div>
        </div>
      )}
    </Dialog>
  );
}
