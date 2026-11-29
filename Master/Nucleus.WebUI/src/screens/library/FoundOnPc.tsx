import { useEffect, useMemo, useRef, useState, type RefObject } from 'react';
import { bridge, useBridgeQuery, type GameSummary, type InstallResult } from '@/bridge';
import { useAddGame } from '@/features/add-game';
import type { ContextReport } from '@/features/add-game-dialogs';
import { folderName, useAddGameFolder } from '@/features/game-folders';
import { useAllHandlers } from '@/hub';
import { useI18n, type MessageKey } from '@/i18n';
import { igdbImage } from '@/lib/art';
import { errorMessage, isCancelled } from '@/lib/bridge-ui';
import { downloadProgress, installHandler, useActiveDownload } from '@/lib/downloads';
import { useInstalledHandlers } from '@/lib/library';
import { useAppInfo } from '@/lib/live';
import { Button, Checkbox, Dialog, Icon, InputSupport, Pane, Spinner, cn, useToast, type IconName } from '@/ui';
import { STORE_NAMES, matchExecutablesToCatalog, matchInstalledGames, matchLocalHandlers, type FoundCandidate } from './found-matching';

type Step = 'waiting' | 'installing' | 'searching' | 'picking' | 'adding' | 'added' | 'installed' | 'failed';

const STEP_TEXT: Record<Step, MessageKey> = {
  waiting: 'library.found.steps.waiting',
  installing: 'library.found.steps.installing',
  searching: 'library.found.steps.searching',
  picking: 'library.found.steps.picking',
  adding: 'library.found.steps.adding',
  added: 'library.found.steps.added',
  installed: 'library.found.steps.installed',
  failed: 'library.found.steps.failed',
};

/** Up to this many found games are selected by default. */
const DEFAULT_ALL = 5;

/** Whether a scrolling list has more below: its bottom edge then fades out. */
function useOverflowFade(ref: RefObject<HTMLElement | null>, contentKey: unknown): boolean {
  const [fade, setFade] = useState(false);
  useEffect(() => {
    const el = ref.current;
    if (!el) return;
    const update = () => setFade(el.scrollHeight - el.clientHeight - el.scrollTop > 2);
    update();
    el.addEventListener('scroll', update, { passive: true });
    const ro = new ResizeObserver(update);
    ro.observe(el);
    return () => {
      el.removeEventListener('scroll', update);
      ro.disconnect();
    };
  }, [ref, contentKey]);
  return fade;
}

const STEP_ICON: Partial<Record<Step, IconName>> = { added: 'check', installed: 'info', failed: 'warning', waiting: 'clock' };

/**
 * "Found on this PC": Steam and Epic games that have a ready-made handler on the Hub. Adding one installs its handler,
 * finds its executable in the install folder (or asks), then adds it to the library.
 */
