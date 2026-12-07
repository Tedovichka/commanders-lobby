"""The scripts of a Casino ring map, made from those of Casino - Resurrection Six v14.

The source repeats its scripts for each of its six islands and six players. Here every such repetition is made for n:
- a script or group named for island 0 or player 0 (Casino0, SpawnUnit3Casino0, Lose Condition - Player 0) is the
  template of the others, which are made from it for every island or player of the larger map;
- in the other scripts, a run of actions or conditions that differ only in the island or the player they name (the
  24 nuke cannons of the intro, the six PLAYER_SCIENCE_AVAILABILITY of a science) is made for every island or player,
  from its members for island 0 or player 0, where it covers at least four of the six.
casino_names says which numbers in names are islands and players.

What the source does by a pair of island and player, or for its one middle casino, is written anew:
- an island belongs to the player who starts there. The source gave each island a side of its own (CasinoP0..5) and
  handed its team to that player; a network game keeps only the sides of the civilian faction, and for 32 islands
  those sides and the players would pass the engine's 64. Here one side, CasinoStage, receives what an island's
  casino makes, and in the same action gives it to the island's player (PLAYER_TRANSFER_OWNERSHIP_PLAYER in the
  subroutine GiveIsland<k>); at the start BindIslands finds each island's player with START_POSITION_IS and enables
  that player's script in each such subroutine, the group of the player's casino entry and belch, and the island
  of the player's wins in the middle casinos;
- there are m middle casinos, each on its plaza, with its own timer, and six oil derricks around each plaza;
- the timers of the island casinos are not shown: the server shows the scripts' timers to everybody, and dozens of
  them would fill the screen.
The intros keep their actors on CasinoP0, the source's side of the intro.

The source's easter eggs are left out, with their corners (casino_objects): the corners' groups (EGG_GROUPS), among
them the docks' particle cannons that fire at the carrier; the chain of Chaos, whose four heroes and airliner end in
the Aurora made buildable for everybody; the rainbow of the toxin facility's worker; and the trigger that removed the
corners once infantry came near (EGG_SCRIPTS). Actions of the other scripts that name a thing or a script left out
go as well (the docks' cannons in Setup Scripts, the particle cannons' intro enabling Chaos); a condition that names
one is an error.

legacy=True makes the source's own scripts back for its six islands (no new binding, the source's spellings), so that
the expansion can be checked against them (self_check).
"""

import os
import sys
from collections import OrderedDict

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import casino_names as cn  # noqa: E402
from mapmodel import Group, Op, Param, Script  # noqa: E402

NAME_TYPES = {'SCRIPT', 'TEAM', 'COUNTER', 'FLAG', 'WAYPOINT', 'TRIGGER_AREA', 'SIDE', 'SCRIPT_SUBROUTINE', 'UNIT',
              'WAYPOINT_PATH', 'LOCALIZED_TEXT', 'TEXT_STRING', 'REVEALNAME', 'BRIDGE'}
STAGE_SIDE, STAGE_TEAM = 'CasinoStage', 'teamCasinoStage'
ACTOR_TEAM = 'teamCasinoP0'
RUN_MIN_COVER = 4
EGG_GROUPS = {'Toxin Facility Scripts', 'WTF Area Scripts', 'GPS Scrambler Station Scripts', 'Docks Scripts'}
EGG_SCRIPTS = {'Rainbow Red', 'Rainbow Orange', 'Rainbow Yellow', 'Rainbow Green', 'Rainbow Cyan', 'Rainbow Blue',
               'Rainbow Purple', 'Basic Infantry Object List', 'Remove Corners Trigger', 'Remove Corners',
               'Chaos - Part 1', 'Kill Jarmen', 'Kill Burton', 'Kill Lotus', 'Kill CIA', 'Chaos - Part 2',
               'Chaos - Part 3'}
EGG_PARAM_TYPES = {'UNIT', 'WAYPOINT', 'WAYPOINT_PATH', 'TRIGGER_AREA'}


def P(type_name, value=None):
    return Param.of(type_name, value)


def act(name, *params):
    return Op.action(name, *params)


def cond(name, *params):
    return Op.condition(name, *params)


def script(name, ors=None, actions=None, false_actions=None, active=1, one_shot=1, comment=''):
    s = Script(name, active=active, one_shot=one_shot, comment=comment)
    s.ors = ors if ors is not None else [[cond('CONDITION_TRUE')]]
    s.actions = actions or []
    s.false_actions = false_actions or []
    return s


