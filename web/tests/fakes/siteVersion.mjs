// src/siteVersion.ts for the tests: whether the page was told that the site is newer than it.
export const loadedBuild = null;
export const siteVersion = {
  updated: 0,
  /** The looks at the site's build that the page asked for, as at the end of a match of another protocol. */
  checked: 0,
  markUpdated() {
    siteVersion.updated++;
  },
  async check() {
    siteVersion.checked++;
  },
};
