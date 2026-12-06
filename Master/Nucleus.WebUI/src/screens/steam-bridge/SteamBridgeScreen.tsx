import { useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import { bridge, bridgeQueryKey, useBridgeQuery, type SteamBridgeGame } from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { useScreenChrome } from '@/shell/chrome';
import { Button, Dialog, Icon, Pane, Spinner, Switch, cn } from '@/ui';

export default function SteamBridgeScreen() {
  const t = useT();
  const run = useRun();
  const queryClient = useQueryClient();
  const { data, isLoading, isFetching, refetch } = useBridgeQuery('steamBridge.get', undefined);

  const [selectedGameId, setSelectedGameId] = useState<string | null>(null);
  const [busyToggle, setBusyToggle] = useState(false);
  const [busySync, setBusySync] = useState(false);
  const [warningOpen, setWarningOpen] = useState(false);

  const games = data?.games ?? [];
  const activeGameId = selectedGameId && games.some((g) => g.gameId === selectedGameId) ? selectedGameId : (games[0]?.gameId ?? null);

  const achievementsQuery = useBridgeQuery(
    'steamBridge.getAchievements',
    { gameId: activeGameId ?? '' },
    { enabled: Boolean(activeGameId) },
  );

  const toggleEnabled = async (on: boolean) => {
    setBusyToggle(true);
    try {
      const updated = await run(() => bridge.steamBridge.setEnabled({ enabled: on }));
      if (updated) {
        queryClient.setQueryData(bridgeQueryKey('steamBridge.get'), updated);
        if (on && updated.enabled) {
          setWarningOpen(true);
        }
      }
    } finally {
      setBusyToggle(false);
    }
  };

  const syncSelected = async () => {
    if (!activeGameId) return;
    setBusySync(true);
    try {
      const updated = await run(() => bridge.steamBridge.syncAchievements({ gameId: activeGameId }));
      if (updated) {
        queryClient.setQueryData(bridgeQueryKey('steamBridge.getAchievements', { gameId: activeGameId }), updated);
        void queryClient.invalidateQueries({ queryKey: bridgeQueryKey('steamBridge.get') });
      }
    } finally {
      setBusySync(false);
    }
  };

  const refreshAll = async () => {
    await refetch();
    if (activeGameId) {
      await achievementsQuery.refetch();
    }
  };

  useScreenChrome([{ label: t('shell.rail.steamBridge') }], {
    base: [
      { button: 'A', label: t('common.select') },
      { button: 'Y', label: t('steamBridge.refresh'), action: () => void refreshAll() },
    ],
  });

  const steamRunning = data?.steamRunning ?? false;
  const enabled = data?.enabled ?? false;
  const switchDisabled = busyToggle || (!enabled && !steamRunning);

  return (
    <div className="grid h-full min-h-0 grid-rows-[auto_minmax(0,1fr)] gap-gutter">
      <Pane className="px-6 py-5">
        <div className="flex flex-wrap items-start justify-between gap-4">
          <div className="min-w-0">
            <div className="flex items-center gap-2.5">
              <h1 className="type-h2 m-0">{t('steamBridge.title')}</h1>
              <span
                className={cn(
                  'inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-12 font-[650]',
                  steamRunning ? 'bg-ok/15 text-ok' : 'bg-warn/15 text-warn',
                )}
              >
                <Icon name={steamRunning ? 'check' : 'warning'} className="size-3.5" />
                {steamRunning ? t('steamBridge.steamOpen') : t('steamBridge.steamClosed')}
              </span>
            </div>
            <p className="mt-1.5 mb-0 text-14 text-ink-2">{t('steamBridge.subtitle')}</p>
          </div>

          <div className="flex items-center gap-3">
            <Button variant="quiet" size="sm" data-nav onClick={() => void refreshAll()} disabled={isFetching}>
              {isFetching ? <Spinner /> : <Icon name="refresh" />}
              {t('steamBridge.refresh')}
            </Button>
          </div>
        </div>

        <div className="mt-4 flex items-center justify-between gap-4 rounded-ctl border border-line bg-pane-2 px-4 py-3">
          <label htmlFor="steam-bridge-global-switch" className="min-w-0 cursor-pointer">
            <b className="block text-14 font-[650] text-ink">{t('steamBridge.toggleLabel')}</b>
            <span className="block text-13 text-ink-2">
              {steamRunning ? t('steamBridge.toggleDescription') : t('steamBridge.toggleSteamRequired')}
            </span>
          </label>
          <Switch
            id="steam-bridge-global-switch"
            checked={enabled}
            disabled={switchDisabled}
            onChange={(on) => void toggleEnabled(on)}
            aria-label={t('steamBridge.toggleLabel')}
          />
        </div>
      </Pane>

      <div className="grid min-h-0 grid-cols-[minmax(280px,360px)_minmax(0,1fr)] gap-gutter">
        <Pane className="flex min-h-0 flex-col overflow-hidden">
          <div className="flex items-baseline justify-between border-b border-line px-5 py-3.5">
            <h2 className="type-h3 m-0">{t('steamBridge.eligibleGames')}</h2>
            <span className="data text-13 text-ink-2">{games.length}</span>
          </div>

          {isLoading ? (
            <div className="grid flex-1 place-items-center text-13 text-ink-2">
              <span className="inline-flex items-center gap-2">
                <Spinner /> {t('common.loading')}
              </span>
            </div>
          ) : games.length === 0 ? (
            <div className="p-5 text-13 leading-[1.5] text-ink-2">{t('steamBridge.noEligibleGames')}</div>
          ) : (
            <ul className="m-0 flex-1 list-none overflow-y-auto p-2">
              {games.map((game) => (
                <EligibleGameRow
                  key={game.gameId}
                  game={game}
                  selected={game.gameId === activeGameId}
                  onSelect={() => setSelectedGameId(game.gameId)}
                />
              ))}
            </ul>
          )}
        </Pane>

        <Pane className="flex min-h-0 flex-col overflow-hidden">
          {!activeGameId ? (
            <div className="grid flex-1 place-items-center p-6 text-14 text-ink-2">{t('steamBridge.selectGamePrompt')}</div>
          ) : achievementsQuery.isLoading ? (
            <div className="grid flex-1 place-items-center text-13 text-ink-2">
              <span className="inline-flex items-center gap-2">
                <Spinner /> {t('common.loading')}
              </span>
            </div>
          ) : (
            <AchievementsDetail
              data={achievementsQuery.data}
              steamRunning={steamRunning}
              busySync={busySync}
              onSync={() => void syncSelected()}
            />
          )}
        </Pane>
      </div>

      <Dialog
        open={warningOpen}
        onClose={() => setWarningOpen(false)}
        title={t('steamBridge.warningTitle')}
        icon="warning"
        className="w-[min(480px,90vw)]"
      >
        <p className="m-0 text-14 leading-[1.5] text-ink-2">{t('steamBridge.warningBody')}</p>
        <div className="mt-4 flex justify-end">
          <Button variant="primary" data-nav data-autofocus onClick={() => setWarningOpen(false)}>
            {t('steamBridge.warningConfirm')}
          </Button>
        </div>
      </Dialog>
    </div>
  );
}

function EligibleGameRow({
  game,
  selected,
  onSelect,
}: {
  game: SteamBridgeGame;
  selected: boolean;
  onSelect: () => void;
}) {
  const t = useT();
  return (
    <li>
      <button
        type="button"
        data-nav
        onClick={onSelect}
        className={cn(
          'flex w-full cursor-pointer flex-col gap-1 rounded-ctl border-0 px-3 py-2.5 text-left transition-colors',
          selected ? 'bg-ink text-on-light' : 'bg-transparent text-ink hover:bg-pane-2',
        )}
      >
        <div className="flex items-center justify-between gap-2">
          <span className="min-w-0 truncate text-14 font-[650]">{game.gameName}</span>
          {game.achievementCount > 0 && (
            <span className={cn('data shrink-0 text-12', selected ? 'text-on-light/80' : 'text-ink-2')}>
              {game.unlockedCount}/{game.achievementCount}
            </span>
          )}
        </div>
        <div className="flex items-center justify-between gap-2 text-12">
          <span className={cn('data', selected ? 'text-on-light/75' : 'text-ink-3')}>AppID {game.steamAppId}</span>
          <span
            className={cn(
              'inline-flex items-center gap-1 font-[600]',
              selected
                ? 'text-on-light'
                : game.ownedInSteam
                  ? 'text-ok'
                  : 'text-warn',
            )}
          >
            <Icon name={game.ownedInSteam ? 'check' : 'warning'} className="size-3.5" />
            {game.ownedInSteam ? t('steamBridge.owned') : t('steamBridge.notOwned')}
          </span>
        </div>
      </button>
    </li>
  );
}

function AchievementsDetail({
  data,
  steamRunning,
  busySync,
  onSync,
}: {
  data:
    | {
        gameId: string;
        gameName: string;
        steamAppId: string;
        ownedInSteam: boolean;
        hasSchema: boolean;
        achievements: { id: string; name: string; unlocked: boolean }[];
      }
    | undefined;
  steamRunning: boolean;
  busySync: boolean;
  onSync: () => void;
}) {
  const t = useT();
  if (!data) return null;

  const unlockedCount = data.achievements.filter((a) => a.unlocked).length;

  return (
    <>
      <div className="flex flex-wrap items-center justify-between gap-3 border-b border-line px-5 py-3.5">
        <div className="min-w-0">
          <h2 className="type-h3 m-0 truncate">{data.gameName}</h2>
          <p className="mt-0.5 mb-0 text-12 text-ink-2">
            AppID {data.steamAppId}
            {data.achievements.length > 0 && ` | ${unlockedCount}/${data.achievements.length}`}
          </p>
        </div>

        <Button
          variant="quiet"
          size="sm"
          data-nav
          disabled={busySync || !steamRunning || !data.ownedInSteam}
          onClick={onSync}
        >
          {busySync ? <Spinner /> : <Icon name="refresh" />}
          {t('steamBridge.syncFromSteam')}
        </Button>
      </div>

      {!data.ownedInSteam && (
        <div className="mx-5 mt-4 flex items-start gap-2.5 rounded-ctl border border-warn/30 bg-warn/10 px-3.5 py-2.5 text-13 text-warn">
          <Icon name="warning" className="mt-0.5 size-4 shrink-0" />
          <span>{t('steamBridge.notOwnedWarning')}</span>
        </div>
      )}

      {data.achievements.length === 0 ? (
        <div className="grid flex-1 place-items-center p-6 text-center text-13 leading-[1.5] text-ink-2">
          {t('steamBridge.noAchievementsYet')}
        </div>
      ) : (
        <ul className="m-0 flex-1 list-none divide-y divide-line overflow-y-auto px-5 py-2">
          {data.achievements.map((ach) => (
            <li key={ach.id} tabIndex={0} data-nav className="flex items-center justify-between gap-4 rounded-ctl px-2 py-2.5">
              <span className="min-w-0 truncate text-14 font-medium text-ink">{ach.name}</span>
              <span
                className={cn(
                  'inline-flex shrink-0 items-center gap-1.5 rounded-full px-2.5 py-0.5 text-12 font-[650]',
                  ach.unlocked ? 'bg-ok/15 text-ok' : 'bg-pane-2 text-ink-3',
                )}
              >
                <Icon name={ach.unlocked ? 'check' : 'x'} className="size-3.5" />
                {ach.unlocked ? t('steamBridge.unlocked') : t('steamBridge.locked')}
              </span>
            </li>
          ))}
        </ul>
      )}
    </>
  );
}