class ScriptBuilder:
    def __init__(self, src, n, mids, legacy=False, title=None, dropped=()):
        """dropped: names of the source's things the map leaves out (casino_objects.Placer.dropped)."""
        self.src, self.n, self.mids, self.legacy = src, n, mids, legacy
        self.title = title
        self.dropped = set(dropped)
        self.notes = []
        self.actor_teams = False
        self.op_names = {}
        for _, _, s in src.iter_scripts():
            for op in s.all_ops():
                self.op_names.setdefault((op.chunk == 'Condition', op.name), (op.type, op.version))

    # ------------------------------------------------------------------ names
    def ref(self, p):
        if p.type_name not in NAME_TYPES or not p.string:
            return None
        if self.actor_teams and p.type_name == 'TEAM' and p.string.startswith('teamCasinoP'):
            return None     # an intro's actors are all on CasinoP0, whatever island they play on
        if p.type_name == 'TEXT_STRING' and not p.string.startswith('SCRIPT:'):
            return None
        return cn.decode(p.string)

    def recode(self, op, k_from=None, k_to=None, p_from=None, p_to=None):
        """A copy of op with every indexed name spelled for the larger map, island k_from moved to k_to and player
        p_from to p_to."""
        c = op.copy()
        for p in c.params:
            r = self.ref(p)
            if r is None:
                continue
            if r.island and k_from is not None and r.k == k_from:
                r = cn.moved(r, k=k_to)
            if r.player and p_from is not None and r.p == p_from:
                r = cn.moved(r, p=p_to)
            p.string = cn.encode(r, self.n, self.legacy)
        return c

    def index(self, op):
        """('I', k) or ('P', p) for an op that names one island or one player, None for none, 'mixed' else."""
        ks, ps = set(), set()
        for p in op.params:
            r = self.ref(p)
            if r is None:
                continue
            if r.island:
                ks.add(r.k)
            elif r.player:
                ps.add(r.p)
        if not ks and not ps:
            return None
        if len(ks) == 1 and not ps:
            return ('I', ks.pop())
        if len(ps) == 1 and not ks:
            return ('P', ps.pop())
        return 'mixed'

    def signature(self, op):
        parts = [op.chunk, op.name]
        for p in op.params:
            r = self.ref(p)
            if r is None and self.actor_teams and p.type_name == 'TEAM' and p.string.startswith('teamCasinoP'):
                parts.append(('TEAM', 'the actor'))
            elif r is None:
                parts.append(p.key())
            elif r.c is not None:     # an item of the middle (Avenger13..16) is one of a kind
                parts.append((p.type, r.role, r.family, 'middle', r.c))
            else:
                parts.append((p.type, r.role, r.family, r.extra if r.role in ('SPAWN', 'DESTROY', 'DROP', 'PRANK') else None))
        return tuple(parts)

    # ------------------------------------------------------------------ runs
    def expand_items(self, items, sig_of, index_of, make):
        """items: ops or AND lists. Runs of items with one signature that name islands (or players) 0.. are made
        for every island (player) from their members for 0; the rest are copied, names respelled."""
        groups = OrderedDict()
        slots = []
        for pos, item in enumerate(items):
            idx = index_of(item)
            if idx is None or idx == 'mixed':
                slots.append(('one', item))
                continue
            key = (sig_of(item), idx[0])
            if key not in groups:
                groups[key] = []
                slots.append(('run', key))
            groups[key].append((idx[1], item))
        out = []
        for kind, value in slots:
            if kind == 'one':
                out.append(make(value, None, None, None))
                continue
            members = groups[value]
            dim = value[1]
            covered = {v for v, _ in members}
            total = cn.SRC_ISLANDS if dim == 'I' else cn.SRC_PLAYERS
            if 0 in covered and (len(covered) >= RUN_MIN_COVER or len(covered) == total):
                templates = [item for v, item in members if v == 0]
                order = [v for v, _ in members]
                first = []
                for v in order:
                    if v not in first:
                        first.append(v)
                descending = first == sorted(first, reverse=True) and len(first) > 1
                targets = list(range(self.n))
                if descending:
                    targets.reverse()
                for t in targets:
                    for item in templates:
                        out.append(make(item, dim, 0, t))
            else:
                for v, item in members:
                    out.append(make(item, None, None, None))
        return out

    def expand_ops(self, ops):
        def make(op, dim, frm, to):
            if dim == 'I':
                return self.recode(op, k_from=frm, k_to=to)
            if dim == 'P':
                return self.recode(op, p_from=frm, p_to=to)
            return self.recode(op)
        return self.expand_items(ops, self.signature, self.index, make)

    def expand_ors(self, ors):
        def clause_sig(clause):
            return tuple(sorted((self.signature(c) for c in clause), key=repr))

        def clause_index(clause):
            idxs = {self.index(c) for c in clause} - {None}
            if not idxs:
                return None
            if len(idxs) == 1:
                return idxs.pop()
            return 'mixed'

        def make(clause, dim, frm, to):
            if dim == 'I':
                return [self.recode(c, k_from=frm, k_to=to) for c in clause]
            if dim == 'P':
                return [self.recode(c, p_from=frm, p_to=to) for c in clause]
            return self.expand_ops(clause)
        return self.expand_items(ors, clause_sig, clause_index, make)

    def expand_script(self, s):
        c = s.copy()
        c.ors = self.expand_ors(s.ors)
        c.actions = self.expand_ops(s.actions)
        c.false_actions = self.expand_ops(s.false_actions)
        c.order = None
        return c

    def moved_script(self, s, k=None, p=None):
        """A copy of a template script for island k or player p (from island 0, player 0)."""
        c = s.copy()
        kf, pf = (0, None) if k is not None else (None, 0)
        c.ors = [[self.recode(x, k_from=kf, k_to=k, p_from=pf, p_to=p) for x in g] for g in s.ors]
        c.actions = [self.recode(x, k_from=kf, k_to=k, p_from=pf, p_to=p) for x in s.actions]
        c.false_actions = [self.recode(x, k_from=kf, k_to=k, p_from=pf, p_to=p) for x in s.false_actions]
        r = cn.decode(s.name)
        c.name = cn.encode(cn.moved(r, k=k, p=p), self.n, self.legacy) if r is not None else s.name
        c.order = None
        # Within the copy, runs of the other kind (players in an island's script) are made for n as well.
        return self.expand_script(c)

    # ------------------------------------------------------------------ building
    def build(self):
        """The script list of PlyrCivilian for the larger map."""
        civ = [i for i, s in enumerate(self.src.sides) if s.get('playerName') == 'PlyrCivilian'][0]
        out = []
        binding_done = False
        egg_scripts = set(EGG_SCRIPTS)
        for item in self.src.script_lists[civ].items:
            if not isinstance(item, Script) and item.name in EGG_GROUPS:
                egg_scripts.update(s.name for s in item.scripts)
        for item in self.src.script_lists[civ].items:
            if isinstance(item, Script):
                out.extend(self.script_item(item, None))
                continue
            g = item
            if not self.legacy and g.name in EGG_GROUPS:
                continue
            r = cn.decode(g.name)
            if g.name.startswith('TransferTeamToPlayer'):
                if self.legacy:
                    out.append(g.copy())
                elif not binding_done:
                    out.extend(self.binding_groups())
                    binding_done = True
                continue
            handler = None if self.legacy else getattr(self, 'group_' + g.name.replace(' ', '_').replace('-', '_'), None)
            if handler is not None:
                out.extend(handler(g))
                continue
            if r is not None and r.island:
                if r.k != 0:
                    continue
                for k in range(self.n):
                    ng = Group(cn.encode(cn.moved(r, k=k), self.n, self.legacy), g.active, g.subroutine, g.version)
                    for s in g.scripts:
                        ng.scripts.extend(self.island_group_script(g.name, s, k))
                    out.append(ng)
                continue
            ng = Group(g.name, g.active, g.subroutine, g.version)
            self.actor_teams = not self.legacy and g.name.startswith('Intro - ') and g.name != 'Intro - Main Scripts'
            for s in g.scripts:
                ng.scripts.extend(self.script_item(s, g.name))
            self.actor_teams = False
            out.append(ng)
        if not self.legacy:
            out = self.without_eggs(out, egg_scripts)
            out = self.post_process(out)
        return out

    def without_eggs(self, items, egg_scripts):
        """The actions that name a thing or a script left out go; a condition that names one is an error."""
        def names_egg(op):
            return any(p.type_name in EGG_PARAM_TYPES and p.string in self.dropped or
                       p.type_name in ('SCRIPT', 'SCRIPT_SUBROUTINE') and p.string in egg_scripts for p in op.params)
        for item in items:
            for s in (item.scripts if isinstance(item, Group) else [item]):
                for clause in s.ors:
                    for op in clause:
                        if names_egg(op):
                            raise ValueError(f'{s.name}: a condition names an easter egg left out: {op.text()}')
                left = 0
                for lst in ('actions', 'false_actions'):
                    ops = [op for op in getattr(s, lst) if not names_egg(op)]
                    left += len(getattr(s, lst)) - len(ops)
                    setattr(s, lst, ops)
                if left:
                    self.notes.append(f'{s.name}: {left} actions that name easter eggs left out')
        return items

    def island_group_script(self, group, s, k):
        """A script of an island's group (Casino0, ArrayUnitCasino0, SpawnCasinoTeam0) for island k."""
        if not self.legacy and group == 'Casino0':
            if s.name.startswith('EnterTheCasino0Player'):
                return []        # in the island's owner group
            if s.name == 'EnableEnterCasino0':
                return [script(f'EnableEnterCasino{k}', actions=[
                    act('ENABLE_SCRIPT', P('SCRIPT', f'EnterTheCasino{k}Player{p}')) for p in range(self.n)],
                    active=s.active, one_shot=s.one_shot)]
        r = cn.decode(s.name)
        if r is not None and r.island and r.k != 0:
            return []
        return [self.moved_script(s, k=k)]

    def script_item(self, s, group):
        """A script outside the islands' groups: a template of islands or players, a handled one, or global."""
        if not self.legacy:
            if s.name in EGG_SCRIPTS:
                return []
            handler = getattr(self, 'script_' + s.name.replace(' ', '_').replace('-', '_').replace("'", ''), None)
            if handler is not None:
                return handler(s)
        r = cn.decode(s.name)
        if r is not None and r.island:
            if r.k != 0:
                return []
            return [self.moved_script(s, k=k) for k in range(self.n)]
        if r is not None and r.player:
            if r.p != 0:
                return []
            return [self.moved_script(s, p=p) for p in range(self.n)]
        return [self.expand_script(s)]

    # ------------------------------------------------------------------ the island's player
    def binding_groups(self):
        n = self.n
        bind = Group('BindIslands', 1, 1)
        for k in range(n):
            for p in range(n):
                bind.scripts.append(script(f'Bind{k}To{p}', [[cond('START_POSITION_IS', P('SIDE', f'player{p}'), P('INT', k + 1))]], [
                    act('SET_FLAG', P('FLAG', f'Owned{k}'), P('BOOLEAN', 1)),
                    act('ENABLE_SCRIPT', P('SCRIPT', f'Give{k}To{p}')),
                    act('ENABLE_SCRIPT', P('SCRIPT', f'Island{k}Owner{p}')),
                    act('ENABLE_SCRIPT', P('SCRIPT', f'BossWin{p}Island{k}')),
                ], one_shot=0))
            bind.scripts.append(script(f'Unowned{k}', [[cond('START_POSITION_IS', P('SIDE', f'player{p}'), P('INT', k + 1))] for p in range(n)],
                                       [], [act('ENABLE_SCRIPT', P('SCRIPT', f'Give{k}ToCivilian'))], one_shot=0))
        for s in bind.scripts:
            s.false_actions = [Op('ScriptActionFalse', a.version, a.type, a.name, a.params) for a in s.false_actions]
        out = [bind]
        for k in range(n):
            give = Group(f'GiveIsland{k}', 1, 1)
            for p in range(n):
                give.scripts.append(script(f'Give{k}To{p}', actions=[
                    act('PLAYER_TRANSFER_OWNERSHIP_PLAYER', P('SIDE', STAGE_SIDE), P('SIDE', f'player{p}'))], active=0, one_shot=0))
            give.scripts.append(script(f'Give{k}ToCivilian', actions=[
                act('PLAYER_TRANSFER_OWNERSHIP_PLAYER', P('SIDE', STAGE_SIDE), P('SIDE', 'PlyrCivilian'))], active=0, one_shot=0))
            out.append(give)
        for p in range(n):
            win = Group(f'BossWin{p}', 1, 1)
            for k in range(n):
                win.scripts.append(script(f'BossWin{p}Island{k}', actions=[
                    act('ENABLE_SCRIPT', P('SCRIPT', f'EnabledCasino{k}Rarity'))], active=0, one_shot=0))
            out.append(win)
        for k in range(n):
            for p in range(n):
                owner = Group(f'Island{k}Owner{p}', 0, 0)
                owner.scripts.append(script(f'EnterTheCasino{k}Player{p}', [[
                    cond('BUILDING_ENTERED_BY_PLAYER', P('SIDE', f'player{p}'), P('UNIT', f'BuildingCasino{k}'))]], [
                    act('ENABLE_SCRIPT', P('SCRIPT', f'EnabledCasino{k}Rarity')),
                    act('NAMED_DELETE', P('UNIT', f'BuildingCasino{k}'))], active=0, one_shot=1))
                owner.scripts.append(script(f'CasinoBelchCondition{k}Player{p}', [[
                    cond('BUILDING_ENTERED_BY_PLAYER', P('SIDE', f'player{p}'), P('UNIT', f'BuildingCasino{k}'))]], [
                    self.src_op('SET_TIMER', P('COUNTER', f'TimerBelch{k}'), P('INT', 10)),
                    act('ENABLE_SCRIPT', P('SCRIPT', f'CasinoBelch{k}'))], active=1, one_shot=1))
                out.append(owner)
        return out

    def src_op(self, name, *params, condition=False, false=False):
        """An op of a kind the source uses, with its type number and version."""
        t, v = self.op_names[(condition, name)]
        chunk = 'Condition' if condition else ('ScriptActionFalse' if false else 'ScriptAction')
        return Op(chunk, v, t, name, list(params))

    # ------------------------------------------------------------------ handled groups
    def group_BEGIN(self, g):
        n, m = self.n, self.mids
        ng = Group(g.name, g.active, g.subroutine, g.version)
        for s in g.scripts:
            if s.name == 'BeginScripts':
                c = s.copy()
                c.order = None
                acts = []
                for a in s.actions:
                    counter = a.params[0].string
                    if counter == 'TimerDestroyCasinoBoss':
                        for j in range(m):
                            x = a.copy()
                            x.params[0].string = f'TimerDestroyCasinoBoss{j + 1}'
                            acts.append(x)
                    elif counter.startswith('TimerEnterCasino') and counter != 'TimerEnterCasino':
                        continue     # set and never read
                    elif counter == 'TimerDestroyCasino0':
                        for k in range(n):
                            acts.append(self.recode(a, k_from=0, k_to=k))
                    elif counter.startswith('TimerDestroyCasino'):
                        continue
                    else:
                        acts.append(a.copy())
                c.actions = acts
                ng.scripts.append(c)
            elif s.name == 'ShowTimerP':
                for j in range(m):
                    ng.scripts.append(script(f'ShowTimerMiddle{j + 1}', [[self.src_op('TIMER_EXPIRED', P('COUNTER', 'TimerStart'), condition=True)]], [
                        act('DISPLAY_COUNTDOWN_TIMER', P('COUNTER', f'TimerDestroyCasinoBoss{j + 1}'), P('LOCALIZED_TEXT', f'SCRIPT:CasinoMiddle{j + 1}'))]))
            elif s.name.startswith('ShowTimerP'):
                continue     # the island timers are not shown
            elif s.name == 'CounterSet':
                c = s.copy()
                c.order = None
                c.actions = [a.copy() for a in s.actions if not a.params[0].string.startswith('CountrPosition')]
                ng.scripts.append(c)
            else:
                ng.scripts.extend(self.script_item(s, g.name))
        return [ng]

    def group_SpawnCasinoTeam(self, g):
        ng = Group(g.name, g.active, g.subroutine, g.version)
        for s in g.scripts:
            if s.name == 'SpawnCasinoBoss':
                ng.scripts.extend(self.for_middles(s))
            elif s.name == 'SpawnCasinoTeam0':
                for k in range(self.n):
                    ng.scripts.append(script(f'SpawnCasinoTeam{k}', [[
                        cond('FLAG', P('FLAG', f'Owned{k}'), P('BOOLEAN', 1)),
                        cond('TIMER_EXPIRED', P('COUNTER', f'TimerDestroyCasino{k}'))]], [
                        act('CREATE_NAMED_ON_TEAM_AT_WAYPOINT', P('UNIT', f'BuildingCasino{k}'), P('OBJECT_TYPE', 'AsianNightClub'),
                            P('TEAM', f'teamCasinoP{k}'), P('WAYPOINT', f'WaypointSpawnCasino{k}')),
                        self.src_op('SOUND_PLAY_NAMED', P('TEXT_STRING', 'OverlordExpansion'), P('UNIT', f'BuildingCasino{k}')),
                        act('ENABLE_SCRIPT', P('SCRIPT', f'EnableDestroyCasinoTeam{k}'))], active=s.active, one_shot=s.one_shot))
            elif s.name.startswith('SpawnCasinoTeam'):
                continue
            else:
                ng.scripts.extend(self.script_item(s, g.name))
        return [ng]

    def middle_names(self, j):
        return {'BuildingCasinoBoss': f'BuildingCasinoBoss{j + 1}', 'TimerDestroyCasinoBoss': f'TimerDestroyCasinoBoss{j + 1}',
                'SDI': f'SDI{j + 1}', 'WaypointSpawnZenter': f'WaypointSpawnMiddleCasino{j + 1}',
                'SCRIPT:CasinoMiddle': f'SCRIPT:CasinoMiddle{j + 1}', 'SpawnCasinoBoss': f'SpawnCasinoBoss{j + 1}',
                'EnableDestroyCasinoBoss': f'EnableDestroyCasinoBoss{j + 1}', 'DisableDestroyCasinoBoss': f'DisableDestroyCasinoBoss{j + 1}',
                **{f'DestroyCasinoBossPhase{ph}': f'DestroyCasinoBoss{j + 1}Phase{ph}' for ph in range(4)}}

    def for_middles(self, s):
        out = []
        for j in range(self.mids):
            names = self.middle_names(j)
            c = self.expand_script(s)
            c.name = names.get(s.name, s.name)
            for op in c.all_ops():
                for p in op.params:
                    if p.string in names:
                        p.string = names[p.string]
            out.append(c)
        return out

    def group_SpawnCasinoBoss(self, g):
        out = []
        for j in range(self.mids):
            names = self.middle_names(j)
            ng = Group(names['SpawnCasinoBoss'], g.active, g.subroutine, g.version)
            for s in g.scripts:
                c = self.expand_script(s)
                c.name = names.get(s.name, s.name)
                for op in c.all_ops():
                    for p in op.params:
                        if p.string in names:
                            p.string = names[p.string]
                ng.scripts.append(c)
            out.append(ng)
        return out

    def group_CasinoBoss(self, g):
        n, m = self.n, self.mids
        ng = Group(g.name, g.active, g.subroutine, g.version)
        first = [s for s in g.scripts if s.name == 'EnableEnterCasinoBoss'][0]
        ng.scripts.append(script('EnableEnterCasinoBoss', actions=[
            act('ENABLE_SCRIPT', P('SCRIPT', f'EnterCasinoBoss{j + 1}Player{p}')) for j in range(m) for p in range(n)],
            active=first.active, one_shot=first.one_shot))
        for j in range(m):
            for p in range(n):
                ng.scripts.append(script(f'EnterCasinoBoss{j + 1}Player{p}', [[
                    cond('BUILDING_ENTERED_BY_PLAYER', P('SIDE', f'player{p}'), P('UNIT', f'BuildingCasinoBoss{j + 1}'))]], [
                    act('CALL_SUBROUTINE', P('SCRIPT_SUBROUTINE', f'BossWin{p}')),
                    act('NAMED_DELETE', P('UNIT', f'BuildingCasinoBoss{j + 1}')),
                    act('SET_COUNTER', P('COUNTER', 'CounterEnterCasinoBoss'), P('INT', 2))], active=0, one_shot=1))
        return [ng]

    def group_BelchCasino(self, g):
        ng = Group(g.name, g.active, g.subroutine, g.version)
        for k in range(self.n):
            ng.scripts.append(script(f'CasinoBelch{k}', [[cond('TIMER_EXPIRED', P('COUNTER', f'TimerBelch{k}'))]], [
                self.src_op('EXIT_SPECIFIC_BUILDING', P('UNIT', f'BuildingCasino{k}'))] + [
                act('ENABLE_SCRIPT', P('SCRIPT', f'CasinoBelchCondition{k}Player{p}')) for p in range(self.n)], active=1, one_shot=1))
        return [ng]

    def group_Oil(self, g):
        """The oil derricks: on every island, and around every plaza where the source has them around its middle
        (cycle 0 the even six, cycle 2 the odd ones), the first 150 seconds on the spot of each middle casino."""
        m = self.mids
        ng = Group(g.name, g.active, g.subroutine, g.version)

        def middle_oils(op):
            """An op on the source's derricks of the middle, made for every plaza."""
            names = [p.string for p in op.params]
            out = []
            if 'OilMid' in names or 'WaypointSpawnZenter' in names:
                for j in range(m):
                    c = op.copy()
                    for p in c.params:
                        if p.string == 'OilMid':
                            p.string = f'OilMid{j + 1}'
                        elif p.string == 'WaypointSpawnZenter':
                            p.string = f'WaypointSpawnMiddleCasino{j + 1}'
                    out.append(c)
                return out
            if any(s.startswith('OilAmong') or s.startswith('WaypointSpawnOilAmong') for s in names):
                for j in range(m):
                    c = op.copy()
                    for p in c.params:
                        if p.string.startswith('OilAmong'):
                            p.string = f'OilMiddle{j + 1}_{p.string[len("OilAmong"):]}'
                        elif p.string.startswith('WaypointSpawnOilAmong'):
                            p.string = f'WaypointSpawnOilMiddle{j + 1}_{p.string[len("WaypointSpawnOilAmong"):]}'
                    out.append(c)
                return out
            return None

        for s in g.scripts:
            c = s.copy()
            c.order = None
            acts = []
            for a in s.actions:
                mo = middle_oils(a)
                acts.extend(mo if mo is not None else [a])
            # The derricks of the plazas name no island; the islands' runs (OilPlayer0..5) are made for n.
            c.actions = self.expand_ops(acts)
            c.ors = self.expand_ors(s.ors)
            ng.scripts.append(c)
        return [ng]

    # ------------------------------------------------------------------ handled scripts
    def script_Intro___Part_1(self, s):
        c = self.expand_script(s)
        for op in c.actions:
            for p in op.params:
                if p.string == 'Resurrection Six - Casino by Haubibban & cetx':
                    p.string = self.title
        return [c]

    def script_Intro___Part_3(self, s):
        c = self.expand_script(s)
        for op in c.actions:
            for p in op.params:
                if p.string.startswith('Secondary Economy is available only when'):
                    p.string = "Secondary Economy is available only when there're Oil Derricks in the middle!"
        return [c]

    def script_Map_Reveal(self, s):
        tmpl = s.actions[0]
        acts = []
        for k in range(self.n):
            for p in range(self.n):
                a = tmpl.copy()
                a.params[0].string = f'Player_{k + 1}_Start'
                a.params[2].string = f'player{p}'
                a.params[3].string = f'Reveal{k}_{p}'
                acts.append(a)
        c = s.copy()
        c.order = None
        c.actions = acts
        return [c]

    def script_Map_Shroud(self, s):
        tmpl = s.actions[0]
        acts = []
        for k in range(self.n):
            for p in range(self.n):
                a = tmpl.copy()
                a.params[0].string = f'Reveal{k}_{p}'
                acts.append(a)
        c = s.copy()
        c.order = None
        c.actions = acts
        return [c]

    def script_Enable_Transfer(self, s):
        c = self.expand_script(s)
        c.actions = [act('CALL_SUBROUTINE', P('SCRIPT_SUBROUTINE', 'BindIslands'))]
        return [c]

    def script_King_Raptors___Part_5(self, s):
        """The source makes the players' starting units destructible again only for player 0."""
        c = self.expand_script(s)
        acts = []
        for a in c.actions:
            if a.name == 'TEAM_AFFECT_OBJECT_PANEL_FLAGS' and a.params[0].string == 'teamplayer0':
                for p in range(self.n):
                    acts.append(self.recode(a, p_from=0, p_to=p))
                self.notes.append('King Raptors - Part 5 makes every player destructible again, not only player 0')
            else:
                acts.append(a)
        c.actions = acts
        return [c]

    def script_Stealth___Part_5(self, s):
        c = self.expand_script(s)
        for g in c.ors:
            for op in g:
                if op.name == 'COUNTER' and op.params[0].string == 'Stealth Intro':
                    op.params[2].int = self.n
        return [c]

    def script_Infantry___Part_4(self, s):
        """The rebels walk to the middle, which is far on a larger map: at most 20 seconds."""
        c = self.expand_script(s)
        c.actions.append(self.src_op('SET_MILLISECOND_TIMER', P('COUNTER', 'Infantry Timer 3'), P('REAL', 20.0)))
        return [c]

    def script_Infantry___Part_5(self, s):
        c = self.expand_script(s)
        c.ors.append([self.src_op('TIMER_EXPIRED', P('COUNTER', 'Infantry Timer 3'), condition=True)])
        return [c]

    # ------------------------------------------------------------------ after
    def post_process(self, items):
        """Intro actors on CasinoP0; what the islands' casinos make goes to CasinoStage and on to the island's player;
        no timers of the island casinos on the screen."""
        for item in items:
            group = item.name if isinstance(item, Group) else ''
            scripts = item.scripts if isinstance(item, Group) else [item]
            for s in scripts:
                for lst in ('actions', 'false_actions'):
                    ops = getattr(s, lst)
                    ops = [op for op in ops if not self.island_timer_ui(op)]
                    if group.startswith('Intro - ') and group != 'Intro - Main Scripts':
                        for op in ops:
                            for p in op.params:
                                if p.type_name == 'TEAM' and cn.decode(p.string) is not None and p.string.startswith('teamCasinoP'):
                                    p.string = ACTOR_TEAM
                    else:
                        ops = self.staged(ops)
                    setattr(s, lst, ops)
                s.order = None
        return items

    def island_timer_ui(self, op):
        if op.name in ('DISPLAY_COUNTDOWN_TIMER', 'HIDE_COUNTDOWN_TIMER'):
            r = cn.decode(op.params[0].string)
            return r is not None and r.family == 'TimerDestroyCasino{n}'
        return False

    def staged(self, ops):
        out = []
        pending = None
        for op in ops:
            team = None
            if op.name in ('CREATE_NAMED_ON_TEAM_AT_WAYPOINT', 'CREATE_UNNAMED_ON_TEAM_AT_WAYPOINT'):
                for p in op.params:
                    if p.type_name == 'TEAM' and p.string.startswith('teamCasinoP'):
                        r = cn.decode(p.string)
                        team = r.k
                        p.string = STAGE_TEAM
            if pending is not None and team != pending:
                out.append(act('CALL_SUBROUTINE', P('SCRIPT_SUBROUTINE', f'GiveIsland{pending}')))
                pending = None
            out.append(op)
            if team is not None:
                pending = team
        if pending is not None:
            out.append(act('CALL_SUBROUTINE', P('SCRIPT_SUBROUTINE', f'GiveIsland{pending}')))
        for op in out:
            for p in op.params:
                if p.type_name == 'TEAM' and p.string.startswith('teamCasinoP') and p.string != ACTOR_TEAM:
                    raise ValueError(f'an island team left outside the intros: {op.text()}')
        return out