export function FoundOnPc({ library, onAdded }: { library: readonly GameSummary[]; onAdded: (gameId: string) => void }) {
  const scan = useBridgeQuery('library.scanInstalledGames', undefined, { staleTime: Infinity, gcTime: Infinity });
  const folderScan = useBridgeQuery('library.scanFolderExecutables', {}, { staleTime: Infinity, gcTime: Infinity, timeoutMs: 120_000 });
  const { data: hub = [], isPending: hubPending } = useAllHandlers();
  const { data: installedHandlers = [] } = useInstalledHandlers();
  const { data: info } = useAppInfo();
  const { pickExecutable, addGameAt } = useAddGame();
  const addFolder = useAddGameFolder();
  const toast = useToast();
  const { t, format } = useI18n();
  // Explicit choices; until the user picks, a short list is all selected and a long one none (each add installs a handler).
  const [choice, setChoice] = useState<ReadonlySet<string> | null>(null);
  const [batch, setBatch] = useState<FoundCandidate[] | null>(null);
  const [steps, setSteps] = useState<Record<string, { step: Step; detail?: string }>>({});
  const [running, setRunning] = useState(false);
  const [dependencyFailures, setDependencyFailures] = useState<Array<{ name: string; missing: string[]; excluded: string[] }> | null>(null);
  const clearTimer = useRef<number | undefined>(undefined);

  const combineFound = (installed: typeof scan.data, folderExes: typeof folderScan.data): FoundCandidate[] => {
    const localMatches = matchLocalHandlers(installed ?? [], folderExes ?? [], installedHandlers, hub, library, folderName);
    const seenHandlers = new Set(localMatches.flatMap((m) => (m.handler?.id ? [m.handler.id] : [])));
    const seenExes = new Set(localMatches.map((m) => m.executablePath.toLowerCase()));

    const storeMatches = matchInstalledGames(installed ?? [], hub, library, installedHandlers).filter(
      (m) => (!m.handler || !seenHandlers.has(m.handler.id)) && !seenExes.has(m.executablePath.toLowerCase()),
    );
    for (const m of storeMatches) {
      if (m.handler) seenHandlers.add(m.handler.id);
      seenExes.add(m.executablePath.toLowerCase());
    }

    const folderMatches = matchExecutablesToCatalog(folderExes ?? [], hub, library, installedHandlers)
      .filter((m) => !seenHandlers.has(m.handler.id) && !seenExes.has(m.executable.executablePath.toLowerCase()))
      .map(
        (m): FoundCandidate => ({
          key: m.key,
          displayName: m.handler.gameName,
          sourceLabel: folderName(m.executable.installFolder),
          handler: m.handler,
          executablePath: m.executable.executablePath,
        }),
      );
    return [...localMatches, ...storeMatches, ...folderMatches].sort((a, b) =>
      (a.game?.name ?? a.displayName ?? a.handler?.gameName ?? '').localeCompare(b.game?.name ?? b.displayName ?? b.handler?.gameName ?? '', 'en'),
    );
  };

  const found = useMemo(() => combineFound(scan.data, folderScan.data), [scan.data, folderScan.data, hub, library, installedHandlers]);
  const shown = batch ?? found;
  const isChecked = (key: string) => (choice ? choice.has(key) : found.length <= DEFAULT_ALL);
  const selected = found.filter((f) => isChecked(f.key));
  const setChecked = (key: string, on: boolean) => {
    const next = new Set(found.filter((f) => isChecked(f.key)).map((f) => f.key));
    if (on) next.add(key);
    else next.delete(key);
    setChoice(next);
  };
  const list = useRef<HTMLUListElement>(null);
  const fade = useOverflowFade(list, shown.length);
  const offline = info ? !info.hubOnline : false;
  const stores = [...new Set((scan.data ?? []).map((g) => STORE_NAMES[g.store]))].filter(Boolean);
  const sources = format.list(stores);

  const setStep = (key: string, step: Step, detail?: string) => setSteps((s) => ({ ...s, [key]: { step, detail } }));

  /** Installs the handler of one found game (if not already installed locally), then adds the game. Returns the added game id. */
  const addOne = async (
    f: FoundCandidate,
    onContextMismatch: (gameName: string, report: ContextReport) => void,
  ): Promise<string | null> => {
    let targetGameId = f.installedGameId;
    let executableNames: string[] = [];
    let suggestedName = f.displayName ?? f.handler?.gameName ?? '';

    if (!targetGameId) {
      if (!f.handler) return null;
      setStep(f.key, 'installing');
      let result: InstallResult;
      try {
        result = await installHandler(f.handler.id, {
          name: f.handler.gameName,
          coverUrl: igdbImage(f.handler.coverImageId, 'cover_big_2x'),
          version: f.handler.version,
        });
      } catch (error) {
        setStep(f.key, 'failed', isCancelled(error) ? t('library.found.steps.cancelled') : errorMessage(error));
        return null;
      }
      if (result.inLibrary) {
        setStep(f.key, 'added');
        return result.gameId;
      }
      targetGameId = result.gameId;
      executableNames = result.executableNames.length ? result.executableNames : result.executableName ? [result.executableName] : [];
      suggestedName = result.gameName;
    }

    let path: string | null = f.executablePath || null;
    if (!path && f.game) {
      setStep(f.key, 'searching');
      for (const executableName of executableNames) {
        path = await bridge.library
          .findExecutable({ folder: f.game.installFolder, executableName }, { timeoutMs: 120_000 })
          .catch(() => null);
        if (path) break;
      }
      if (!path) {
        setStep(f.key, 'picking');
        path = await pickExecutable({ gameName: suggestedName, executableNames, initialDirectory: f.game.installFolder });
      }
    }
    if (!path) {
      setStep(f.key, 'installed', t('library.found.steps.addLater'));
      return null;
    }
    setStep(f.key, 'adding');
    let contextRejected = false;
    const game = await addGameAt(path, {
      handlerGameId: targetGameId,
      quiet: true,
      onContextMismatch: (report) => {
        contextRejected = true;
        onContextMismatch(suggestedName, report);
      },
    });
    setStep(
      f.key,
      game ? 'added' : 'failed',
      game ? undefined : contextRejected ? t('library.found.steps.needsDependencies') : t('library.found.steps.addFailed'),
    );
    return game?.id ?? null;
  };

  const add = async () => {
    const list = selected;
    if (!list.length || running) return;
    window.clearTimeout(clearTimer.current);
    setBatch(list);
    setSteps(Object.fromEntries(list.map((f) => [f.key, { step: 'waiting' as Step }])));
    setRunning(true);
    const added: string[] = [];
    const depFailures: Array<{ name: string; missing: string[]; excluded: string[] }> = [];
    for (const f of list) {
      const id = await addOne(f, (name, report) => {
        const missing = [...new Set(report.data.handlers.flatMap((h) => h.missing))];
        const excluded = [...new Set(report.data.handlers.flatMap((h) => h.excluded))];
        depFailures.push({ name, missing, excluded });
      });
      if (id) added.push(id);
    }
    setRunning(false);
    if (depFailures.length) {
      setDependencyFailures(depFailures);
    }
    if (added.length) {
      toast(t('library.found.toasts.added', { count: added.length }));
      onAdded(added[0]!);
    } else if (!depFailures.length) {
      toast(t('library.found.toasts.noneAdded'), { icon: 'info' });
    }
    // Keep the outcome on screen for a moment, then go back to what is left to add.
    clearTimer.current = window.setTimeout(() => {
      setBatch(null);
      setSteps({});
    }, 6000);
  };

  const rescan = async () => {
    const [result, folderResult] = await Promise.all([scan.refetch(), folderScan.refetch()]);
    if (result.data && !result.isError) {
      const count = combineFound(result.data, folderResult.data).length;
      toast(count ? t('library.found.toasts.found', { count }) : t('library.found.toasts.nothingNew'), { icon: count ? 'check' : 'info' });
    }
  };

  const handleAddFolder = async () => {
    const folders = await addFolder();
    if (!folders) return;
    const [result, folderResult] = await Promise.all([scan.refetch(), folderScan.refetch()]);
    if (result.data && !result.isError) {
      const count = combineFound(result.data, folderResult.data).length;
      if (count) toast(t('library.found.toasts.found', { count }), { icon: 'check' });
      else if (folderResult.isError) toast(errorMessage(folderResult.error), { icon: 'warning' });
    }
  };

  const scanning = scan.isFetching || folderScan.isFetching;
  const matching = hubPending && hub.length === 0;

  return (
    <Pane as="section" aria-labelledby="found-title" className="relative min-h-[300px]">
      <div className="absolute inset-0 flex flex-col px-5 pt-[22px] pb-5">
        <div className="mb-1.5 flex items-center gap-3">
          <h2 id="found-title" className="type-h3 shrink-0">
            {t('library.found.title')}
          </h2>
          {!batch && (
            <button
              type="button"
              disabled={running}
              onClick={() => void handleAddFolder()}
              className="ml-auto inline-flex shrink-0 items-center gap-1.5 rounded border-0 bg-transparent p-0 text-13 font-semibold whitespace-nowrap text-ink-3 hover:text-ink disabled:opacity-50"
            >
              <Icon name="folder" className="size-3.5" />
              {t('library.found.addFolder')}
            </button>
          )}
        </div>

        {scan.isPending || matching ? (
          <p className="mb-4 flex items-center gap-2 text-small text-ink-3" role="status">
            <Spinner /> {scan.isPending ? t('library.found.readingLibraries') : t('library.found.matching')}
          </p>
        ) : scan.isError ? (
          <div className="my-auto grid justify-items-start gap-3 py-4">
            <p className="text-small text-ink-2">
              <b className="mb-1 block text-16 text-ink">{t('library.found.readError')}</b>
              {errorMessage(scan.error)}
            </p>
            <Button variant="ghost" data-nav data-hints="found-scan" onClick={() => void rescan()}>
              <Icon name="refresh" />
              {t('common.tryAgain')}
            </Button>
          </div>
        ) : shown.length ? (
          <>
            <p className="mb-3 text-small leading-[1.45] text-ink-3" aria-live="polite">
              {batch
                ? running
                  ? t('library.found.running')
                  : t('library.found.finished')
                : stores.length
                  ? t('library.found.scannedStores', { count: stores.length, stores: sources, ago: format.ago(scan.dataUpdatedAt) })
                  : t('library.found.scanned', { ago: format.ago(scan.dataUpdatedAt) })}
            </p>
            {!batch && found.length > 1 && (
              <label className="mb-1 -mx-1.5 grid cursor-pointer grid-cols-[22px_minmax(0,1fr)] items-center gap-3 rounded-[10px] py-1 pr-2 pl-3 text-13 font-semibold text-ink-3 hover:bg-pane-2 hover:text-ink">
                <Checkbox
                  checked={selected.length === found.length}
                  onChange={() => setChoice(selected.length === found.length ? new Set() : new Set(found.map((f) => f.key)))}
                  data-nav
                  aria-label={selected.length === found.length ? t('library.found.selectNone') : t('library.found.selectAll')}
                />
                <span>{selected.length === found.length ? t('library.found.selectNone') : t('library.found.selectAll')}</span>
              </label>
            )}
            <ul
              ref={list}
              className={cn(
                'scroll-quiet -mx-1.5 m-0 mb-3 grid min-h-0 flex-1 list-none content-start gap-1 overflow-y-auto p-0 px-1.5',
                fade && '[mask-image:linear-gradient(to_bottom,black_calc(100%-28px),transparent)]',
              )}
            >
              {shown.map((f) => (
                <FoundItem
                  key={f.key}
                  found={f}
                  checked={isChecked(f.key)}
                  progress={batch ? (steps[f.key] ?? { step: 'waiting' }) : undefined}
                  onChange={(on) => setChecked(f.key, on)}
                />
              ))}
            </ul>
            {offline && !batch && (
              <p className="mb-3 flex items-start gap-2 text-13 leading-[1.4] text-ink-2">
                <Icon name="offline" className="mt-px size-4 shrink-0 text-warn" />
                {t('library.found.offline')}
              </p>
            )}
            <div className="mt-auto flex gap-2">
              {batch && !running ? (
                <Button
                  className="flex-1"
                  data-nav
                  data-hints="found"
                  onClick={() => {
                    window.clearTimeout(clearTimer.current);
                    setBatch(null);
                    setSteps({});
                  }}
                >
                  <Icon name="check" />
                  {t('common.done')}
                </Button>
              ) : (
                <Button
                  className="flex-1"
                  data-nav
                  data-hints="found"
                  disabled={!selected.length || running || (offline && selected.some((f) => !f.installedGameId))}
                  onClick={() => void add()}
                >
                  {running ? <Spinner /> : <Icon name="plus" />}
                  <span>
                    {running
                      ? t('library.found.addingGames')
                      : selected.length
                        ? t('library.found.addCount', { count: selected.length })
                        : t('library.found.selectToAdd')}
                  </span>
                </Button>
              )}
              <Button
                variant="ghost"
                size="icon"
                className="size-11 min-h-11"
                aria-label={t('library.found.scanAgain')}
                title={t('library.found.scanAgain')}
                data-nav
                data-hints="found-scan"
                disabled={scanning || running}
                onClick={() => void rescan()}
              >
                {scanning ? <Spinner /> : <Icon name="refresh" />}
              </Button>
            </div>
          </>
        ) : (
          <>
            <p className="my-auto py-6 text-small text-ink-2" aria-live="polite">
              <b className="mb-1 block text-16 text-ink">{t('library.found.emptyTitle')}</b>
              {(scan.data?.length ?? 0) > 0
                ? stores.length
                  ? t('library.found.noneNew', { count: scan.data?.length ?? 0, stores: sources })
                  : t('library.found.noneNewAnyStore', { count: scan.data?.length ?? 0 })
                : t('library.found.noGames')}
            </p>
            <Button variant="ghost" data-nav data-hints="found-scan" disabled={scanning} onClick={() => void rescan()} className="self-start">
              {scanning ? <Spinner /> : <Icon name="refresh" />}
              {t('library.found.scanAgain')}
            </Button>
          </>
        )}
      </div>
      <Dialog
        open={dependencyFailures !== null}
        onClose={() => setDependencyFailures(null)}
        title={t('library.found.dependenciesDialog.title')}
        icon="warning"
        className="w-[min(560px,92vw)]"
      >
        {dependencyFailures && (
          <div className="grid gap-4">
            <p className="text-small leading-[1.5] text-ink-2">
              {t('library.found.dependenciesDialog.message', { count: dependencyFailures.length })}
            </p>
            <ul className="m-0 grid max-h-[280px] list-none gap-2 overflow-y-auto p-0">
              {dependencyFailures.map((item) => (
                <li key={item.name} className="grid gap-1.5 rounded-ctl bg-pane-2 px-4 py-3">
                  <b className="text-15 font-[650] text-ink">{item.name}</b>
                  {item.missing.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1.5 text-12 text-ink-3">
                      <span>{t('library.found.dependenciesDialog.missing')}</span>
                      {item.missing.map((m) => (
                        <code key={m} className="rounded bg-pane-3 px-1.5 py-0.5 text-12 text-ink">
                          {m}
                        </code>
                      ))}
                    </div>
                  )}
                  {item.excluded.length > 0 && (
                    <div className="flex flex-wrap items-center gap-1.5 text-12 text-ink-3">
                      <span>{t('library.found.dependenciesDialog.excluded')}</span>
                      {item.excluded.map((ex) => (
                        <code key={ex} className="rounded bg-pane-3 px-1.5 py-0.5 text-12 text-warn">
                          {ex}
                        </code>
                      ))}
                    </div>
                  )}
                </li>
              ))}
            </ul>
            <p className="text-13 text-ink-3">{t('library.found.dependenciesDialog.hint')}</p>
            <div className="flex justify-end">
              <Button onClick={() => setDependencyFailures(null)} data-nav data-autofocus>
                {t('common.ok')}
              </Button>
            </div>
          </div>
        )}
      </Dialog>
    </Pane>
  );
}

