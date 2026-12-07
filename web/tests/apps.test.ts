// The apps of every system for any device (src/apps.ts), and the front page that offers them (deploy/site/index.html):
// every app the index names, the device's own first, each address with the start of its sha256; the systems told apart
// by what the browser says; the texts of the apps in every language of the lobby and of the site. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { test } from 'node:test';
import { APP_SYSTEMS, appHref, deviceSystem, macOSVersion, siteApps } from '../src/apps.ts';
import { LANGUAGES } from '../src/text.ts';
import { strings } from '../src/strings.ts';

const index = {
  version: '64c1df2b',
  windows: { file: 'CommandersOnline.exe', size: 1591296, sha256: '70a5a8d9c015c6fee24217f43d87d56b34c104615b2fdc13f33d67522c2be5cb' },
  mac: { file: 'CommandersOnline-mac.zip', size: 27262976, sha256: 'b3b892267b3ae3bf8231aa', minimumMacOS: '26.0', arch: 'arm64' },
  'linux-app': { file: 'commanders-online-linux-x86_64-v315-64c1df2b.tar.gz', size: 80067077, sha256: '6e0539b18ec3d3edc0628b' },
  linux: { file: 'commanders-online-linux-x86_64.tar.gz', size: 1, sha256: 'ffffffff' },
  android: { file: 'android/CommandersOnline.apk', size: 18712161, sha256: 'a301be9d014cbc8ceb8bc4' },
};

test('every app the index names, the device\'s own first, each with the start of its sha256', () => {
  assert.deepEqual(APP_SYSTEMS, ['windows', 'mac', 'linux', 'android']);
  assert.deepEqual(siteApps(index, null).map((app) => app.system), ['windows', 'mac', 'linux', 'android']);
  assert.deepEqual(siteApps(index, 'android').map((app) => app.system), ['android', 'windows', 'mac', 'linux']);
  assert.deepEqual(siteApps(index, 'linux').map((app) => app.system), ['linux', 'windows', 'mac', 'android']);
  // An iPhone has no app of its own: all of them, in their order.
  assert.deepEqual(siteApps(index, 'ios').map((app) => app.system), ['windows', 'mac', 'linux', 'android']);

  const [windows, mac, linux, android] = siteApps(index, null);
  assert.equal(windows.href, '/download/CommandersOnline.exe?v=70a5a8d9');
  assert.equal(windows.size, 1591296);
  assert.equal(mac.href, '/download/CommandersOnline-mac.zip?v=b3b89226');
  assert.equal(mac.minimumMacOS, '26.0');
  // The bundle for Linux of linux-app, which the apps of before do not read, over linux.
  assert.equal(linux.href, '/download/commanders-online-linux-x86_64-v315-64c1df2b.tar.gz?v=6e0539b1');
  // The APK in its folder: the slash stays a slash.
  assert.equal(android.href, '/download/android/CommandersOnline.apk?v=a301be9d');
});

test('an app the index does not name is not offered; without an index, none', () => {
  const { mac: _mac, ...withoutMac } = index;
  assert.deepEqual(siteApps(withoutMac, 'mac').map((app) => app.system), ['windows', 'linux', 'android']);
  assert.deepEqual(siteApps({ version: '1', linux: { file: 'old.tar.gz' } }, null).map((app) => app.href), ['/download/old.tar.gz']);
  assert.deepEqual(siteApps(null, 'windows'), []);
  assert.deepEqual(siteApps({ version: '1', windows: {} }, 'windows'), []);
  assert.equal(appHref({ file: 'a b.exe' }), '/download/a%20b.exe');
  // A Mac app whose index does not say its macOS needs 26.
  assert.equal(siteApps({ mac: { file: 'm.zip' } }, null)[0].minimumMacOS, '26.0');
  assert.equal(macOSVersion('26.0'), '26');
  assert.equal(macOSVersion('26.1'), '26.1');
  assert.equal(macOSVersion(undefined), '26');
});

