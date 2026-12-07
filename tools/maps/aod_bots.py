"""The computer player that each AOD map of Twinsen needs, from the map's own scripts, written into maps.json:

    python3 aod_bots.py <custom maps folder> <maps.json>            # writes the "bot" of every AOD map
    python3 aod_bots.py <custom maps folder> <maps.json> --check    # only says where maps.json differs

An AOD ("Art of Defense") map is played by people against one computer player whose scripts the map holds: the waves,
the win and the loss. The lobby puts that bot into its slot by itself and locks it (Rooms.cs, GameMap.Bot):

- army: the faction of the map's skirmish side that has the scripts. The engine gives a computer player the scripts
  of the first skirmish side whose faction is of its side (Player::initFromDict), and a map that has scripts for one
  side does not read the game's own (SidesList::prepareForMP_or_Skirmish): another army, a general of the same
  faction too, plays with no scripts at all. The scripts check it themselves, SKIRMISH_PLAYER_FACTION of their side;
- startPosition: the start of START_POSITION_IS of their side, which their first script needs before any wave
  comes (1 in the scripts is 0 in the lobby). A map whose scripts do not ask has it out of the playable area: the one
  start outside the map's borders, those that MAP_SWITCH_BORDER switches to as well;
- slot: the last of the map. The scripts name the people player0, player1 and on (the game names the player of slot
  n "player<n>"): faction checks, sciences, losses. Those of four players name the first three as people and give the
  fourth only sciences of its faction, so the bot is the fourth there, the fifth on maps of five;
- team: none. The bot is the enemy of every person: its death is the win (PLAYER_KILL or VICTORY), and a person on
  its team would be its ally;
- difficulty: whether the player may change it. A script runs at a difficulty when its easy, normal or hard flag is
  set, and those of a computer player run at that player's difficulty (ScriptEngine::executeScript): true when a
  script of the bot's side lacks one of the three.

MAPS lists the maps by folder: those named AOD and New General & his army final, which is of the same pack, then the
maps of the 1195 map pack that are played the same way against one scripted computer player. Where their scripts do not
name the start or the army of that player, HINTS gives what the map's readme or its layout says, and its slot where the
scripts or the readme want another than the last.
"""

import glob
import os
import re
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import mapmodel  # noqa: E402

