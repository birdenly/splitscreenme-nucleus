import { useEffect, useState } from 'react';
import { bridge, type InstanceAudioState, type SessionInstance } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { Button, Dialog, Icon, MiniSelect, PlayerTag, Spinner, Switch, cn } from '@/ui';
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

  const playerNumber = instance?.playerNumber ?? 0;

  useEffect(() => {
    if (!instance) {
      setState(null);
      return;
    }

    let cancelled = false;
    setLoading(true);
    void run(() => bridge.session.getInstanceAudio({ playerNumber: instance.playerNumber }))
      .then((res) => {
        if (!cancelled && res) setState(res);
      })
      .finally(() => {
        if (!cancelled) setLoading(false);
      });

    return () => {
      cancelled = true;
    };
  }, [instance, run]);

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

  return (
    <Dialog
      open={Boolean(instance)}
      onClose={onClose}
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
              <label className="flex cursor-pointer items-center justify-between gap-4 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
                <span className="flex items-center gap-2.5">
                  <Icon name={muted ? 'mute' : 'speaker'} className={cn('size-4', muted ? 'text-warn' : 'text-ink')} />
                  <b className="text-14 font-[650] text-ink">{t('session.audio.muteLabel')}</b>
                </span>
                <Switch
                  checked={muted}
                  disabled={busy}
                  onChange={(next) => void apply({ muted: next })}
                  aria-label={t('session.audio.muteLabel')}
                />
              </label>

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
                  onChange={(e) => {
                    const nextVol = Number(e.target.value);
                    setState((prev) => (prev ? { ...prev, volume: nextVol } : prev));
                  }}
                  onMouseUp={(e) => void apply({ volume: Number(e.currentTarget.value) })}
                  onKeyUp={(e) => void apply({ volume: Number(e.currentTarget.value) })}
                  onTouchEnd={(e) => void apply({ volume: Number(e.currentTarget.value) })}
                  className="w-full accent-ink"
                />
              </div>

              <div className="grid gap-2 rounded-ctl border border-line bg-pane-2 px-3.5 py-3">
                <label htmlFor="instance-audio-output" className="text-14 font-[650] text-ink">
                  {t('session.audio.outputLabel')}
                </label>
                <MiniSelect
                  id="instance-audio-output"
                  value={outputDeviceId}
                  disabled={busy}
                  onChange={(e) => void apply({ outputDeviceId: e.target.value })}
                  aria-label={t('session.audio.outputLabel')}
                >
                  {outputs.map((o) => (
                    <option key={o.value} value={o.value}>
                      {o.label}
                    </option>
                  ))}
                </MiniSelect>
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
