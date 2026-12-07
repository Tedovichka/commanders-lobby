import { SlotState, type MapInfo, type SlotInfo } from './contracts';

/** What of a slot of the room the player may change: of his own slot, and as the host of a bot's. */
export interface SlotControls { army: boolean; color: boolean; team: boolean; start: boolean; difficulty: boolean; remove: boolean }

/**
 * The controls of a slot. The bot of the room's map (slot.locked, MapInfo.bot: the attacker of an AOD map) keeps the
 * army, team and start that the map has for it, and stays; its color changes, and its difficulty where the map's
 * scripts read it. The lobby holds to the same (Rooms.cs), this only shows it.
 */
export function slotControls(slot: SlotInfo, map: MapInfo | null, mine: boolean, isHost: boolean): SlotControls {
  const bot = slot.state === SlotState.Bot;
  const editable = mine || (isHost && bot);
  const locked = bot && slot.locked === true;
  return {
    army: editable && !locked,
    color: editable,
    team: editable && !locked,
    start: editable && !locked,
    difficulty: isHost && bot && (!locked || map?.bot?.difficulty === true),
    remove: isHost && bot && !locked,
  };
}

/** The bots that the host may take out of the room: all but the map's own. */
export const removableBots = (slots: SlotInfo[]) => slots.filter((s) => s.state === SlotState.Bot && s.locked !== true);