function FoundItem({
  found: f,
  checked,
  progress,
  onChange,
}: {
  found: FoundCandidate;
  checked: boolean;
  progress?: { step: Step; detail?: string };
  onChange: (on: boolean) => void;
}) {
  const { t, format } = useI18n();
  const [imgOk, setImgOk] = useState(true);
  const download = useActiveDownload({ handlerId: progress?.step === 'installing' && f.handler ? f.handler.id : undefined });
  const displayName = f.game?.name ?? f.displayName ?? f.handler?.gameName ?? '';
  const source = f.game ? STORE_NAMES[f.game.store] : t('library.found.item.localSource');
  const art = igdbImage(f.handler?.coverImageId, 'screenshot_med');
  const inputFlags = f.inputs ?? f.handler?.inputs;
  const maxPlayers = f.maxPlayers ?? f.handler?.maxPlayers;
  const players = maxPlayers ? t('library.found.item.upToPlayers', { count: maxPlayers }) : t('library.found.item.playersUnknown');
  const step = progress?.step;
  const busy = step === 'installing' || step === 'searching' || step === 'picking' || step === 'adding';
  const thumb =
    art && imgOk ? (
      <img src={art} alt="" loading="lazy" onError={() => setImgOk(false)} className="h-[41px] w-[88px] rounded-[5px] bg-pane-2 object-cover" />
    ) : (
      <span className="grid h-[41px] w-[88px] place-items-center rounded-[5px] bg-pane-2 px-1 text-center text-10 leading-tight font-semibold text-ink-3">
        {t('ui.cover.notVerified')}
      </span>
    );
  const text = (
    <span className="min-w-0">
      <b className="block truncate text-small leading-tight font-[650]">{displayName}</b>
      {progress ? (
        <span
          className={cn(
            'data flex items-center gap-1.5 truncate text-13',
            step === 'failed' ? 'text-danger' : step === 'installed' || step === 'picking' ? 'text-warn' : step === 'added' ? 'text-ok' : 'text-ink-3',
          )}
          title={progress.detail}
        >
          {progress.detail && step === 'failed'
            ? progress.detail
            : step === 'installing' && download
              ? t('library.found.steps.installingProgress', { percent: format.percent(downloadProgress(download)) })
              : t(STEP_TEXT[progress.step])}
        </span>
      ) : (
        <span className="data flex items-center gap-2 truncate text-13 text-ink-3">
          <span className="truncate">
            {t(f.handler?.verified ? 'library.found.item.metaVerified' : 'library.found.item.meta', { store: source, players })}
          </span>
          {inputFlags && <InputSupport flags={inputFlags} size="sm" className="shrink-0" />}
        </span>
      )}
    </span>
  );

  if (progress) {
    return (
      <li className="grid grid-cols-[22px_88px_minmax(0,1fr)] items-center gap-3 rounded-[10px] py-1.5 pr-2 pl-1.5">
        <span className="grid size-5 place-items-center">
          {busy ? <Spinner /> : <Icon name={STEP_ICON[progress.step] ?? 'check'} className={cn('size-4', step === 'added' ? 'text-ok' : 'text-ink-3')} />}
        </span>
        {thumb}
        {text}
      </li>
    );
  }
  return (
    <li>
      <label className="grid cursor-pointer grid-cols-[22px_88px_minmax(0,1fr)] items-center gap-3 rounded-[10px] py-1.5 pr-2 pl-1.5 hover:bg-pane-2">
        <Checkbox checked={checked} onChange={(e) => onChange(e.target.checked)} data-nav data-hints="found-item" aria-label={t('library.found.item.addLabel', { game: displayName })} />
        {thumb}
        {text}
      </label>
    </li>
  );
}
