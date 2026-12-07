#!/usr/bin/env python3
"""The data of the hotkey editor of the settings page (web/src/ui/HotkeyEditor.tsx): the command sets of the factions and
their generals with the label of each button of the control bar, the English text of each label, and the keys of the
schemes of the engine (its tools/hotkey-schemes/*.json).

  make-hotkey-data.py <generals.csf> <CommandButton.ini> <CommandSet.ini> <hotkey-schemes dir> <out.json>

The csf and the INI files are those of the Community Patch (600_900_SuperPatch_CoreLangEnglish.big and _CoreINI.big:
Data/English/generals.csf, Data/INI/CommandButton.ini, Data/INI/CommandSet.ini).
"""
import json
import re
import struct
import sys

csf_path, buttons_path, sets_path, schemes_dir, out_path = sys.argv[1:6]


def read_csf(path):
    d = open(path, 'rb').read()
    _, nlab, _, _, _ = struct.unpack_from('<5I', d, 4)
    pos, out = 24, {}
    for _ in range(nlab):
        _, cnt, ln = struct.unpack_from('<4sII', d, pos)
        pos += 12
        label = d[pos:pos + ln].decode('latin-1')
        pos += ln
        val = ''
        for i in range(cnt):
            stag, sl = struct.unpack_from('<4sI', d, pos)
            pos += 8
            raw = bytes((~b) & 0xff for b in d[pos:pos + sl * 2])
            pos += sl * 2
            if i == 0:
                val = raw.decode('utf-16-le', 'replace')
            if stag == b'WRTS':
                el, = struct.unpack_from('<I', d, pos)
                pos += 4 + el
        out[label.upper()] = (label, val)
    return out


def blocks(path, kind):
    cur, out = None, {}
    for line in open(path, encoding='latin-1'):
        line = line.split(';')[0].split('//')[0].strip()
        if not line:
            continue
        m = re.match(kind + r'\s+(\S+)', line)
        if m:
            cur = m.group(1)
            out[cur] = {}
        elif line == 'End':
            cur = None
        elif cur and '=' in line:
            k, v = [s.strip() for s in line.split('=', 1)]
            out[cur][k] = v
    return out


GENERALS = {'AirF_': ('USA', 'Air Force'), 'Lazr_': ('USA', 'Laser'), 'SupW_': ('USA', 'Superweapon'),
            'Tank_': ('China', 'Tank'), 'Infa_': ('China', 'Infantry'), 'Nuke_': ('China', 'Nuke'),
            'Demo_': ('GLA', 'Demolition'), 'Slth_': ('GLA', 'Stealth'), 'Chem_': ('GLA', 'Toxin')}
FACTIONS = {'America': 'USA', 'China': 'China', 'GLA': 'GLA'}


def pretty(name):
    name = name.replace('CommandSet', ' ')
    for word in FACTIONS:
        if name.startswith(word):
            name = name[len(word):]
    name = re.sub(r'(?<=[a-z0-9])(?=[A-Z])|_', ' ', name)
    name = re.sub(r'\b(Vehicle|Building|Jet) ', '', name)
    return ' '.join(name.split()) or '?'


csf = read_csf(csf_path)
buttons = blocks(buttons_path, 'CommandButton')
sets = blocks(sets_path, 'CommandSet')
labels, out_sets = {}, []
for name, slots in sets.items():
    general, rest = None, name
    for prefix, value in GENERALS.items():
        if name.startswith(prefix):
            general, rest = value, name[len(prefix):]
    faction = general[0] if general else next((f for w, f in FACTIONS.items() if rest.startswith(w)), None)
    # The general's promotions are not of the control bar.
    if not faction or 'SCIENCE' in name:
        continue
    items = []
    for slot, button in slots.items():
        if not slot.isdigit() or int(slot) > 14:
            continue
        label = buttons.get(button, {}).get('TextLabel')
        if not label or label.upper() not in csf:
            continue
        real, text = csf[label.upper()]
        labels[real.lower()] = text
        items.append([int(slot), real.lower()])
    if items:
        out_sets.append({'id': name, 'faction': faction, 'general': general[1] if general else '', 'name': pretty(rest),
                         'slots': sorted(items)})

schemes = {}
for scheme, file in ((1, 'leikeze-en'), (2, 'legionnaire')):
    data = json.load(open(f'{schemes_dir}/{file}.json'))
    keys = dict(data['hotkeys'])
    keys.update({label: '' for label in data.get('none', [])})
    schemes[scheme] = keys

json.dump({'sets': out_sets, 'labels': labels, 'schemes': schemes}, open(out_path, 'w'), ensure_ascii=False, separators=(',', ':'))
print(f'{len(out_sets)} command sets, {len(labels)} labels, {out_path}')
