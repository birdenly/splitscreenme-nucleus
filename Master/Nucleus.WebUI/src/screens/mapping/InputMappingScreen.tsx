import { useEffect, useMemo, useRef, useState } from 'react';
import { useQueryClient } from '@tanstack/react-query';
import {
  bridge,
  bridgeQueryKey,
  useBridgeQuery,
  type GameInputMappingDto,
  type InputMappingGameEntry,
} from '@/bridge';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { useScreenChrome } from '@/shell/chrome';
import { Button, cn, Icon, Pane, Select, Spinner, Switch, useToast } from '@/ui';

type ButtonFieldKey =
  | 'buttonA'
  | 'buttonB'
  | 'buttonX'
  | 'buttonY'
  | 'buttonRS'
  | 'buttonLS'
  | 'stickUp'
  | 'stickDown'
  | 'stickLeft'
  | 'stickRight'
  | 'stickL'
  | 'stickR'
  | 'dpadUp'
  | 'dpadDown'
  | 'dpadLeft'
  | 'dpadRight'
  | 'buttonStart'
  | 'buttonOption';

const VK_NAMES: Record<number, string> = {
  0: '-',
  8: 'Backspace',
  9: 'Tab',
  13: 'Enter',
  16: 'Shift',
  17: 'Ctrl',
  18: 'Alt',
  20: 'CapsLock',
  27: 'Esc',
  32: 'Space',
  33: 'PageUp',
  34: 'PageDown',
  35: 'End',
  36: 'Home',
  37: 'Left',
  38: 'Up',
  39: 'Right',
  40: 'Down',
  45: 'Insert',
  46: 'Delete',
  96: 'Num 0',
  97: 'Num 1',
  98: 'Num 2',
  99: 'Num 3',
  100: 'Num 4',
  101: 'Num 5',
  102: 'Num 6',
  103: 'Num 7',
  104: 'Num 8',
  105: 'Num 9',
  106: 'Num *',
  107: 'Num +',
  109: 'Num -',
  110: 'Num .',
  111: 'Num /',
  186: ';',
  187: '=',
  188: ',',
  189: '-',
  190: '.',
  191: '/',
  192: '`',
  219: '[',
  220: '\\',
  221: ']',
  222: "'",
};

function vkLabel(vk: number): string {
  if (!vk) return 'Unbound';
  if (VK_NAMES[vk]) return VK_NAMES[vk];
  if (vk >= 48 && vk <= 57) return String.fromCharCode(vk);
  if (vk >= 65 && vk <= 90) return String.fromCharCode(vk);
  if (vk >= 112 && vk <= 123) return `F${vk - 111}`;
  return `VK 0x${vk.toString(16).toUpperCase()}`;
}

interface BindingSpec {
  key: ButtonFieldKey;
  label: string;
}

const FACE_AND_SHOULDERS: BindingSpec[] = [
  { key: 'buttonA', label: 'A' },
  { key: 'buttonB', label: 'B' },
  { key: 'buttonX', label: 'X' },
  { key: 'buttonY', label: 'Y' },
  { key: 'buttonLS', label: 'LB (Left Shoulder)' },
  { key: 'buttonRS', label: 'RB (Right Shoulder)' },
];

const STICK_BINDINGS: BindingSpec[] = [
  { key: 'stickUp', label: 'Stick Up' },
  { key: 'stickDown', label: 'Stick Down' },
  { key: 'stickLeft', label: 'Stick Left' },
  { key: 'stickRight', label: 'Stick Right' },
  { key: 'stickL', label: 'LS Click' },
  { key: 'stickR', label: 'RS Click' },
];

const DPAD_AND_SYSTEM: BindingSpec[] = [
  { key: 'dpadUp', label: 'D-Pad Up' },
  { key: 'dpadDown', label: 'D-Pad Down' },
  { key: 'dpadLeft', label: 'D-Pad Left' },
  { key: 'dpadRight', label: 'D-Pad Right' },
  { key: 'buttonStart', label: 'Start' },
  { key: 'buttonOption', label: 'Back / Option' },
];