MAPS = [
    'AOD - America Strikes Back Final (USA AI) by Twinsen',
    'AOD - Blockade GLA ONLY by Twinsen',
    'AOD - Demilitarized zone Final (China AI) by Twinsen',
    'AOD - Extreme Circle Final! by Twinsen',
    'AOD - Extreme Sprial Final! By Twinsen',
    'AOD - Final (Air General AI) By Twinsen',
    'AOD - Final Fixed2 (Laser General AI) By Twinsen',
    'AOD - General & his Army (Infantry Only) by Twinsen',
    "AOD - General's Powers! by Twinsen",
    'AOD - In the Skies Above Final! by Twinsen',
    'AOD - Level Ups Final v5! By Twinsen',
    'AOD - Massacre Final! By Twinsen',
    'AOD - New Frontline Final! By Twinsen',
    'AOD - Snipe Fest Final! v2 By Twinsen',
    'AOD - The 7th Fleet Final v2 By Twinsen',
    'AOD - The GLA Retaliation Final v5 (GLA AI) By Twinsen',
    'AOD - Versus Super Units! v3 By Twinsen',
    'AOD All generals & their armies Final! v2 by Twinsen',
    'AOD Enemy Retreat v3 by Twinsen',
    'AOD(A) Final - (SW General AI) By Twinsen',
    'AOD- General & his army Final Remade by Twinsen',
    'AOD-The 12 Generals by Twinsen',
    'Aod Defend the President! By Twinsen',
    'New General & his army final By Twinsen',
    # The 1195 map pack (import_pack.py): the waves come from the scripts of one skirmish side, as on the AOD maps.
    'AOD Support fire {AH TIME2KILL} r2',
    "Dackel's TD Final",
    'HLH - Ruined Shelter Patch 1',
    'Iraqhistan (AoD)',
    'Rocket Science',
    'The I^Love^AOD Map (Final#2 v3)',
    'full art of defense v7',
    'full art of defense v8',
    'full art of defense v9',
    'mini art of defense',
    # The map's own enemy is scripted; the computer player is the game's skirmish AI, checked by the map's setup scripts.
    'COOP - GLA vs AirF - Iranian Counterstrike ZH',
    # The Zero Hour maps of cnclabs.com (17 Nov): one scripted skirmish side against the people, as on the AOD maps.
    '(AOD) Lubben, Germany (By mustang)',
    'AODtankDefenceByThebunnybruce',
    "!aod-defend Pasha's country (Extreme Hard Edition)",
    'art of attack by E-3 less super units',
    'art of attack by E-3 v2',
    "AOD Pasha's Battlefield HELL SQUARE (CnCLABS Version 01)",
    "AOD Pasha's Pentagram (CnCLabs.com)",
    'AOD - magic 5x2 (CNC LABS)',
    'AOD - Noobzillas Gambit v12',
    "AOD Pasha's Back to Back Defense (cnclabs.com)",
    'HLH The Apocalypse Version Eight',
    'AOD Pasha Challanges You (4P) v_00 [pashacnc com]',
    'Black Ops Agents - Operation Antidote',
    "AOD Pasha's Devil Hill (AI USA) V01 (cnclabs com)",
    'HLH - Ruined Shelter',
    'AOD DEFFEND THE MISSLE TEST D-3a',
    '[Mission] Operation Spring Shield',
    'AOD World War 3 By ~BLooD^',
    'COOP USA vs GLA - Cliffs of Dover ZH',
    'Bus Survival Island V1',
    'COOP GLA vs CHI - Call of Dragon ZH',
    'AOD_Medium_NBA',
]

# What the scripts of a map do not say (start from 1, as players see it), and where it comes from.
HINTS = {
    # The start that stands apart from the two pairs of the people, at the top.
    'AOD Support fire {AH TIME2KILL} r2': {'start': 5},
    # All five starts are one spot off the map, the scripts move everyone; "HOST : 5th Player Gla" wants player4 GLA.
    'HLH - Ruined Shelter Patch 1': {'start': 5},
    # Readme: the USA AI "at the highest starting position at the top of the map".
    'Rocket Science': {'start': 5},
    # Readme: "Put the starting position of the ai below south" (the start at the bottom edge).
    'full art of defense v7': {'start': 7},
    'full art of defense v8': {'start': 7},
    'full art of defense v9': {'start': 7},
    'mini art of defense': {'start': 3},
    # Intro1/CameraA of SkirmishGLA runs at start 3, the one off the map; an unused check also names 1 and 2.
    'Iraqhistan (AoD)': {'start': 3},
    # "01 Check Setup": the computer is the USA Air Force General at start 3, the people GLA at 1 and 2.
    # Its skirmish scripts are the game's own (one per start, so they name all of them).
    'COOP - GLA vs AirF - Iranian Counterstrike ZH': {'start': 3, 'faction': 'FactionAmericaAirForceGeneral'},
    # cnclabs.com. Its page: "4 online players vs. 1 GLA AI"; start 5 stands alone on the left, the others in a column.
    '(AOD) Lubben, Germany (By mustang)': {'start': 5},
    # The fourth start lies in the corner, away from the three of the people.
    "!aod-defend Pasha's country (Extreme Hard Edition)": {'start': 4},
    # "gla bad spot 1 2 3 4" kills the GLA at those starts: it attacks from the fifth, at the far end.
    'art of attack by E-3 less super units': {'start': 5},
    'art of attack by E-3 v2': {'start': 5},
    # The sixth start lies in the corner, the five of the people round the pentagram.
    "AOD Pasha's Pentagram (CnCLabs.com)": {'start': 6},
    # Its Map Manual: "Put The Gla in Slot Number 3", the enemy in the top right part.
    'HLH The Apocalypse Version Eight': {'start': 3, 'slot': 2},
    # Its page: "AI must be GLA and placed at middle of map".
    'AOD Pasha Challanges You (4P) v_00 [pashacnc com]': {'start': 5},
    # Its Map Manual.png: slots 1-3 USA Air Force General, slot 4 the GLA Toxin General; all starts are one spot.
    'Black Ops Agents - Operation Antidote': {'start': 4},
    # As its patched version above.
    'HLH - Ruined Shelter': {'start': 5},
    # The scripts check the people at starts 1 to 4; the fifth is apart.
    '[Mission] Operation Spring Shield': {'start': 5},
    # "GLA Failsafe Pos Wrong" at starts 1 and 2; "GLA 00 Delay" at 3.
    'COOP USA vs GLA - Cliffs of Dover ZH': {'start': 3},
    'COOP GLA vs CHI - Call of Dragon ZH': {'start': 3},
    # Its page: "make player 8 AI Stealth"; all starts are one spot, the scripts check player7.
    'Bus Survival Island V1': {'start': 8},
}

