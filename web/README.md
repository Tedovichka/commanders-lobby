# The web lobby

The lobby of Commanders Online in the browser, React and TypeScript with Vite. It talks to the lobby
service as the desktop client does (REST under /api, the SignalR hub /hub/lobby), and plays through the
page of the browser port of the engine (GeneralsGameCode-web, web/page), which it holds in a frame at
/engine/ and drives through its window.commanders.

On the site: the lobby at /app/ (this build, `npm run build` into deploy/site/app), the engine page
at /engine/, the Community Patch with its index.json at /patch/. make-kits.sh puts all three into
the site of the server kit.

Needs a current Node.js on PATH (for example a toolchain folder under the work folder:
`export PATH="<work folder>/toolchain/node/bin:$PATH"`):

    npm ci
    npm run dev          # http://localhost:5173/app/, a local lobby on :5080 (LOBBY=… for another)
    npm run build        # tsc, then the bundle into ../deploy/site/app

The texts: English in src/strings.ts by key, the other languages in src/i18n/<code>.json by the same keys (a key a
language lacks shows in English), each loaded when it is chosen; LANGUAGES in src/text.ts lists them. A counted text
is "singular|plural" in English and "one:…|few:…|many:…|other:…" by the plural categories of the language in the
others. The site has its own in ../deploy/site/i18n/<code>.json, and both keep the language chosen in one place
(localStorage commanders.language), so the lobby opens in the language picked on the site.

The dev server takes /engine/ from web/serve.py of the browser port on :8710 (ENGINE=… for another).
Started with `--game <the Zero Hour folder> --patch <the archives of the Community Patch>`, it lets
http://localhost:5173/app/?dev load the game of this machine without picking its folder by hand.
