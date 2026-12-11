// Whether the site was updated while this page was open. A page of before an update keeps its engine, whose
// protocol the game servers of after it may not take: its player would join a match that never sees them. The
// hub of the lobby sends such a page away (SiteUpdated), and the page also looks at /app/index.html now and
// then: when it names another build than the one this page runs, the page loads again (App), at once unless a
// match of the player runs, or starts on this page's own engine; then after it.

const CHECK_EVERY_MS = 2 * 60 * 1000;

/** The script of this page's build, as /app/assets/index-<hash>.js; null for a page of the development server. */
export const loadedBuild = document.querySelector<HTMLScriptElement>('script[type="module"][src*="/assets/index-"]')?.getAttribute('src') ?? null;

let updated = false;
const listeners = new Set<() => void>();

async function check() {
  if (!loadedBuild || updated)
    return;
  try {
    const response = await fetch(`/app/index.html?build=${Date.now()}`, { cache: 'no-store' });
    if (!response.ok)
      return;
    const build = (await response.text()).match(/\/app\/assets\/index-[^"']+\.js/)?.[0];
    if (build && build !== loadedBuild)
      markUpdated();
  } catch {
    // Offline for a moment: the next look tells.
  }
}

if (loadedBuild) {
  window.setInterval(() => void check(), CHECK_EVERY_MS);
  document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible')
      void check();
  });
}

function markUpdated() {
  if (updated)
    return;
  updated = true;
  listeners.forEach((listener) => listener());
}

export const siteVersion = {
  /** The site has another build than this page: the page must be loaded again before a match. */
  isUpdated: () => updated,
  /** The hub said so. */
  markUpdated,
  /** Looks again at once, as before a match starts. */
  check,
  subscribe(listener: () => void) {
    listeners.add(listener);
    return () => listeners.delete(listener);
  },
};
