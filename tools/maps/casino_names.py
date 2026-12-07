"""The names of Casino - Resurrection Six v14 that carry the number of an island or of a player.

The source has six islands (k = 0..5, island k is the one of Player_<k+1>_Start) and six players (player0..5, the
slots). Every name of a family below carries an index: decode() reads it, encode() writes the name of the same
thing for another island or player of a map for n players. Everything else is one of a kind.

Roles:
  I0  the island k: BuildingCasino0, WaypointSpawnCasino0, teamCasinoP0 ...
  I1  the island k, counted from 1: Player_1_Start, Supply1, ATC1 ...
  IB  block items of an island, b of them: n = b*k + j + 1 (zSpawnNukeCannon1..4 on island 0, 5..8 on island 1)
  IA  like IB with b = 2 for the islands, and four more items of the middle after them (Avenger13..16)
  IJ  two numbers, island then item: WaypointSpawnUnitAmongCasino01 (island 0, item 1)
  P0  the player (slot) p: player0, teamplayer0, UpgradeP0 ...
"""

import re

# (pattern with {n} where the number goes, role, block size)
FAMILIES = [
    # The island casinos and their scripts.
    ('teamCasinoP{n}', 'I0', 1), ('BuildingCasino{n}', 'I0', 1), ('WaypointSpawnCasino{n}', 'I0', 1),
    ('WaypointSpawnMoneyCasino{n}', 'I0', 1), ('WaypointSpawnOilPlayer{n}', 'I0', 1),
    ('WaypointSpawnSupplyP{n}', 'I0', 1), ('WaypointSpawnUnitCasino{n}', 'I0', 1), ('OilPlayer{n}', 'I0', 1),
    ('PilotCasino{n}', 'I0', 1), ('TimerBelch{n}', 'I0', 1), ('TimerDestroyCasino{n}', 'I0', 1),
    ('TimerEnterCasino{n}', 'I0', 1), ('Player{n}Area', 'I0', 1), ('ToxinAmbushArea{n}', 'I0', 1),
    ('Infantry - Part 3 Player {n}', 'I0', 1), ('Casino{n}', 'I0', 1), ('ArrayUnitCasino{n}', 'I0', 1),
    ('SpawnCasinoTeam{n}', 'I0', 1), ('DisableDestroyCasinoTeam{n}', 'I0', 1),
    ('EnableDestroyCasinoTeam{n}', 'I0', 1), ('DisableSpawnUnitRarityNormalCasino{n}', 'I0', 1),
    ('DisableSpawnUnitRarityUncommonCasino{n}', 'I0', 1), ('DisableSpawnUnitRarityEpicCasino{n}', 'I0', 1),
    ('DisableSpawnUnitRarityLegendaryCasino{n}', 'I0', 1), ('SpawnUnitRarityNormalCasino{n}', 'I0', 1),
    ('SpawnUnitRarityUncommonCasino{n}', 'I0', 1), ('SpawnUnitRarityEpicCasino{n}', 'I0', 1),
    ('SpawnUnitRarityLegendaryCasino{n}', 'I0', 1), ('RandomRarityNormalCasino{n}', 'I0', 1),
    ('RandomRarityUncommonCasino{n}', 'I0', 1), ('RandomRarityEpicCasino{n}', 'I0', 1),
    ('RandomRarityLegendaryCasino{n}', 'I0', 1), ('DisabledCasino{n}Rarity', 'I0', 1),
    ('EnabledCasino{n}Rarity', 'I0', 1), ('EnableEnterCasino{n}', 'I0', 1), ('SpawnUnitGPSCasino{n}', 'I0', 1),
    ('CasinoBelchCondition{n}', 'I0', 1), ('CasinoBelch{n}', 'I0', 1),
    # Counted from 1.
    ('Player_{n}_Start', 'I1', 1), ('SCRIPT:Casino{n}', 'I1', 1), ('Supply{n}', 'I1', 1),
    ('SupplyCasibo{n}', 'I1', 1), ('NukeTarget{n}', 'I1', 1), ('ATC{n}', 'I1', 1), ('Medic{n}', 'I1', 1),
    ('Tower{n}', 'I1', 1), ('TowerBiba{n}', 'I1', 1), ('Jarmen{n}', 'I1', 1), ('JarmenVictim{n}', 'I1', 1),
    ('EmperorPath{n}', 'I1', 1), ('Stealth{n}', 'I1', 1), ('Intro_Stealth_Area{n}', 'I1', 1),
    ('Stealth - Part 4 - Quad {n}', 'I1', 1),
    # Blocks.
    ('zSpawnNukeCannon{n}', 'IB', 4), ('NukeCannon{n}', 'IB', 4), ('Emperor_{n}', 'IB', 4), ('SUV{n}', 'IB', 4),
    ('SUV_Target{n}', 'IB', 4), ('Secret{n}', 'IB', 4), ('zDT{n}', 'IB', 4),
    ('zSpawnCrusader{n}', 'IB', 3), ('Crusader{n}', 'IB', 3), ('zSpawnKingRaptor{n}', 'IB', 3),
    ('KingRaptor{n}', 'IB', 3), ('Quad{n}', 'IB', 3),
    ('PC_Path{n}', 'IB', 2), ('Cannon{n}', 'IB', 2), ('Aurora{n}', 'IB', 2),
    ('Avenger{n}', 'IA', 2), ('BossAurora{n}', 'IA', 2),
    # The players.
    ('player{n}', 'P0', 1), ('teamplayer{n}', 'P0', 1), ('UpgradeP{n}', 'P0', 1), ('Propaganda{n}', 'P0', 1),
    ('Barracks{n}', 'P0', 1), ('Reactor{n}', 'P0', 1), ('Patriot{n}', 'P0', 1), ('NukeReactor{n}', 'P0', 1),
    ('NukeWF{n}', 'P0', 1), ('Lose Condition - Player {n}', 'P0', 1), ('Propaganda Center - Player {n}', 'P0', 1),
    ('Propaganda Destroyed - Player {n}', 'P0', 1), ('Nuke Lose Condition - Player {n}', 'P0', 1),
    ('Nuke Propaganda Center - Player {n}', 'P0', 1), ('Nuke Propaganda Destroyed - Player {n}', 'P0', 1),
    ('General Powers R4 - Player {n}', 'P0', 1),
]