# Army of Contracts.cs: the index of the faction in the game's PlayerTemplate.ini.
ARMIES = {
    'FactionAmerica': 2, 'FactionChina': 3, 'FactionGLA': 4, 'FactionAmericaSuperWeaponGeneral': 5,
    'FactionAmericaLaserGeneral': 6, 'FactionAmericaAirForceGeneral': 7, 'FactionChinaTankGeneral': 8,
    'FactionChinaInfantryGeneral': 9, 'FactionChinaNukeGeneral': 10, 'FactionGLAToxinGeneral': 11,
    'FactionGLADemolitionGeneral': 12, 'FactionGLAStealthGeneral': 13,
}


def scripted_side(model):
    """The index of the skirmish side with the scripts: the one with the most of them."""
    counts = {}
    for i, _, _ in model.iter_scripts():
        faction = model.sides[i].get('playerFaction') if i < len(model.sides) else None
        if faction in ARMIES:
            counts[i] = counts.get(i, 0) + 1
    if not counts:
        raise ValueError('no skirmish side has scripts')
    return max(counts, key=counts.get)


def side_conditions(model, side_name, condition):
    """The values of a condition of the side's scripts about the side itself."""
    values = set()
    for i, _, script in model.iter_scripts():
        if model.side_name(i) != side_name:
            continue
        for group in script.ors:
            for op in group:
                if op.name == condition and op.params and op.params[0].string in (side_name, '<This Player>'):
                    values.add(op.params[1].string if condition == 'SKIRMISH_PLAYER_FACTION' else op.params[1].int)
    return values


def start_outside(model, max_players):
    """The start position (from 0) that lies outside the map's borders: boundary 0 and those that scripts switch to."""
    used = {0}
    for _, _, script in model.iter_scripts():
        for op in script.all_ops():
            if op.name == 'MAP_SWITCH_BORDER' and op.params:
                used.add(op.params[0].int)
    rects = [(model.boundaries[b][0] * mapmodel.MAP_XY_FACTOR, model.boundaries[b][1] * mapmodel.MAP_XY_FACTOR)
             for b in sorted(used) if 0 <= b < len(model.boundaries)]
    outside = []
    for o in model.objects:
        name = o.get('waypointName') if o.is_waypoint else None
        found = re.fullmatch(r'Player_(\d+)_Start', name or '')
        if not found or int(found.group(1)) > max_players:
            continue
        if not any(0 <= o.x <= w and 0 <= o.y <= h for w, h in rects):
            outside.append(int(found.group(1)) - 1)
    if len(outside) != 1:
        raise ValueError(f'no start position asked by the scripts, and {len(outside)} outside the map')
    return outside[0]


