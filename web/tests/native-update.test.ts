// What the lobby shows of the native app's version (src/nativeUpdate.ts): an app of bridge 1 or 2 cannot update itself and is
// told to download the new one; an app of bridge 3 shows an update that waits for its next start or that failed, and
// nothing while it is the site's version. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { androidAppPath, downloadUrl, SELF_UPDATE_BRIDGE, shellUpdateOf } from '../src/nativeUpdate.ts';
import { strings } from '../src/strings.ts';

const site = 'https://play.example';
const index = { version: '7f45765a', linux: { file: 'commanders-online-linux-x86_64-v251-7f45765a.tar.gz' } };

test('an app before the self-update downloads the new version for its system', () => {
  assert.equal(SELF_UPDATE_BRIDGE, 3);
  for (const bridge of [1, 2]) {
    assert.deepEqual(shellUpdateOf(bridge, null, downloadUrl('windows', site)), { status: 'old', url: `${site}/download/CommandersOnline.exe` });
    assert.deepEqual(shellUpdateOf(bridge, null, downloadUrl('linux', site, index)),
      { status: 'old', url: `${site}/download/commanders-online-linux-x86_64-v251-7f45765a.tar.gz` });
  }
  // Without the index, the folder of the downloads.
  assert.equal(downloadUrl('linux', site, null), `${site}/download/`);
  // The app for Android: the APK of the site, or the file its index names.
  assert.equal(downloadUrl('android', site, null), `${site}/download/android/CommandersOnline.apk`);
  assert.equal(downloadUrl('android', site, { android: { file: 'android/CommandersOnline-2.apk' } }), `${site}/download/android/CommandersOnline-2.apk`);
  // With its sha256 the APK's address names its version, so no browser gives the APK of before.
  assert.equal(downloadUrl('android', site, { android: { file: 'android/CommandersOnline.apk', sha256: 'b3b892267b3ae3bf8231' } }),
    `${site}/download/android/CommandersOnline.apk?v=b3b89226`);
  assert.equal(androidAppPath(null), '/download/android/CommandersOnline.apk');
});

test('an app that updates itself shows only an update that waits or failed', () => {
  const url = downloadUrl('windows', site);
  assert.equal(shellUpdateOf(3, null, url), null);
  assert.equal(shellUpdateOf(3, { status: 'none' }, url), null);
  assert.deepEqual(shellUpdateOf(3, { status: 'later', version: '7f45765a', url: `${site}/download/CommandersOnline.exe` }, url),
    { status: 'later', version: '7f45765a', url: `${site}/download/CommandersOnline.exe` });
  assert.deepEqual(shellUpdateOf(3, { status: 'failed', version: '7f45765a' }, url), { status: 'failed', version: '7f45765a', url });
});

test('an app of another version than the site with no word of an update is old: its bundle is under a key it does not read', () => {
  const url = downloadUrl('linux', site, { version: '9a1b2c3d', 'linux-app': { file: 'commanders-online-linux-x86_64-v252-9a1b2c3d.tar.gz' } });
  assert.equal(url, `${site}/download/commanders-online-linux-x86_64-v252-9a1b2c3d.tar.gz`);
  assert.deepEqual(shellUpdateOf(3, null, url, '7f45765a', '9a1b2c3d'), { status: 'old', version: '9a1b2c3d', url });
  // The same commit, the index's 8 digits against the shell's: up to date.
  assert.equal(shellUpdateOf(3, null, url, '7f45765a46d7dbd7f7b9f44ee98db77337de7f9b', '7f45765a'), null);
  // An update that waits says so rather than "old".
  assert.equal(shellUpdateOf(3, { status: 'later', version: '9a1b2c3d' }, url, '7f45765a', '9a1b2c3d')?.status, 'later');
  // linux-app wins over linux, and linux still serves a site of before.
  assert.equal(downloadUrl('linux', site, { 'linux-app': { file: 'new.tar.gz' }, linux: { file: 'old.tar.gz' } }), `${site}/download/new.tar.gz`);
  assert.equal(downloadUrl('linux', site, { linux: { file: 'old.tar.gz' } }), `${site}/download/old.tar.gz`);
});

test('the app for Android is told of the APK of the site when it is of another version, or of before the versions', () => {
  const url = downloadUrl('android', site, { android: { file: 'android/CommandersOnline.apk', sha256: 'b3b892267b3ae3bf8231' } });
  assert.deepEqual(shellUpdateOf(3, null, url, '', '9a1b2c3d', 'android'), { status: 'old', version: '9a1b2c3d', url });
  assert.deepEqual(shellUpdateOf(3, null, url, '7f45765a', '9a1b2c3d', 'android'), { status: 'old', version: '9a1b2c3d', url });
  assert.equal(shellUpdateOf(3, null, url, '9a1b2c3d', '9a1b2c3d', 'android'), null);
  // Without the index nothing is known of the site's version, and another system without a version says nothing.
  assert.equal(shellUpdateOf(3, null, url, '', undefined, 'android'), null);
  assert.equal(shellUpdateOf(3, null, url, '', '9a1b2c3d', 'windows'), null);
});

test('the Mac app, whose shell says macos, is told of the Mac file of the index; each file with the start of its sha256', () => {
  const full = {
    version: '9a1b2c3d',
    windows: { file: 'CommandersOnline.exe', sha256: '70a5a8d9c015c6fee24217f43d87d56b34c104615b2fdc13f33d67522c2be5cb' },
    mac: { file: 'CommandersOnline-mac.zip', sha256: 'b3b892267b3ae3bf8231aa', minimumMacOS: '26.0', arch: 'arm64' },
    'linux-app': { file: 'commanders-online-linux-x86_64-v252-9a1b2c3d.tar.gz', sha256: '6e0539b18ec3d3edc0628b' },
  };
  // It got the exe of Windows before.
  const url = downloadUrl('macos', site, full);
  assert.equal(url, `${site}/download/CommandersOnline-mac.zip?v=b3b89226`);
  assert.deepEqual(shellUpdateOf(3, null, url, '64c1df2b', '9a1b2c3d'), { status: 'old', version: '9a1b2c3d', url });
  assert.equal(downloadUrl('windows', site, full), `${site}/download/CommandersOnline.exe?v=70a5a8d9`);
  assert.equal(downloadUrl('linux', site, full), `${site}/download/commanders-online-linux-x86_64-v252-9a1b2c3d.tar.gz?v=6e0539b1`);
  // A site without the Mac app: the folder of the downloads, never another system's file.
  const { mac: _mac, ...withoutMac } = full;
  assert.equal(downloadUrl('macos', site, withoutMac), `${site}/download/`);
  assert.equal(downloadUrl('macos', site, null), `${site}/download/`);
});

test('the banner has its words', () => {
  for (const key of ['Update.Old', 'Update.Later', 'Update.Failed', 'Update.Download', 'Update.Close'])
    assert.ok((strings as Record<string, string>)[key], key);
});
