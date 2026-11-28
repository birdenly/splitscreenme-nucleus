import { useState } from 'react';
import { Link } from 'react-router';
import { useBridgeQuery, type SessionActionInfo, type SessionAction, type SplitCapacity } from '@/bridge';
import { HandlerNotes } from '@/components/HandlerNotes';
import { useT, type TFunction } from '@/i18n';
import { setupPath } from '@/lib/library';
import { cn, Icon, Pane, Spinner, type IconName } from '@/ui';
import { Keys } from './SessionHeader';
import type { SessionView } from './model';
import type { SessionCommands } from './useSessionCommands';

/** The handler notes: how to connect the copies in game, written by the handler author. */
export function NotesPane({ gameId }: { gameId?: string }) {
  const t = useT();
  const { data: details, isPending, isError } = useBridgeQuery('library.get', { gameId: gameId ?? '' }, { enabled: Boolean(gameId) });
  const notes = details?.notes?.trim();
  return (
    <Pane
      as="section"
      aria-labelledby="notes-title"
      className="flex min-h-[150px] flex-1 flex-col px-5 pt-5 pb-[18px] [@media(max-height:820px)]:px-[18px] [@media(max-height:820px)]:pt-4 [@media(max-height:820px)]:pb-3.5"
    >
      <h2 id="notes-title" className="type-h3 mb-1">
        {t('session.notes.title')}
      </h2>
      <p className="mb-3.5 text-13 text-ink-3">
        {details?.maintainer ? t('session.notes.byMaintainer', { name: details.maintainer }) : t('session.notes.byAuthor')}
      </p>
      <div
        className="min-h-0 flex-1 overflow-y-auto pr-1 text-small"
        tabIndex={notes ? 0 : undefined}
        aria-label={notes ? t('session.notes.textLabel') : undefined}
      >
        {gameId && isPending ? (
          <p className="flex items-center gap-2 text-ink-2">
            <Spinner /> {t('session.notes.loading')}
          </p>
        ) : notes ? (
          <HandlerNotes className="text-small leading-[1.55]">{notes}</HandlerNotes>
        ) : (
          <p className="text-ink-2">{isError ? t('session.notes.error') : t('session.notes.empty')}</p>
        )}
      </div>
      {gameId && (
        <Link
          to={setupPath(gameId)}
          className="mt-3 inline-flex items-center gap-1.5 self-start rounded text-small font-semibold text-ink-2 no-underline hover:text-ink [@media(max-height:760px)]:hidden"
        >
          <Icon name="users" className="size-[15px]" />
          {t('session.links.openLobby')}
        </Link>
      )}
    </Pane>
  );
}

/** Live SplitCalculator: shows measured instance RAM, safe physical cap, and virtual memory fallback. */
export function SplitCapacityPane({ capacity }: { capacity?: SplitCapacity }) {
  const t = useT();
  if (!capacity) return null;

  const formatGb = (mb: number) => `${(mb / 1024).toFixed(1)} GB`;

  return (
    <Pane as="section" aria-labelledby="capacity-title" className="px-5 py-4 [@media(max-height:820px)]:px-[18px] [@media(max-height:820px)]:py-3.5">
      <div className="flex items-center justify-between gap-2">
        <h2 id="capacity-title" className="type-h3">
          {t('session.capacity.title')}
        </h2>
        <span className={cn('rounded-tag px-2 py-0.5 text-11 font-bold', capacity.exceedsPhysicalRam ? 'bg-warn/15 text-warn' : 'bg-ok/15 text-ok')}>
          {t('session.capacity.maxPhysicalBadge', { count: capacity.maxPhysicalInstances })}
        </span>
      </div>
      <div className="mt-2 grid gap-1 text-13 text-ink-2">
        <p>{t('session.capacity.perInstance', { instance: formatGb(capacity.instanceRamMb), headroom: formatGb(capacity.projectedHeadroomMb) })}</p>
        <p>{t('session.capacity.idleRam', { free: formatGb(capacity.idleAvailableRamMb), total: formatGb(capacity.totalRamMb) })}</p>
        {capacity.maxVirtualInstances > capacity.maxPhysicalInstances && (
          <p className="text-12 text-warn">
            {t('session.capacity.virtualWarning', { count: capacity.maxVirtualInstances })}
          </p>
        )}
      </div>
    </Pane>
  );
}