export default function InputMappingScreen() {
  const t = useT();
  const run = useRun();
  const toast = useToast();
  const queryClient = useQueryClient();
  const { data, isPending } = useBridgeQuery('settings.listInputMappings', undefined);

  const [selectedId, setSelectedId] = useState<string>('');
  const [search, setSearch] = useState('');
  const [draft, setDraft] = useState<GameInputMappingDto | null>(null);
  const [capturing, setCapturing] = useState<ButtonFieldKey | null>(null);
  const [showAdvanced, setShowAdvanced] = useState(false);
  const [saving, setSaving] = useState(false);
  const fileInputRef = useRef<HTMLInputElement>(null);

  useScreenChrome([{ label: t('shell.rail.inputMapping') }], {
    base: [{ button: 'A', label: t('common.select') }],
  });

  const games = data?.games ?? [];
  const filteredGames = useMemo(() => {
    const q = search.trim().toLowerCase();
    if (!q) return games;
    return games.filter(
      (g) => g.gameName.toLowerCase().includes(q) || g.gameId.toLowerCase().includes(q),
    );
  }, [games, search]);

  const selectedEntry: InputMappingGameEntry | undefined = useMemo(() => {
    if (!games.length) return undefined;
    return games.find((g) => g.gameId === selectedId) ?? filteredGames[0] ?? games[0];
  }, [games, filteredGames, selectedId]);

  useEffect(() => {
    if (selectedEntry) {
      setSelectedId(selectedEntry.gameId);
      setDraft({ ...selectedEntry.mapping });
      setCapturing(null);
    }
  }, [selectedEntry?.gameId, selectedEntry?.mapping]);

  useEffect(() => {
    if (!capturing) return;
    const onKeyDown = (e: KeyboardEvent) => {
      e.preventDefault();
      e.stopPropagation();
      const vk = e.keyCode || e.which;
      if (vk === 27 && e.shiftKey) {
        setCapturing(null);
        return;
      }
      if (vk > 0 && vk <= 255) {
        setDraft((prev) => (prev ? { ...prev, [capturing]: vk } : prev));
        setCapturing(null);
      }
    };
    window.addEventListener('keydown', onKeyDown, true);
    return () => window.removeEventListener('keydown', onKeyDown, true);
  }, [capturing]);

  const invalidate = () => {
    void queryClient.invalidateQueries({ queryKey: bridgeQueryKey('settings.listInputMappings') });
  };

  const handleSave = async () => {
    if (!draft) return;
    setSaving(true);
    const res = await run(() => bridge.settings.saveInputMapping(draft));
    setSaving(false);
    if (res) {
      setDraft({ ...res.mapping });
      invalidate();
      toast(t('settings.inputMapping.saved'), { icon: 'check' });
    }
  };

  const handleReset = async () => {
    if (!selectedEntry) return;
    setSaving(true);
    const res = await run(() => bridge.settings.deleteInputMapping({ gameId: selectedEntry.gameId }));
    setSaving(false);
    if (res) {
      setDraft({ ...res });
      invalidate();
      toast(t('settings.inputMapping.resetDone'), { icon: 'check' });
    }
  };

  const handleExport = async () => {
    if (!selectedEntry) return;
    const res = await run(() => bridge.settings.exportInputMapping({ gameId: selectedEntry.gameId }));
    if (!res) return;
    const blob = new Blob([res.json], { type: 'application/json' });
    const url = URL.createObjectURL(blob);
    const a = document.createElement('a');
    a.href = url;
    a.download = res.fileName || `${selectedEntry.gameId}.json`;
    a.click();
    URL.revokeObjectURL(url);
    toast(t('settings.inputMapping.exported', { file: res.fileName }), { icon: 'check' });
  };

  const handleImportFile = async (file: File) => {
    if (!selectedEntry) return;
    const json = await file.text();
    const res = await run(() =>
      bridge.settings.importInputMapping({ gameId: selectedEntry.gameId, json }),
    );
    if (res) {
      setDraft({ ...res.mapping });
      invalidate();
      toast(t('settings.inputMapping.imported'), { icon: 'check' });
    }
  };

  return (
    <div className="grid content-start gap-gutter">
      <Pane as="header" className="flex flex-wrap items-end gap-6 px-8 pt-8 pb-7">
        <div className="grid gap-2">
          <h1 className="type-h1">{t('settings.inputMapping.title')}</h1>
          <p className="max-w-[78ch] whitespace-pre-line text-ink-2">
            {t('settings.inputMapping.whenUsed')}
          </p>
        </div>
        {data?.mappingsFolder && (
          <Button
            className="ml-auto"
            variant="ghost"
            data-nav
            onClick={() => void run(() => bridge.app.openPath({ path: data.mappingsFolder }))}
          >
            <Icon name="folder" />
            {t('settings.inputMapping.openFolder')}
          </Button>
        )}
      </Pane>

      {isPending ? (
        <Pane className="flex items-center gap-2.5 px-8 py-10 text-ink-2">
          <Spinner /> {t('settings.loading')}
        </Pane>
      ) : games.length === 0 ? (
        <Pane className="px-8 py-10 text-ink-2">{t('settings.inputMapping.noGames')}</Pane>
      ) : (
        <div className="grid items-start gap-gutter lg:grid-cols-[minmax(250px,310px)_minmax(0,1fr)]">
          {/* Left pane: game selector list */}
          <Pane as="aside" aria-label={t('settings.inputMapping.selectGame')} className="grid gap-3 p-4">
            <input
              type="text"
              value={search}
              onChange={(e) => setSearch(e.target.value)}
              placeholder={t('settings.inputMapping.filterPlaceholder')}
              className="h-9 w-full rounded-ctl border border-line bg-pane-2 px-3 text-13 text-ink outline-none focus:border-accent"
            />
            <ul className="m-0 grid max-h-[65vh] list-none gap-1.5 overflow-auto p-0">
              {filteredGames.map((g) => {
                const isSelected = g.gameId === selectedEntry?.gameId;
                return (
                  <li key={g.gameId}>
                    <button
                      type="button"
                      data-nav
                      onClick={() => setSelectedId(g.gameId)}
                      className={cn(
                        'grid w-full gap-1 rounded-ctl border-0 px-3 py-2.5 text-left',
                        isSelected
                          ? 'bg-ink text-on-light'
                          : 'bg-pane-2 text-ink hover:bg-pane-3',
                      )}
                    >
                      <span className="truncate text-13 font-[650]">{g.gameName}</span>
                      <span className="flex flex-wrap gap-1.5 text-11 opacity-80">
                        {g.hasCustomMapping && <span>★ {t('settings.inputMapping.badgeCustomJson')}</span>}
                        {g.isKbmOnly && <span>{t('settings.inputMapping.badgeKbmOnly')}</span>}
                        {g.isControllerOnly && <span>{t('settings.inputMapping.badgeControllerOnly')}</span>}
                        {g.handlerControllerToKbm && <span>{t('settings.inputMapping.badgeHandlerC2K')}</span>}
                        {g.handlerKbmToController && <span>{t('settings.inputMapping.badgeHandlerK2C')}</span>}
                      </span>
                    </button>
                  </li>
                );
              })}
            </ul>
          </Pane>

          {/* Right pane: editor for selected game */}
          {selectedEntry && draft && (
            <Pane as="section" className="grid gap-5 p-6">
              <div className="flex flex-wrap items-center justify-between gap-3 border-b border-line pb-4">
                <div>
                  <h2 className="type-h3">{selectedEntry.gameName}</h2>
                  <p className="mt-0.5 font-mono text-12 text-ink-3">GUID: {selectedEntry.gameId}</p>
                </div>
                <div className="flex flex-wrap items-center gap-2 text-12">
                  {selectedEntry.hasCustomMapping && (
                    <span className="rounded bg-accent/18 px-2.5 py-1 font-[620] text-accent">
                      {t('settings.inputMapping.badgeCustomJson')}
                    </span>
                  )}
                  {selectedEntry.isKbmOnly && (
                    <span className="rounded bg-pane-2 px-2.5 py-1 text-ink-2">
                      {t('settings.inputMapping.badgeKbmOnly')}
                    </span>
                  )}
                  {selectedEntry.isControllerOnly && (
                    <span className="rounded bg-pane-2 px-2.5 py-1 text-ink-2">
                      {t('settings.inputMapping.badgeControllerOnly')}
                    </span>
                  )}
                  {selectedEntry.handlerControllerToKbm && (
                    <span className="rounded bg-ok/16 px-2.5 py-1 text-ok">
                      {t('settings.inputMapping.badgeHandlerC2K')}
                    </span>
                  )}
                  {selectedEntry.handlerKbmToController && (
                    <span className="rounded bg-ok/16 px-2.5 py-1 text-ok">
                      {t('settings.inputMapping.badgeHandlerK2C')}
                    </span>
                  )}
                </div>
              </div>

              {/* Mode & tuning */}
              <div className="grid gap-4 rounded-ctl bg-pane-2 p-4">
                <div className="grid gap-1.5">
                  <label className="text-13 font-[650] text-ink">
                    {t('settings.inputMapping.modeLabel')}
                  </label>
                  <Select
                    value={draft.mode}
                    onChange={(e) => setDraft({ ...draft, mode: e.target.value })}
                  >
                    <option value="handlerDefault">{t('settings.inputMapping.modes.handlerDefault')}</option>
                    <option value="controllerToKbm">{t('settings.inputMapping.modes.controllerToKbm')}</option>
                    <option value="kbmToController">{t('settings.inputMapping.modes.kbmToController')}</option>
                    <option value="disabled">{t('settings.inputMapping.modes.disabled')}</option>
                  </Select>
                  <p className="text-12 text-ink-3">{t('settings.inputMapping.modeHint')}</p>
                </div>

                <div className="grid gap-4 sm:grid-cols-3">
                  <div className="grid gap-1">
                    <label className="flex justify-between text-12 font-[620] text-ink-2">
                      <span>{t('settings.inputMapping.sensitivity')}</span>
                      <span className="font-mono text-ink">{draft.sensitivity}</span>
                    </label>
                    <input
                      type="range"
                      min={1}
                      max={100}
                      value={draft.sensitivity}
                      onChange={(e) => setDraft({ ...draft, sensitivity: Number(e.target.value) })}
                      className="accent-accent"
                    />
                  </div>
                  <div className="grid gap-1">
                    <label className="flex justify-between text-12 font-[620] text-ink-2">
                      <span>{t('settings.inputMapping.acceleration')}</span>
                      <span className="font-mono text-ink">{draft.acceleration}</span>
                    </label>
                    <input
                      type="range"
                      min={1}
                      max={50}
                      value={draft.acceleration}
                      onChange={(e) => setDraft({ ...draft, acceleration: Number(e.target.value) })}
                      className="accent-accent"
                    />
                  </div>
                  <div className="grid gap-1">
                    <label className="flex justify-between text-12 font-[620] text-ink-2">
                      <span>{t('settings.inputMapping.deadzone')}</span>
                      <span className="font-mono text-ink">{draft.deadzone}</span>
                    </label>
                    <input
                      type="range"
                      min={0}
                      max={10}
                      value={draft.deadzone}
                      onChange={(e) => setDraft({ ...draft, deadzone: Number(e.target.value) })}
                      className="accent-accent"
                    />
                  </div>
                </div>

                <div className="flex items-center justify-between gap-4 border-t border-line pt-3">
                  <div>
                    <div className="text-13 font-[620] text-ink">{t('settings.inputMapping.swapSticks')}</div>
                    <div className="text-12 text-ink-3">{t('settings.inputMapping.swapSticksHint')}</div>
                  </div>
                  <Switch
                    checked={draft.swapSticks}
                    onChange={(checked) => setDraft({ ...draft, swapSticks: checked })}
                  />
                </div>
              </div>

              {/* Key bindings */}
              <div className="grid gap-4 rounded-ctl bg-pane-2 p-4">
                <div className="flex flex-wrap items-center justify-between gap-2">
                  <div>
                    <h3 className="text-14 font-[680] text-ink">{t('settings.inputMapping.bindingsTitle')}</h3>
                    <p className="text-12 text-ink-3">{t('settings.inputMapping.bindingsHint')}</p>
                  </div>
                  {capturing && (
                    <Button variant="ghost" size="sm" onClick={() => setCapturing(null)}>
                      {t('common.cancel')}
                    </Button>
                  )}
                </div>

                <BindingGroup
                  title={t('settings.inputMapping.groups.faceShoulders')}
                  specs={FACE_AND_SHOULDERS}
                  draft={draft}
                  capturing={capturing}
                  onCapture={setCapturing}
                  onClear={(k) => setDraft({ ...draft, [k]: 0 })}
                />
                <BindingGroup
                  title={t('settings.inputMapping.groups.sticks')}
                  specs={STICK_BINDINGS}
                  draft={draft}
                  capturing={capturing}
                  onCapture={setCapturing}
                  onClear={(k) => setDraft({ ...draft, [k]: 0 })}
                />
                <BindingGroup
                  title={t('settings.inputMapping.groups.dpadSystem')}
                  specs={DPAD_AND_SYSTEM}
                  draft={draft}
                  capturing={capturing}
                  onCapture={setCapturing}
                  onClear={(k) => setDraft({ ...draft, [k]: 0 })}
                />
              </div>

              {/* Advanced pixel scanner options */}
              <div className="rounded-ctl bg-pane-2 px-4 py-3">
                <button
                  type="button"
                  onClick={() => setShowAdvanced((v) => !v)}
                  className="flex w-full items-center justify-between text-left text-13 font-[620] text-ink-2 hover:text-ink"
                >
                  <span>{t('settings.inputMapping.advancedTitle')}</span>
                  <Icon name={showAdvanced ? 'chev-d' : 'chev-r'} className="size-4" />
                </button>
                {showAdvanced && (
                  <div className="mt-3 grid gap-2.5 border-t border-line pt-3 sm:grid-cols-2 lg:grid-cols-3">
                    {(
                      [
                        ['scanner', 'Pixel Scanner'],
                        ['shouldersNextPoint', 'Shoulders Next Point'],
                        ['aStatic', 'A Static'],
                        ['aPointClick', 'A Point Click'],
                        ['aPointMove', 'A Point Move'],
                        ['bStatic', 'B Static'],
                        ['bPointClick', 'B Point Click'],
                        ['bPointMove', 'B Point Move'],
                        ['xStatic', 'X Static'],
                        ['xPointClick', 'X Point Click'],
                        ['xPointMove', 'X Point Move'],
                        ['yStatic', 'Y Static'],
                        ['yPointClick', 'Y Point Click'],
                        ['yPointMove', 'Y Point Move'],
                      ] as const
                    ).map(([prop, label]) => (
                      <label key={prop} className="flex items-center justify-between gap-2 text-12 text-ink-2">
                        <span>{label}</span>
                        <Switch
                          checked={Boolean(draft[prop])}
                          onChange={(checked) => setDraft({ ...draft, [prop]: checked })}
                        />
                      </label>
                    ))}
                  </div>
                )}
              </div>

              {/* Actions */}
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div className="flex flex-wrap gap-2">
                  <Button variant="primary" disabled={saving} onClick={() => void handleSave()} data-nav>
                    <Icon name="check" />
                    {t('settings.inputMapping.save')}
                  </Button>
                  <Button variant="ghost" disabled={saving} onClick={() => void handleExport()} data-nav>
                    <Icon name="download" />
                    {t('settings.inputMapping.exportJson')}
                  </Button>
                  <Button
                    variant="ghost"
                    disabled={saving}
                    onClick={() => fileInputRef.current?.click()}
                    data-nav
                  >
                    <Icon name="folder" />
                    {t('settings.inputMapping.importJson')}
                  </Button>
                  <input
                    ref={fileInputRef}
                    type="file"
                    accept=".json,application/json"
                    className="hidden"
                    onChange={(e) => {
                      const f = e.target.files?.[0];
                      if (f) void handleImportFile(f);
                      e.target.value = '';
                    }}
                  />
                </div>
                {selectedEntry.hasCustomMapping && (
                  <Button variant="ghost" disabled={saving} onClick={() => void handleReset()} data-nav>
                    <Icon name="trash" />
                    {t('settings.inputMapping.reset')}
                  </Button>
                )}
              </div>
            </Pane>
          )}
        </div>
      )}
    </div>
  );
}

