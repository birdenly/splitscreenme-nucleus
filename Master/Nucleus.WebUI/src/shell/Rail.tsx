import { NavLink, useLocation } from 'react-router';
import { bridge } from '@/bridge';
import { useI18n, useT, type MessageKey } from '@/i18n';
import { errorMessage } from '@/lib/bridge-ui';
import { useActiveDownloadCount } from '@/lib/downloads';
import { cn, Icon, useToast, type IconName } from '@/ui';

interface RailItem {
  to: string;
  label: MessageKey;
  icon: IconName;
  /** Other path prefixes that belong to this section. */
  also?: string[];
}

const TOP: RailItem[] = [
  { to: '/library', label: 'shell.rail.library', icon: 'library', also: ['/session'] },
  { to: '/games', label: 'shell.rail.games', icon: 'compass' },
  { to: '/downloads', label: 'shell.rail.downloads', icon: 'download' },
  { to: '/lan-session', label: 'shell.rail.lanSession', icon: 'network' },
  { to: '/saves', label: 'shell.rail.saves', icon: 'folder' },
  { to: '/steam-bridge', label: 'shell.rail.steamBridge', icon: 'bridge' },
];
const BOTTOM: RailItem[] = [{ to: '/settings', label: 'shell.rail.settings', icon: 'sliders' }];

/** Main navigation: a narrow pane on the left. The current section is the white tile. */
export function Rail() {
  const active = useActiveDownloadCount();
  const t = useT();
  return (
    <nav aria-label={t('shell.rail.label')} className="flex min-w-[84px] flex-col items-stretch gap-0.5 rounded-pane bg-pane px-2 py-2.5 [grid-area:rail]">
      {TOP.map((item) => (
        <RailLink key={item.to} item={item} badge={item.to === '/downloads' ? active : 0} />
      ))}
      <span className="flex-1" />
      <RailLogsButton />
      {BOTTOM.map((item) => (
        <RailLink key={item.to} item={item} />
      ))}
    </nav>
  );
}

function RailLogsButton() {
  const t = useT();
  const toast = useToast();
  const openLogs = async () => {
    try {
      await bridge.app.openDebugLog();
    } catch (err) {
      toast(errorMessage(err), { icon: 'warning' });
    }
  };
  return (
    <button
      type="button"
      data-nav
      data-rail-link
      onClick={() => void openLogs()}
      className="relative flex cursor-pointer flex-col items-center gap-[5px] rounded-[10px] border-0 bg-transparent px-2 pt-2.5 pb-[9px] text-center text-11 leading-tight font-[650] whitespace-nowrap text-ink-3 hover:bg-pane-2 hover:text-ink"
    >
      <Icon name="terminal" className="size-[22px]" />
      {t('shell.rail.logs')}
    </button>
  );
}

function RailLink({ item, badge = 0 }: { item: RailItem; badge?: number }) {
  const { pathname } = useLocation();
  const { t, format } = useI18n();
  const current = pathname.startsWith(item.to) || Boolean(item.also?.some((p) => pathname.startsWith(p)));
  const label = t(item.label);
  return (
    <NavLink
      to={item.to}
      data-nav
      data-rail-link
      aria-current={current ? 'page' : undefined}
      aria-label={badge ? t('shell.rail.inProgress', { label, count: badge }) : undefined}
      className={cn(
        'relative flex flex-col items-center gap-[5px] rounded-[10px] px-2 pt-2.5 pb-[9px] text-center text-11 leading-tight font-[650] whitespace-nowrap no-underline',
        current ? 'bg-ink text-on-light' : 'text-ink-3 hover:bg-pane-2 hover:text-ink',
      )}
    >
      <Icon name={item.icon} className={item.icon === 'bridge' ? 'size-[26px]' : 'size-[22px]'} />
      {label}
      {badge > 0 && (
        <span className="absolute top-1.5 left-1/2 ml-1.5 grid h-4 min-w-4 place-items-center rounded-lg bg-ink px-1 text-10 font-[800] text-on-light shadow-[0_0_0_2px_var(--color-pane)]">
          {format.number(badge)}
        </span>
      )}
    </NavLink>
  );
}
