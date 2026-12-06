import { useCallback, useEffect, useRef, useState } from 'react';
import { useNavigate } from 'react-router';
import { bridge, type LanCheckResult, type LanSessionInfo } from '@/bridge';
import { useAddGame } from '@/features/add-game';
import { useI18n } from '@/i18n';
import { useLibrary } from '@/lib/library';
import { useScreenChrome } from '@/shell/chrome';
import { Button, Icon, Pane, Spinner, cn, useToast } from '@/ui';

export default function LanSessionScreen() {
  const { t } = useI18n();
  const navigate = useNavigate();
  const toast = useToast();
  const { data: library = [] } = useLibrary();
  const { pickExecutable, addGameAt } = useAddGame();
  const [sessions, setSessions] = useState<LanSessionInfo[]>([]);
  const [selected, setSelected] = useState<LanSessionInfo | null>(null);
  const selectedIdRef = useRef<string | null>(null);
  const [check, setCheck] = useState<LanCheckResult | null>(null);
  const [loading, setLoading] = useState(true);
  const [checking, setChecking] = useState(false);
  const [joining, setJoining] = useState(false);
  const [error, setError] = useState<string | null>(null);

  const runCheck = useCallback(async (session: LanSessionInfo) => {
    setChecking(true);
    setCheck(null);
    try {
      setCheck(await bridge.lanSession.check({ session }));
    } catch (reason) {
      toast(reason instanceof Error ? reason.message : t('lanSession.errors.check'), { icon: 'warning' });
    } finally {
      setChecking(false);
    }
  }, [t, toast]);

  const discover = useCallback(async () => {
    setLoading(true);
    setError(null);
    setCheck(null);
    try {
      const snapshot = await bridge.lanSession.discover();
      setSessions(snapshot.sessions);
      const nextSelected =
        snapshot.sessions.find((item) => item.sessionId === selectedIdRef.current) ?? snapshot.sessions[0] ?? null;
      selectedIdRef.current = nextSelected?.sessionId ?? null;
      setSelected(nextSelected);
      if (nextSelected) {
        void runCheck(nextSelected);
      }
    } catch (reason) {
      setError(reason instanceof Error ? reason.message : t('lanSession.errors.discovery'));
    } finally {
      setLoading(false);
    }
  }, [runCheck, t]);

  useEffect(() => {
    void bridge.lanSession.stopJoin();
    void discover();
  }, [discover]);

  useScreenChrome([{ label: t('shell.rail.lanSession') }], {
    base: [
      { button: 'A', label: t('common.select') },
      { button: 'Y', label: t('lanSession.refresh'), action: () => void discover() },
    ],
  });

  const select = async (session: LanSessionInfo) => {
    selectedIdRef.current = session.sessionId;
    setSelected(session);
    await runCheck(session);
  };

  const selectedInLibrary = Boolean(
    selected && library.some((g) => g.id.toLowerCase() === selected.gameId.toLowerCase()),
  );

  const handleContinue = async () => {
    if (!selected || joining) return;
    setJoining(true);
    try {
      if (!selectedInLibrary) {
        const exePath = await pickExecutable({ gameName: selected.gameName });
        if (!exePath) return;
        const added = await addGameAt(exePath, { handlerGameId: selected.gameId });
        if (!added) return;
      }
      await bridge.lanSession.startJoin({ session: selected });
      navigate(`/library/${encodeURIComponent(selected.gameId)}/setup`);
    } catch (reason) {
      toast(reason instanceof Error ? reason.message : t('lanSession.errors.check'), { icon: 'warning' });
    } finally {
      setJoining(false);
    }
  };

  return (
    <div className="grid content-start gap-gutter">
      <Pane as="header" className="flex flex-wrap items-end gap-6 px-8 pt-8 pb-7">
        <div className="grid gap-2">
          <h1 className="type-h1">{t('lanSession.title')}</h1>
          <p className="max-w-[72ch] whitespace-pre-line text-ink-2">{t('lanSession.intro')}</p>
          <p className="mt-1 flex max-w-[72ch] items-start gap-2 rounded-ctl border border-warn/30 bg-warn/8 px-3.5 py-2.5 text-13 leading-[1.45] text-ink-2">
            <Icon name="warning" className="mt-0.5 size-4 shrink-0 text-warn" />
            <span>{t('lanSession.firewallNotice')}</span>
          </p>
        </div>
        <Button className="ml-auto" variant="ghost" onClick={() => void discover()} disabled={loading} data-nav>
          {loading ? <Spinner /> : <Icon name="refresh" />}
          {t('lanSession.refresh')}
        </Button>
      </Pane>

      {error && <Pane role="alert" className="flex items-center gap-3 px-6 py-4 text-ink-2"><Icon name="warning" className="size-5 text-warn" /><span className="flex-1">{error}</span><Button size="sm" variant="ghost" onClick={() => void discover()} data-nav>{t('common.retry')}</Button></Pane>}

      <div className="grid gap-gutter lg:grid-cols-[minmax(0,1fr)_minmax(300px,420px)]">
        <Pane as="section" aria-labelledby="lan-sessions-title" className="px-6 pt-6 pb-4">
          <div className="mb-3 flex items-baseline gap-3"><h2 id="lan-sessions-title" className="type-h3">{t('lanSession.available')}</h2><span className="data text-15 text-ink-3">{sessions.length}</span></div>
          {loading && sessions.length === 0 ? <div className="flex items-center gap-2.5 py-8 text-ink-2" role="status"><Spinner /> {t('common.loading')}</div> : sessions.length === 0 ? <p className="py-8 text-ink-2">{t('lanSession.empty')}</p> : (
            <ul className="m-0 grid list-none gap-2 p-0">
              {sessions.map((session) => <li key={session.sessionId}><button type="button" data-nav onClick={() => void select(session)} className={cn('grid w-full grid-cols-[auto_minmax(0,1fr)_auto] items-center gap-3 rounded-ctl border-0 px-4 py-3 text-left', selected?.sessionId === session.sessionId ? 'bg-ink text-on-light' : 'bg-pane-2 text-ink hover:bg-pane-3')}><Icon name="monitor" className="size-5" /><span className="min-w-0"><strong className="block truncate text-14">{session.machineName}</strong><span className="block truncate text-12 opacity-75">{session.ipAddress} · {session.gameName}</span></span><Icon name="chev-r" className="size-4 opacity-70" /></button></li>)}
            </ul>
          )}
        </Pane>
        <CheckPanel
          session={selected}
          result={check}
          inLibrary={selectedInLibrary}
          checking={checking}
          joining={joining}
          onContinue={() => void handleContinue()}
        />
      </div>
    </div>
  );
}