const ACTION_ICON: Record<SessionAction, IconName> = {
  toggleTopmost: 'layers',
  setFocus: 'window',
  resetWindows: 'refresh',
  cutscenesMode: 'play',
  switchLayout: 'swap',
  toggleShortcutsReminder: 'keyboard',
  switchMergerForeground: 'multi',
};

function unavailableReason(a: SessionActionInfo, view: SessionView, t: TFunction): string | undefined {
  const s = view.snapshot;
  if (view.ended) return t('session.controls.unavailable.ended');
  if (s.state !== 'running') return t('session.controls.unavailable.notRunning');
  if (!a.available) return t('session.controls.unavailable.notApplicable');
  if (s.inputsLocked && a.action !== 'cutscenesMode') {
    return s.lockInputsKey ? t('session.controls.unavailable.locked', { key: s.lockInputsKey }) : t('session.controls.unavailable.lockedNoKey');
  }
  return undefined;
}

/** Session actions, the same as their hotkeys, plus the hotkeys that only exist as keys. */
export function ActionsPane({ view, commands }: { view: SessionView; commands: SessionCommands }) {
  const t = useT();
  const s = view.snapshot;
  const [busy, setBusy] = useState<SessionAction | null>(null);
  const run = async (action: SessionAction) => {
    setBusy(action);
    await commands.runAction(action);
    setBusy(null);
  };
  const keyOnly = [
    s.lockInputsKey ? { label: t('session.controls.lockKey'), keys: s.lockInputsKey } : null,
    s.stopHotkey ? { label: t('session.controls.stopKey'), keys: s.stopHotkey } : null,
  ].filter((k): k is { label: string; keys: string } => k !== null);

  return (
    <Pane
      as="section"
      aria-labelledby="actions-title"
      className="max-h-[62%] shrink-0 overflow-y-auto px-3.5 pt-3.5 pb-3 [@media(max-height:820px)]:pt-3"
    >
      <h2 id="actions-title" className="type-h3 mb-2 px-1">
        {t('session.controls.title')}
      </h2>
      <ul className="m-0 grid list-none grid-cols-1 gap-0.5 p-0">
        {s.actions.map((a) => {
          const reason = unavailableReason(a, view, t);
          return (
            <li key={a.action}>
              <button
                type="button"
                disabled={Boolean(reason) || busy !== null}
                title={reason ?? a.label}
                aria-describedby={reason ? `act-${a.action}-why` : undefined}
                onClick={() => void run(a.action)}
                data-nav
                className={cn(
                  'flex min-h-8 w-full items-center gap-2.5 rounded-ctl border-0 bg-transparent px-2 py-1 text-left text-13 text-ink',
                  'hover:bg-pane-2 disabled:cursor-not-allowed disabled:text-ink-3 disabled:hover:bg-transparent',
                )}
              >
                {busy === a.action ? <Spinner /> : <Icon name={ACTION_ICON[a.action] ?? 'bolt'} className="size-4 shrink-0 text-ink-2" />}
                <span className="min-w-0 flex-1 truncate">{a.label}</span>
                {a.hotkey && <Keys combo={a.hotkey} />}
                {reason && (
                  <span id={`act-${a.action}-why`} className="sr-only">
                    {reason}
                  </span>
                )}
              </button>
            </li>
          );
        })}
      </ul>
      {keyOnly.length > 0 && (
        <dl className="m-0 mt-2 grid grid-cols-[minmax(0,1fr)_auto] items-center gap-x-3 gap-y-1.5 border-t border-line px-2 pt-2.5 text-small">
          {keyOnly.map((k) => (
            <div key={k.label} className="contents">
              <dt className="truncate text-ink-2">{k.label}</dt>
              <dd className="m-0">
                <Keys combo={k.keys} />
              </dd>
            </div>
          ))}
        </dl>
      )}
      {s.actions.length === 0 && keyOnly.length === 0 && <p className="px-1 text-small text-ink-3">{t('session.controls.empty')}</p>}
      {(s.actions.length > 0 || keyOnly.length > 0) && <p className="mt-2 px-2 text-12 text-ink-3">{t('session.controls.keysHint')}</p>}
    </Pane>
  );
}
