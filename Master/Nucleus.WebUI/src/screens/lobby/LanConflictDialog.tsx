import { useEffect, useMemo, useRef, useState } from 'react';
import { bridge, type LanIdentityConflict, type LanSessionInfo, type SetupPlayer } from '@/bridge';
import { useI18n } from '@/i18n';
import { Button, Dialog, Icon, PlayerTag, Spinner, Switch, cn } from '@/ui';

interface LanConflictDialogProps {
  open: boolean;
  joiningSession: LanSessionInfo | null;
  conflicts: LanIdentityConflict[];
  players: SetupPlayer[];
  saveProfileOnLaunch: boolean;
  onToggleSaveProfile: (enabled: boolean) => void;
  onResolved: () => Promise<LanIdentityConflict[]>;
  onLaunchAfterResolve: () => Promise<void>;
  onClose: () => void;
}

interface DraftEdit {
  nickname: string;
  steamId: string;
}

function randomSteamId(): string {
  const suffix = Math.floor(100_000_000 + Math.random() * 900_000_000);
  return `76561199${suffix}`;
}

export function LanConflictDialog({
  open,
  joiningSession,
  conflicts,
  players,
  saveProfileOnLaunch,
  onToggleSaveProfile,
  onResolved,
  onLaunchAfterResolve,
  onClose,
}: LanConflictDialogProps) {
  const { t } = useI18n();
  const [edits, setEdits] = useState<Record<number, DraftEdit>>({});
  const [saving, setSaving] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const wasOpen = useRef(false);

  useEffect(() => {
    if (open && !wasOpen.current) {
      const next: Record<number, DraftEdit> = {};
      for (const c of conflicts) {
        next[c.playerNumber] = { nickname: c.nickname, steamId: c.steamId };
      }
      setEdits(next);
      setError(null);
    }
    wasOpen.current = open;
  }, [open, conflicts]);

  const localDuplicatePlayers = useMemo(() => {
    const bySid = new Map<string, number[]>();
    for (const p of players) {
      const sid = (edits[p.number]?.steamId ?? p.steamId ?? '').trim();
      if (!sid) continue;
      const list = bySid.get(sid) ?? [];
      list.push(p.number);
      bySid.set(sid, list);
    }
    const dupes = new Set<number>();
    for (const list of bySid.values()) {
      if (list.length > 1) {
        for (const num of list) dupes.add(num);
      }
    }
    return dupes;
  }, [players, edits]);

  if (!joiningSession) return null;

  const setField = (playerNumber: number, field: keyof DraftEdit, value: string) => {
    setError(null);
    setEdits((prev) => ({
      ...prev,
      [playerNumber]: {
        nickname: prev[playerNumber]?.nickname ?? '',
        steamId: prev[playerNumber]?.steamId ?? '',
        [field]: value,
      },
    }));
  };

  const applyAndRecheck = async () => {
    if (saving || localDuplicatePlayers.size > 0) return;
    setSaving(true);
    setError(null);
    try {
      const settings = await bridge.profiles.getSettings();
      const updatedSlots = settings.slots.map((slot, index) => {
        const edit = edits[index + 1];
        if (!edit) return slot;
        return {
          ...slot,
          nickname: edit.nickname.trim(),
          steamId: slot.steamIdLocked ? slot.steamId : edit.steamId.trim(),
        };
      });

      const validation = await bridge.profiles.saveSettings({
        ...settings,
        slots: updatedSlots,
      });
      if (validation.length > 0) {
        setError(Array.from(new Set(validation.map((v) => v.message))).join(' '));
        return;
      }

      const remaining = await onResolved();
      if (remaining.length === 0) {
        onClose();
        await onLaunchAfterResolve();
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : t('lanSession.errors.check'));
    } finally {
      setSaving(false);
    }
  };

  const hostPlayers = joiningSession.playerNicknames ?? [];

  return (
    <Dialog
      open={open}
      onClose={onClose}
      title={t('lanSession.conflicts.title')}
      icon="warning"
      className="w-[min(640px,92vw)]"
    >
      <div className="grid gap-4">
        <p className="text-14 leading-[1.5] text-ink-2">{t('lanSession.conflicts.description')}</p>

        <div className="rounded-pane-2 bg-pane-2 px-4 py-3 text-13">
          <div className="font-semibold text-ink">
            {joiningSession.machineName} · {joiningSession.ipAddress}
          </div>
          <div className="mt-1.5 text-ink-2">{t('lanSession.conflicts.hostPlayersLabel')}</div>
          <div className="mt-1.5 flex flex-wrap gap-1.5">
            {hostPlayers.length > 0 ? (
              hostPlayers.map((name, idx) => (
                <span key={`${name}-${idx}`} className="inline-flex items-center rounded-tag bg-pane-3 px-2.5 py-0.5 text-12 font-[580] text-ink">
                  {name}
                </span>
              ))
            ) : (
              <span className="text-12 text-ink-3">{t('lanSession.conflicts.hostPlayersUnknown')}</span>
            )}
          </div>
        </div>

        <ul className="m-0 grid max-h-[42vh] list-none gap-2.5 overflow-y-auto p-0 pr-1">
          {conflicts.map((c) => {
            const draft = edits[c.playerNumber] ?? { nickname: c.nickname, steamId: c.steamId };
            const isLocalSteamDupe = localDuplicatePlayers.has(c.playerNumber);
            return (
              <li key={c.playerNumber} className="grid gap-2.5 rounded-ctl bg-pane-2 px-4 py-3">
                <div className="flex items-center gap-2.5">
                  <PlayerTag n={c.playerNumber} size="md" />
                  <span className="text-14 font-semibold text-ink">
                    {t('lanSession.conflicts.playerLabel', { number: c.playerNumber })}
                  </span>
                </div>

                {c.nicknameConflict && (
                  <div className="grid gap-1">
                    <div className="flex items-center justify-between text-12">
                      <span className="font-[580] text-ink-2">{t('profiles.settings.slots.nickname')}</span>
                      <span className="text-warn">{t('lanSession.conflicts.nicknameInUse')}</span>
                    </div>
                    <input
                      value={draft.nickname}
                      spellCheck={false}
                      maxLength={24}
                      onChange={(e) => setField(c.playerNumber, 'nickname', e.target.value)}
                      className="h-9 w-full rounded-md border-0 bg-pane-3 px-2.5 text-14 text-ink outline-none focus:shadow-[inset_0_0_0_1.5px_var(--color-ink)]"
                    />
                  </div>
                )}

                {(c.steamIdConflict || isLocalSteamDupe) && (
                  <div className="grid gap-1">
                    <div className="flex items-center justify-between text-12">
                      <span className="font-[580] text-ink-2">{t('profiles.settings.slots.steamId')}</span>
                      <span className="text-warn">{t('lanSession.conflicts.steamIdInUse')}</span>
                    </div>
                    <div className="flex items-center gap-2">
                      <input
                        value={draft.steamId}
                        inputMode="numeric"
                        spellCheck={false}
                        onChange={(e) => setField(c.playerNumber, 'steamId', e.target.value.trim())}
                        className="data h-9 min-w-0 flex-1 rounded-md border-0 bg-pane-3 px-2.5 text-14 tabular-nums text-ink outline-none focus:shadow-[inset_0_0_0_1.5px_var(--color-ink)]"
                      />
                      <Button
                        size="sm"
                        variant="ghost"
                        onClick={() => setField(c.playerNumber, 'steamId', randomSteamId())}
                        data-nav
                      >
                        {t('lanSession.conflicts.randomize')}
                      </Button>
                    </div>
                  </div>
                )}
              </li>
            );
          })}
        </ul>

        {error && (
          <p role="alert" className={cn('flex items-center gap-2 rounded-ctl bg-pane-2 px-3 py-2 text-13 text-danger')}>
            <Icon name="warning" className="size-4 shrink-0" />
            {error}
          </p>
        )}

        <div className="grid gap-1.5 rounded-pane-2 bg-pane-2 px-4 py-3">
          <label className="flex items-center justify-between gap-3 text-13 font-[580] text-ink">
            <span>{t('setup.launch.saveProfile')}</span>
            <Switch
              checked={saveProfileOnLaunch}
              onChange={onToggleSaveProfile}
              aria-label={t('setup.launch.saveProfile')}
            />
          </label>
          <p className="text-12 leading-[1.4] text-ink-3">{t('lanSession.conflicts.saveProfileHint')}</p>
        </div>

        <div className="flex justify-end gap-2">
          <Button variant="ghost" onClick={onClose} disabled={saving} data-nav>
            {t('common.cancel')}
          </Button>
          <Button
            variant="primary"
            onClick={() => void applyAndRecheck()}
            disabled={saving || conflicts.length === 0 || localDuplicatePlayers.size > 0}
            data-nav
          >
            {saving && <Spinner />}
            {t('lanSession.conflicts.saveAndContinue')}
          </Button>
        </div>
      </div>
    </Dialog>
  );
}
