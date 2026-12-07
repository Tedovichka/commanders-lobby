// The check of the game folder (src/gameCheck.ts): what of a picked folder the engine gets. Only the archives of the game
// and the loose files the game reads; the archives and loose INI of mods installed into the folder stay out without a word.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { checkGameFolder, type FolderEntry } from '../src/gameCheck.ts';

const entry = (path: string, text = 'x'): FolderEntry => ({ path, file: new File([text], path.slice(path.lastIndexOf('/') + 1)) });

test('a folder with Contra X installed into it gives the engine the game alone', async () => {
  // The live error of 4 Nov: a Community Patch game in a browser on Windows ended on Contra's ai_markers.ini.
  const picked = [
    entry('INIZH.big'), entry('WindowZH.big'), entry('EnglishZH.big'), entry('ZH_Generals/INI.big'), entry('ZH_Generals/W3D.big'),
    entry('!ContraXBeta2_INI.big'), entry('!!ContraXBeta2_Patch1.big'), entry('!ContraXBeta2_Textures.ctr'),
    entry('Data/INI/Object/ai_markers.ini'), entry('Data/English/generals.csf'), entry('Data/Generals.str'),
    entry('Data/Cursors/SCCAttack.ani'), entry('Data/Scripts/SkirmishScripts.scb'), entry('Data/WaterPlane/caust00.tga'),
    entry('ZH_Generals/Data/Cursors/SCCMove.ani'), entry('Data/Movies/EA_LOGO.bik'),
    entry('CommandersOnlineData/Mods/contra/x-beta2-p1-20261104/contra-00.big.mod'),
  ];
  const result = await checkGameFolder(picked, () => {});
  const given = result.files.map((e) => e.path).sort();
  assert.deepEqual(given, ['Data/Cursors/SCCAttack.ani', 'Data/Scripts/SkirmishScripts.scb', 'Data/WaterPlane/caust00.tga',
    'EnglishZH.big', 'INIZH.big', 'WindowZH.big', 'ZH_Generals/Data/Cursors/SCCMove.ani', 'ZH_Generals/INI.big', 'ZH_Generals/W3D.big']);
  assert.deepEqual(result.leftOut.sort(), ['!!ContraXBeta2_Patch1.big', '!ContraXBeta2_INI.big']);
});