function BindingGroup({
  title,
  specs,
  draft,
  capturing,
  onCapture,
  onClear,
}: {
  title: string;
  specs: BindingSpec[];
  draft: GameInputMappingDto;
  capturing: ButtonFieldKey | null;
  onCapture: (k: ButtonFieldKey) => void;
  onClear: (k: ButtonFieldKey) => void;
}) {
  const t = useT();
  return (
    <div className="grid gap-2">
      <div className="text-12 font-[650] uppercase tracking-wider text-ink-3">{title}</div>
      <div className="grid gap-2 sm:grid-cols-2 xl:grid-cols-3">
        {specs.map((spec) => {
          const active = capturing === spec.key;
          const vk = draft[spec.key];
          return (
            <div
              key={spec.key}
              className={cn(
                'flex items-center justify-between gap-2 rounded-ctl border px-3 py-2',
                active ? 'border-accent bg-accent/10' : 'border-line bg-pane-1',
              )}
            >
              <span className="truncate text-12 font-[600] text-ink-2">{spec.label}</span>
              <div className="flex items-center gap-1">
                <button
                  type="button"
                  onClick={() => onCapture(spec.key)}
                  className={cn(
                    'min-w-[76px] rounded px-2 py-1 font-mono text-12 font-[650]',
                    active
                      ? 'bg-accent text-ink-invert'
                      : 'bg-pane-3 text-ink hover:bg-pane-2',
                  )}
                >
                  {active ? t('settings.inputMapping.pressKey') : vkLabel(vk)}
                </button>
                {vk !== 0 && !active && (
                  <button
                    type="button"
                    title={t('settings.inputMapping.clearKey')}
                    onClick={() => onClear(spec.key)}
                    className="rounded p-1 text-ink-3 hover:bg-pane-3 hover:text-ink"
                  >
                    <Icon name="x" className="size-3.5" />
                  </button>
                )}
              </div>
            </div>
          );
        })}
      </div>
    </div>
  );
}