function CheckPanel({
  session,
  result,
  inLibrary,
  checking,
  joining,
  onContinue,
}: {
  session: LanSessionInfo | null;
  result: LanCheckResult | null;
  inLibrary: boolean;
  checking: boolean;
  joining: boolean;
  onContinue: () => void;
}) {
  const { t } = useI18n();
  const playerCount = session?.playerNicknames?.length ?? 0;
  return <Pane as="section" aria-labelledby="lan-check-title" className="px-6 pt-6 pb-5"><h2 id="lan-check-title" className="type-h3">{t('lanSession.check.title')}</h2>{!session ? <p className="mt-3 text-ink-2">{t('lanSession.check.select')}</p> : <div className="mt-4 grid gap-3"><div className="rounded-ctl bg-pane-2 px-4 py-3 text-13 text-ink-2"><div className="font-semibold text-ink">{session.gameName}</div><div>{t('lanSession.check.playersCount', { count: playerCount })}</div></div>{checking && <div className="flex items-center gap-2 text-ink-2"><Spinner /> {t('lanSession.check.running')}</div>}{result && <CheckResult result={result} inLibrary={inLibrary} />}{result?.canContinue && <Button variant="primary" onClick={onContinue} disabled={joining} data-nav>{joining && <Spinner />}{t('lanSession.check.continue')}</Button>}</div>}</Pane>;
}

function CheckResult({ result, inLibrary }: { result: LanCheckResult; inLibrary: boolean }) {
  const { t } = useI18n();
  return (
    <div className="grid gap-2 text-13" role="status">
      <CheckLine
        ok={result.handlerInstalled}
        text={result.handlerInstalled ? t('lanSession.check.handlerInstalled') : t('lanSession.check.handlerMissing')}
        blocking={!result.handlerInstalled}
      />
      {result.handlerInstalled && !inLibrary && <CheckLine ok={false} text={t('lanSession.check.notInLibrary')} warning />}
      {result.handlerInstalled && result.handlerVersionMatch === false && (
        <CheckLine ok={false} text={t('lanSession.check.handlerMismatch')} warning />
      )}
      {!result.nucleusVersionMatch && <CheckLine ok={false} text={t('lanSession.check.nucleusMismatch')} warning />}
    </div>
  );
}

function CheckLine({ ok, text, warning = false, blocking = false }: { ok: boolean; text: string; warning?: boolean; blocking?: boolean }) {
  return <div className={cn('flex items-center gap-2', blocking ? 'text-danger' : warning ? 'text-warn' : ok ? 'text-ok' : 'text-ink-2')}><Icon name={ok ? 'check' : warning ? 'warning' : 'x'} className="size-4" />{text}</div>;
}