SRC_ISLANDS = 6
SRC_PLAYERS = 6


class Ref:
    """What an indexed name points at: an island item (k, j), a player p, or an item of the middle c."""
    __slots__ = ('role', 'k', 'j', 'p', 'c', 'family', 'extra')

    def __init__(self, role, family, k=None, j=0, p=None, c=None, extra=None):
        self.role, self.family, self.k, self.j, self.p, self.c, self.extra = role, family, k, j, p, c, extra

    @property
    def island(self):
        return self.role in ('I0', 'I1', 'IB', 'IA', 'IJ', 'DROP', 'SPAWN', 'DESTROY') and self.k is not None

    @property
    def player(self):
        return self.role in ('P0', 'PDOUBLE', 'PRANK') and self.p is not None

    def key(self):
        return (self.role, self.family, self.k, self.j, self.p, self.c, self.extra)

    def __repr__(self):
        return f'Ref({self.role} {self.family} k={self.k} j={self.j} p={self.p} c={self.c} {self.extra})'


_COMPILED = []
for pattern, role, block in FAMILIES:
    prefix, suffix = pattern.split('{n}')
    _COMPILED.append((re.compile('^' + re.escape(prefix) + r'(\d+)' + re.escape(suffix) + '$'), pattern, role, block))

_SPAWN_UNIT = re.compile(r'^SpawnUnit(\d+)Casino(\d+)$')
_DESTROY = re.compile(r'^DestroyCasinoTeam(\d+)Phase(\d+)$')
_DROP = re.compile(r'^SCRIPT:CasinoDrop(.+?)Player(\d+)$')
_AMONG = re.compile(r'^WaypointSpawnUnitAmongCasino(\d)(\d)$')
_NUKE_PROP = re.compile(r'^NukePropaganda(\d+)$')
_RANK = re.compile(r'^P(\d)R(\d)$')