test('the system of a device by what its browser says', () => {
  const chromeWindows = 'Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36';
  const chromeMac = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36';
  const safariMac = 'Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Safari/605.1.15';
  const chromeLinux = 'Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36';
  const chromeAndroid = 'Mozilla/5.0 (Linux; Android 15; Pixel 9) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Mobile Safari/537.36';
  const safariIphone = 'Mozilla/5.0 (iPhone; CPU iPhone OS 26_0 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/26.0 Mobile/15E148 Safari/604.1';
  const chromebook = 'Mozilla/5.0 (X11; CrOS x86_64 16181.61.0) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/145.0.0.0 Safari/537.36';
  assert.equal(deviceSystem(chromeWindows, 'Windows'), 'windows');
  assert.equal(deviceSystem(chromeMac, 'macOS'), 'mac');
  assert.equal(deviceSystem(safariMac), 'mac');
  assert.equal(deviceSystem(chromeLinux, 'Linux'), 'linux');
  assert.equal(deviceSystem(chromeAndroid, 'Android', 5, true), 'android');
  assert.equal(deviceSystem(safariIphone, '', 5, true), 'ios');
  // iPadOS says it is a Mac, with a touch screen.
  assert.equal(deviceSystem(safariMac, '', 5, true), 'ios');
  // Chrome on an Android tablet in the desktop mode says Linux, with a touch screen as its main pointer; a Linux PC with
  // a touch screen and a mouse is still Linux.
  assert.equal(deviceSystem(chromeLinux, '', 5, true), 'android');
  assert.equal(deviceSystem(chromeLinux, 'Linux', 5, false), 'linux');
  assert.equal(deviceSystem(chromebook, 'Chrome OS'), null);
  assert.equal(deviceSystem('Mozilla/5.0 (PlayStation 5)'), null);
});

test('the texts of the apps in every language of the lobby', () => {
  const keys = Object.keys(strings).filter((key) => key.startsWith('Apps.'));
  assert.deepEqual(keys.sort(), ['Apps.AndroidNeeds', 'Apps.LinuxNeeds', 'Apps.MacAllow', 'Apps.MacNeeds', 'Apps.Title', 'Apps.WindowsNeeds']);
  for (const { code } of LANGUAGES.filter((language) => language.code !== 'en')) {
    const table = JSON.parse(readFileSync(new URL(`../src/i18n/${code}.json`, import.meta.url), 'utf8')) as Record<string, string>;
    for (const key of keys)
      assert.ok(table[key], `${code} has no ${key}`);
    assert.ok(table['Apps.MacNeeds'].includes('{0}'), `${code}: Apps.MacNeeds names no macOS`);
    assert.match(table['Apps.MacAllow'], /→|←/, `${code}: Apps.MacAllow names no place in the settings`);
  }
});

test('the gate of the Mac app, which takes the folder or its zip, in every language of the lobby', () => {
  const keys = ['Gate.ChooseFolderOrZip', 'Gate.MacHowTo', 'Gate.MacStepCopy', 'Gate.MacStepChoose'];
  for (const key of keys)
    assert.ok((strings as Record<string, string>)[key], key);
  for (const { code } of LANGUAGES.filter((language) => language.code !== 'en')) {
    const table = JSON.parse(readFileSync(new URL(`../src/i18n/${code}.json`, import.meta.url), 'utf8')) as Record<string, string>;
    for (const key of keys)
      assert.ok(table[key], `${code} has no ${key}`);
    // The step names the button.
    assert.ok(table['Gate.MacStepChoose'].includes('{0}'), `${code}: Gate.MacStepChoose names no button`);
  }
});

test('the front page offers every system and the browser, its texts in every language', () => {
  const page = readFileSync(new URL('../../deploy/site/index.html', import.meta.url), 'utf8');
  for (const system of [...APP_SYSTEMS, 'browser'])
    assert.ok(page.includes(`data-system="${system}"`), `no tile of ${system}`);
  const keys = new Set([...page.matchAll(/data-t="([^"]+)"/g)].map((match) => match[1]));
  for (const key of ['everywhere', 'get', 'browser', 'browserWhere', 'play', 'macAllow'])
    assert.ok(keys.has(key), `the page has no text ${key}`);
  for (const { code } of LANGUAGES.filter((language) => language.code !== 'en')) {
    const texts = JSON.parse(readFileSync(new URL(`../../deploy/site/i18n/${code}.json`, import.meta.url), 'utf8')) as {
      page: Record<string, string>; script: Record<string, unknown>;
    };
    // Each text of the page by its key, and no key the page no longer has.
    assert.deepEqual(Object.keys(texts.page).filter((key) => !keys.has(key)), [], `${code} has texts the page does not`);
    assert.deepEqual([...keys].filter((key) => !(key in texts.page)), [], `${code} lacks texts of the page`);
    const needs = texts.script.needs as Record<string, string>;
    assert.deepEqual(Object.keys(needs).sort(), ['android', 'linux', 'mac', 'windows'], code);
    assert.ok(needs.mac.includes('{0}'), `${code}: needs.mac names no macOS`);
    assert.equal(texts.script.app, undefined, `${code} keeps the texts of the old buttons`);
  }
});
