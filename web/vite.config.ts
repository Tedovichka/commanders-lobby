import { defineConfig, type Plugin } from 'vite';
import react from '@vitejs/plugin-react';
import { createReadStream, existsSync } from 'node:fs';
import { join, normalize } from 'node:path';

// The lobby that the dev server passes the API, the hub and the tunnels to (LOBBY=https://… for another).
const lobby = process.env.LOBBY ?? 'http://localhost:5080';
// The page of the browser port of the engine at /engine/, as the site serves it: web/serve.py of the
// port (GeneralsGameCode-web), which with --game and --patch also serves the folder of the game of this
// machine and the Community Patch for /app/?dev.
const enginePage = process.env.ENGINE ?? 'http://127.0.0.1:8710';

// The files of the site that the lobby gets from its root, as the site of the kit has them.
function siteFiles(): Plugin {
  const site = join(__dirname, '../deploy/site');
  const types: Record<string, string> = { '.ttf': 'font/ttf', '.png': 'image/png' };
  return {
    name: 'site-files',
    configureServer(server) {
      server.middlewares.use((req, res, next) => {
        const path = normalize((req.url ?? '').split('?')[0]);
        if (!/^\/(fonts\/[^/]+\.ttf|favicon\.png)$/.test(path) || !existsSync(join(site, path)))
          return next();
        res.setHeader('Content-Type', types[path.slice(path.lastIndexOf('.'))]);
        createReadStream(join(site, path)).pipe(res);
      });
    },
  };
}

export default defineConfig({
  base: '/app/',
  // The release that the screens name (release.ts), as make-kits.sh gives it: RELEASE="Beta" and KIT_VERSION=v186.
  define: {
    __RELEASE__: JSON.stringify(process.env.RELEASE ?? ''),
    __KIT_VERSION__: JSON.stringify(process.env.KIT_VERSION ?? ''),
    // The engine page of the kit, at a path of its version (make-kits.sh); the dev server proxies /engine/.
    __ENGINE_PATH__: JSON.stringify(process.env.ENGINE_PATH || '/engine/index.html'),
  },
  plugins: [react(), siteFiles()],
  build: { outDir: '../deploy/site/app', emptyOutDir: true },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: lobby, changeOrigin: true },
      '/hub': { target: lobby, changeOrigin: true, ws: true },
      '/play': { target: lobby, changeOrigin: true, ws: true },
      // The Community Patch of web/serve.py --patch, as the site has it at /patch/.
      '/patch': { target: enginePage, changeOrigin: true, rewrite: (path) => path.replace(/^\/patch/, '/devpatch') },
      '/engine': { target: enginePage, changeOrigin: true, rewrite: (path) => path.replace(/^\/engine/, '') },
    },
  },
});