def bot_of(path, max_players, hint=None):
    hint = hint or {}
    model = mapmodel.load(path)
    if 'faction' in hint:
        index = next(i for i, s in enumerate(model.sides) if s.get('playerFaction') == hint['faction'])
    else:
        index = scripted_side(model)
    side = model.sides[index]
    name, faction = side.get('playerName'), side.get('playerFaction')
    checked = side_conditions(model, name, 'SKIRMISH_PLAYER_FACTION')
    if checked - {faction[len('Faction'):]}:
        raise ValueError(f'{name} is {faction}, its scripts ask for {sorted(checked)}')
    starts = side_conditions(model, name, 'START_POSITION_IS')
    if len(starts) > 1 and 'start' not in hint:
        raise ValueError(f'{name} asks for starts {sorted(starts)}')
    if 'start' in hint:
        start = hint['start'] - 1
    else:
        start = next(iter(starts)) - 1 if starts else start_outside(model, max_players)
    slot = hint.get('slot', max_players - 1)
    if not 0 <= start < max_players:
        raise ValueError(f'start {start + 1} of {name} is not on a map of {max_players}')
    difficulty = any((s.easy, s.normal, s.hard) != (1, 1, 1)
                     for i, _, s in model.iter_scripts() if i == index)
    return {'slot': slot, 'army': ARMIES[faction], 'startPosition': start, 'team': -1, 'difficulty': difficulty}


def bot_line(bot):
    return ('    "bot": { ' + ', '.join(f'"{k}": {str(v).lower() if isinstance(v, bool) else v}' for k, v in bot.items())
            + ' }')


def with_bots(text, bots):
    """maps.json with a "bot" line in the entry of each folder of bots, its own lines kept as they are."""
    lines = text.split('\n')
    out, entry = [], None
    for line in lines:
        if line == '  {':
            entry = []
            continue
        if entry is None:
            out.append(line)
            continue
        if line in ('  }', '  },'):
            folder = next((re.fullmatch(r'    "folder": "(.*)",?', l).group(1) for l in entry
                           if re.fullmatch(r'    "folder": "(.*)",?', l)), None)
            entry = [l for l in entry if not l.startswith('    "bot":')]
            if folder in bots:
                entry[-1] = entry[-1].rstrip(',') + ','
                entry.append(bot_line(bots[folder]))
            out += ['  {'] + entry + [line]
            entry = None
            continue
        entry.append(line)
    return '\n'.join(out)


def main(argv):
    args = [a for a in argv[1:] if not a.startswith('--')]
    if len(args) != 2:
        print(__doc__)
        return 2
    folder, maps_json = args
    import json
    text = open(maps_json, encoding='utf-8').read()
    entries = {m.get('folder'): m for m in json.loads(text)}
    bots, failed = {}, 0
    for name in MAPS:
        entry = entries.get(name)
        found = glob.glob(os.path.join(glob.escape(os.path.join(folder, name)), '*.map'))
        if entry is None or not found:
            print(f'{name}: not in maps.json or no .map in {folder}')
            failed += 1
            continue
        try:
            bots[name] = bot_of(found[0], entry['maxPlayers'], HINTS.get(name))
        except ValueError as error:
            print(f'{name}: {error}')
            failed += 1
            continue
        b = bots[name]
        print(f'{entry["id"]}: slot {b["slot"] + 1}, army {b["army"]}, start {b["startPosition"] + 1}, '
              f'difficulty {"yes" if b["difficulty"] else "no"}')
    if failed:
        return 1
    result = with_bots(text, bots)
    if '--check' in argv:
        if result != text:
            print(f'{maps_json} differs: run without --check')
            return 1
        return 0
    if result != text:
        with open(maps_json, 'w', encoding='utf-8') as f:
            f.write(result)
        print(f'{maps_json}: written')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
