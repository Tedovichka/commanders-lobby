// The modules of src loaded by node --test as Vite loads them for the page (node --import ./tests/harness.mjs):
// - an import without an extension finds its .ts;
// - a .json import is JSON;
// - import.meta.env is empty (no DEV);
// - a module of src that touches the browser as it loads (engine, lobby, siteVersion) can be swapped for a fake of
//   the test, before the module under test is imported: fake('engine.ts', new URL('./fakes/engine.ts', import.meta.url));
// - so can a package: fakePackage('@microsoft/signalr', new URL('./fakes/signalr.mjs', import.meta.url)).
// Node 23.6 or later strips the types of .ts itself; .tsx (JSX) it cannot load, so what the tests reach stays in .ts.
import { readFileSync } from 'node:fs';
import { registerHooks } from 'node:module';

const src = new URL('../src/', import.meta.url);
const fakes = new Map();

/** The module src/<path> is the fake at fakeUrl for every import after this. */
export function fake(path, fakeUrl) {
  fakes.set(new URL(path, src).href, String(fakeUrl));
}

/** The package <name> (a bare import, as '@microsoft/signalr' of lobby.ts) is the fake at fakeUrl for every import after this. */
export function fakePackage(name, fakeUrl) {
  fakes.set(name, String(fakeUrl));
}

const relative = /^\.\.?\//;
const withExtension = /\.(m?[jt]s|json)$/;

registerHooks({
  resolve(specifier, context, next) {
    // A faked package is not looked for in node_modules, which the tree of the tests may not have.
    const faked = relative.test(specifier) ? undefined : fakes.get(specifier);
    if (faked)
      return { url: faked, shortCircuit: true };
    let resolved;
    if (relative.test(specifier) && !withExtension.test(specifier) && context.parentURL?.endsWith('.ts'))
      resolved = next(specifier + '.ts', context);
    else
      resolved = next(specifier, context);
    const swapped = fakes.get(resolved.url);
    if (swapped)
      return { url: swapped, shortCircuit: true };
    if (resolved.url.endsWith('.json'))
      return { ...resolved, importAttributes: { ...context.importAttributes, type: 'json' } };
    return resolved;
  },
  load(url, context, next) {
    if (url.endsWith('.json'))
      return { format: 'json', source: readFileSync(new URL(url), 'utf8'), shortCircuit: true };
    const loaded = next(url, context);
    if (url.endsWith('.ts') && loaded.source && String(loaded.source).includes('import.meta.env'))
      return { ...loaded, source: String(loaded.source).replaceAll('import.meta.env', '({})') };
    return loaded;
  },
});
