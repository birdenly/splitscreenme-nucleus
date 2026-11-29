import { bridge } from '@/bridge';
import { DEFAULT_HUB_URL, hubCatalogueUrl } from '@/hub';
import { useT } from '@/i18n';
import { useRun } from '@/lib/bridge-ui';
import { LINKS } from '@/lib/links';
import { useAppInfo } from '@/lib/live';
import { Button, ButtonLink, Icon, Pane, type IconName } from '@/ui';

/** What Nucleus Co-op is, how it works, credits and community links. */
export function About() {
  const t = useT();
  const { data: info } = useAppInfo();
  const run = useRun();

  const links: Array<{ label: string; url: string; icon: IconName }> = [
    { label: 'splitscreen.me', url: LINKS.website, icon: 'globe' }, // i18n-ignore: domain name
    { label: t('settings.about.links.docs'), url: LINKS.docs, icon: 'book' },
    { label: t('settings.about.links.faq'), url: LINKS.faq, icon: 'info' },
    { label: 'Discord', url: LINKS.discord, icon: 'discord' }, // i18n-ignore: brand name
    { label: t('settings.about.links.hub'), url: hubCatalogueUrl(info?.hubUrl || DEFAULT_HUB_URL), icon: 'compass' },
  ];

  return (
    <Pane as="section" id="set-about" aria-labelledby="set-about-title" className="scroll-mt-0 px-7 pt-6 pb-7">
      <div className="flex flex-wrap items-baseline justify-between gap-2">
        <h2 id="set-about-title" className="type-h3">
          {t('settings.about.title')}
        </h2>
        {info?.appVersion && <span className="data text-13 text-ink-3">Nucleus Co-op {info.appVersion}</span>}
      </div>
      <p className="mt-1 mb-3 text-small text-ink-2">{t('settings.about.tagline')}</p>
      <p className="m-0 mb-5 max-w-[68ch] text-13 leading-[1.55] text-ink-3">{t('settings.about.overview')}</p>

      <div className="grid">
        <div className="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-6 border-t border-line py-3.5">
          <div className="min-w-0">
            <div className="text-15 font-semibold">{t('settings.about.supporters.label')}</div>
            <div className="mt-0.5 max-w-[62ch] text-13 leading-[1.45] text-ink-3">{t('settings.about.supporters.description')}</div>
          </div>
          <div className="flex justify-end gap-2">
            <ButtonLink to="/settings/supporters" variant="ghost" size="sm" data-nav>
              <Icon name="heart" />
              {t('settings.about.supporters.button')}
            </ButtonLink>
          </div>
        </div>
      </div>

      <div className="mt-5 flex flex-wrap gap-2">
        {links.map((l) => (
          <Button key={l.url} variant="ghost" size="sm" onClick={() => void run(() => bridge.app.openExternal({ url: l.url }))} data-nav>
            <Icon name={l.icon} />
            {l.label}
          </Button>
        ))}
      </div>
    </Pane>
  );
}
