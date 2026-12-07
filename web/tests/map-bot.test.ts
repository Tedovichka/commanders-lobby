// The bot of an AOD map in the room (src/mapBot.ts): the host changes its color, and its difficulty only where the
// map's scripts read it; its army, team and start are the map's, and it stays. Other bots and the player's own slot are
// as before. node --test tests/*.test.ts.
import assert from 'node:assert/strict';
import { test } from 'node:test';
import { removableBots, slotControls } from '../src/mapBot.ts';
import { Army, BotDifficulty, SlotState, type MapBot, type MapInfo, type SlotInfo } from '../src/contracts.ts';

const slot = (index: number, state: SlotInfo['state'], locked = false): SlotInfo => ({
  index, state, userId: null, login: null, army: Army.Gla, color: -1, team: -1, startPosition: -1, ready: true, isHost: false,
  bot: BotDifficulty.Hard, mapProgress: 100, locked,
});
const aod = (difficulty: boolean): MapInfo => ({
  id: 'aod', name: 'AOD', maxPlayers: 5, folder: 'AOD', files: null, sides: null,
  bot: { slot: 4, army: Army.Gla, startPosition: 4, team: -1, difficulty } satisfies MapBot,
});
const none = { army: false, color: false, team: false, start: false, difficulty: false, remove: false };

test("the host changes only the color of the map's bot, and its difficulty where the scripts read it", () => {
  const bot = slot(4, SlotState.Bot, true);
  assert.deepEqual(slotControls(bot, aod(false), false, true), { ...none, color: true });
  assert.deepEqual(slotControls(bot, aod(true), false, true), { ...none, color: true, difficulty: true });
  // A guest changes nothing of it.
  assert.deepEqual(slotControls(bot, aod(true), false, false), none);
});

test("another bot and the player's own slot are as before", () => {
  const all = { army: true, color: true, team: true, start: true };
  assert.deepEqual(slotControls(slot(1, SlotState.Bot), aod(false), false, true), { ...all, difficulty: true, remove: true });
  assert.deepEqual(slotControls(slot(0, SlotState.Player), aod(false), true, true), { ...all, difficulty: false, remove: false });
  assert.deepEqual(slotControls(slot(2, SlotState.Player), aod(false), false, true), none);
  // A page that does not know the map yet still keeps the locked bot as it is.
  assert.deepEqual(slotControls(slot(4, SlotState.Bot, true), null, false, true), { ...none, color: true });
});

test("the host's clearing of the bots leaves the map's own", () => {
  const slots = [slot(0, SlotState.Player), slot(1, SlotState.Bot), slot(2, SlotState.Open), slot(4, SlotState.Bot, true)];
  assert.deepEqual(removableBots(slots).map((s) => s.index), [1]);
});