def self_check(src):
    """The source's scripts made back for its six islands from the templates: the differences, by script name."""
    b = ScriptBuilder(src, cn.SRC_ISLANDS, 1, legacy=True)
    made = {}
    for item in b.build():
        for s in (item.scripts if isinstance(item, Group) else [item]):
            made.setdefault(s.name, []).append(s)
    civ = [i for i, s in enumerate(src.sides) if s.get('playerName') == 'PlyrCivilian'][0]
    diffs = []
    count = 0
    for item in src.script_lists[civ].items:
        for s in (item.scripts if isinstance(item, Group) else [item]):
            count += 1
            got = made.get(s.name)
            if not got:
                diffs.append((s.name, 'missing'))
                continue
            if got[0].key() != s.key():
                diffs.append((s.name, describe_diff(s, got[0])))
    return count, diffs


def describe_diff(a, b):
    def ops(s):
        return ([f'IF {c.text()}' for g in s.ors for c in g], [x.text() for x in s.actions], [x.text() for x in s.false_actions])
    oa, ob = ops(a), ops(b)
    for label, x, y in zip(('conditions', 'actions', 'false actions'), oa, ob):
        if x != y:
            if sorted(x) == sorted(y):
                return f'{label} in another order'
            only_a = [t for t in x if t not in y]
            only_b = [t for t in y if t not in x]
            return f'{label}: source has {only_a[:2]} ... made {only_b[:2]} ... ({len(x)} vs {len(y)})'
    return 'flags or names'