def decode(name):
    """The Ref of an indexed name of the source, or None."""
    if not name:
        return None
    m = _SPAWN_UNIT.match(name)
    if m:
        return Ref('SPAWN', 'SpawnUnit', k=int(m.group(2)), extra=int(m.group(1)))
    m = _DESTROY.match(name)
    if m:
        return Ref('DESTROY', 'DestroyCasinoTeam', k=int(m.group(1)), extra=int(m.group(2)))
    m = _DROP.match(name)
    if m:
        return Ref('DROP', 'CasinoDrop', k=int(m.group(2)), extra=m.group(1))
    m = _AMONG.match(name)
    if m:
        return Ref('IJ', 'WaypointSpawnUnitAmongCasino', k=int(m.group(1)), j=int(m.group(2)))
    m = _NUKE_PROP.match(name)
    if m:
        digits = m.group(1)
        if len(digits) == 2 and digits[0] == digits[1]:
            return Ref('PDOUBLE', 'NukePropaganda', p=int(digits[0]))
        return Ref('P0', 'NukePropaganda{n}', p=int(digits))
    m = _RANK.match(name)
    if m:
        return Ref('PRANK', 'P{p}R{r}', p=int(m.group(1)), extra=int(m.group(2)))
    for rx, pattern, role, block in _COMPILED:
        m = rx.match(name)
        if not m:
            continue
        v = int(m.group(1))
        if role == 'I0':
            return Ref(role, pattern, k=v)
        if role == 'I1':
            return Ref(role, pattern, k=v - 1)
        if role == 'IB':
            return Ref(role, pattern, k=(v - 1) // block, j=(v - 1) % block, extra=block)
        if role == 'IA':
            if v <= block * SRC_ISLANDS:
                return Ref(role, pattern, k=(v - 1) // block, j=(v - 1) % block, extra=block)
            return Ref(role, pattern, c=v - block * SRC_ISLANDS - 1, extra=block)
        if role == 'P0':
            return Ref(role, pattern, p=v)
    return None


def encode(ref, n, legacy=False):
    """The name of ref's thing on a map of n islands. legacy keeps the source's spellings where a new one avoids
    names that would read the same for two things on a larger map."""
    role = ref.role
    if role == 'SPAWN':
        return f'SpawnUnit{ref.extra}Casino{ref.k}'
    if role == 'DESTROY':
        return f'DestroyCasinoTeam{ref.k}Phase{ref.extra}'
    if role == 'DROP':
        return f'SCRIPT:CasinoDrop{ref.extra}Player{ref.k}'
    if role == 'IJ':
        return f'WaypointSpawnUnitAmongCasino{ref.k}{ref.j}' if legacy else f'WaypointSpawnUnitAmongCasino{ref.k}_{ref.j}'
    if role == 'PDOUBLE':
        return f'NukePropaganda{ref.p}{ref.p}' if legacy else f'NukePropagandaB{ref.p}'
    if role == 'PRANK':
        return f'P{ref.p}R{ref.extra}'
    pattern = ref.family
    if role == 'I0':
        return pattern.replace('{n}', str(ref.k))
    if role == 'I1':
        return pattern.replace('{n}', str(ref.k + 1))
    if role == 'IB':
        return pattern.replace('{n}', str(ref.extra * ref.k + ref.j + 1))
    if role == 'IA':
        if ref.c is None:
            return pattern.replace('{n}', str(ref.extra * ref.k + ref.j + 1))
        return pattern.replace('{n}', str(ref.extra * n + ref.c + 1))
    if role == 'P0':
        return pattern.replace('{n}', str(ref.p))
    raise ValueError(ref)


def moved(ref, k=None, p=None):
    """The same Ref for another island or player."""
    r = Ref(ref.role, ref.family, ref.k, ref.j, ref.p, ref.c, ref.extra)
    if k is not None and ref.k is not None:
        r.k = k
    if p is not None and ref.p is not None:
        r.p = p
    return r
