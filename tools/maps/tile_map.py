"""Builds a larger map from a Zero Hour map: its playable area repeated in a 2x2 grid.

    python3 tile_map.py <source.map> <source.tga> <out folder> <out name> [<display name>]

An 8-player map becomes a 32-player map. The copies sit side by side without their inner borders;
the outer border comes from the source. Every copy gets the objects, waypoints, waypoint links and
polygon areas of its part, moved into place. The start waypoints of the copy at column x and row y
become Player_<n + 8 * (2y + x)>_Start, so the starts of one copy are next to each other, and so do
the skirmish AI's areas and paths named by start (InnerPerimeter<n>, OuterPerimeter<n>, and the
approach paths Center<n>, Flank<n>, Backdoor<n>), which a computer player at start n looks up by
those names. The AI's CombatZone, one name for the whole map, becomes one rectangle round all the
copies' zones. Other waypoints and areas get a suffix in the copies after the first, so names stay
unique. Players, teams, scripts, lighting and the world info stay as in the source; scripts only see
the first copy.
"""

import os
import re
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapfile import MapFile, Chunk, Reader, Writer  # noqa: E402

GRID = 2
MAP_XY_FACTOR = 10.0
FLAG_ROAD_POINT1 = 0x02
FLAG_ROAD_POINT2 = 0x04
FLAG_BRIDGE_POINT1 = 0x10
FLAG_BRIDGE_POINT2 = 0x20
START = re.compile(r'^Player_(\d+)_Start$')
AI_BY_START = re.compile(r'^(InnerPerimeter|OuterPerimeter|Center|Flank|Backdoor)(\d+)$')
COMBAT_ZONE = 'CombatZone'


class Layout:
    """Where the cells and the world positions of the source go in the larger map."""

    def __init__(self, width, height, border, playable):
        self.width, self.height, self.border = width, height, border
        self.pw, self.ph = playable
        self.new_width = GRID * self.pw + 2 * border
        self.new_height = GRID * self.ph + 2 * border

    def source_cell(self, x, size, playable):
        """The source column (or row) for a column of the larger map."""
        inner = x - self.border
        if inner < 0:
            return x
        if inner >= GRID * playable:
            return self.border + playable + (inner - GRID * playable)
        return self.border + inner % playable

    def columns(self):
        return [self.source_cell(x, self.width, self.pw) for x in range(self.new_width)]

    def rows(self):
        return [self.source_cell(y, self.height, self.ph) for y in range(self.new_height)]

    def keeps(self, copy_x, copy_y, x, y):
        """Whether a copy keeps something at a source world position: its own part, and the outer border on its sides."""
        def along(copy, value, playable):
            extent = playable * MAP_XY_FACTOR
            if value < 0:
                return copy == 0
            if value >= extent:
                return copy == GRID - 1
            return True
        return along(copy_x, x, self.pw) and along(copy_y, y, self.ph)

    def offset(self, copy_x, copy_y):
        return copy_x * self.pw * MAP_XY_FACTOR, copy_y * self.ph * MAP_XY_FACTOR


def tile_height_map(chunk):
    r = Reader(chunk.data)
    width, height, border = r.int(), r.int(), r.int()
    bounds = [(r.int(), r.int()) for _ in range(r.int())]
    size = r.int()
    heights = r.take(size)
    layout = Layout(width, height, border, bounds[0])
    columns, rows = layout.columns(), layout.rows()
    out = bytearray(layout.new_width * layout.new_height)
    for y, sy in enumerate(rows):
        base = y * layout.new_width
        source = sy * width
        for x, sx in enumerate(columns):
            out[base + x] = heights[source + sx]
    w = Writer()
    w.int(layout.new_width)
    w.int(layout.new_height)
    w.int(border)
    w.int(1)
    w.int(GRID * layout.pw)
    w.int(GRID * layout.ph)
    w.int(len(out))
    w.bytes(out)
    return Chunk(chunk.name, chunk.version, bytes(w.out)), layout


def tile_blend_tiles(chunk, layout):
    if chunk.version < 8:
        raise ValueError('BlendTileData before version 8 is not supported')
    r = Reader(chunk.data)
    size = r.int()
    count = layout.width * layout.height
    if size != count:
        raise ValueError('BlendTileData does not match the height map')
    arrays = [struct.unpack(f'<{count}h', r.take(count * 2)) for _ in range(4)]  # tiles, blends, extra blends, cliff infos
    stride = (layout.width + 7) // 8
    cliff = r.take(stride * layout.height)
    rest = r.data[r.pos:r.end]   # tile counts, texture classes, blend tiles, cliff infos: shared by all copies

    columns, rows = layout.columns(), layout.rows()
    new_count = layout.new_width * layout.new_height
    w = Writer()
    w.int(new_count)
    for values in arrays:
        out = []
        for sy in rows:
            source = sy * layout.width
            out.extend(values[source + sx] for sx in columns)
        w.bytes(struct.pack(f'<{new_count}h', *out))
    new_stride = (layout.new_width + 7) // 8
    bits = bytearray(new_stride * layout.new_height)
    for y, sy in enumerate(rows):
        for x, sx in enumerate(columns):
            if cliff[sy * stride + (sx >> 3)] & (1 << (sx & 7)):
                bits[y * new_stride + (x >> 3)] |= 1 << (x & 7)
    w.bytes(bits)
    w.bytes(rest)
    return Chunk(chunk.name, chunk.version, bytes(w.out))


def renamed(name, copy, starts_per_copy):
    match = START.match(name)
    if match:
        return f'Player_{int(match.group(1)) + starts_per_copy * copy}_Start'
    return name if copy == 0 or not name else f'{name} {copy + 1}'


def ai_renamed(name, copy, starts_per_copy):
    """An area or path label of the skirmish AI named by start is numbered on with the starts."""
    match = AI_BY_START.match(name)
    if match:
        return f'{match.group(1)}{int(match.group(2)) + starts_per_copy * copy}'
    return name if copy == 0 or not name else f'{name} {copy + 1}'


def tile_objects(mapfile, chunk, layout):
    objects = []
    for child in MapFile.read_chunks(chunk.data, 0, len(chunk.data), mapfile.names):
        r = Reader(child.data)
        x, y, z, angle = struct.unpack('<4f', r.take(16))
        flags = r.int()
        name = r.string()
        entries = mapfile.read_dict(r) if child.version >= 2 else []
        objects.append({'chunk': child, 'x': x, 'y': y, 'z': z, 'angle': angle, 'flags': flags, 'name': name, 'dict': entries})

    # A road or a bridge is two objects in a row; both stay or both go.
    groups = []
    i = 0
    while i < len(objects):
        first = objects[i]['flags']
        paired = (first & FLAG_ROAD_POINT1 and i + 1 < len(objects) and objects[i + 1]['flags'] & FLAG_ROAD_POINT2) or \
                 (first & FLAG_BRIDGE_POINT1 and i + 1 < len(objects) and objects[i + 1]['flags'] & FLAG_BRIDGE_POINT2)
        groups.append(objects[i:i + 2] if paired else objects[i:i + 1])
        i += 2 if paired else 1

    starts = sum(1 for o in objects for k, _, v in o['dict'] if k == 'waypointName' and START.match(str(v)))
    max_waypoint = max([v for o in objects for k, _, v in o['dict'] if k == 'waypointID'] + [0])
    kept_waypoints = {}   # (copy, source waypoint id) -> new id
    out = []
    for copy in range(GRID * GRID):
        cx, cy = copy % GRID, copy // GRID
        dx, dy = layout.offset(cx, cy)
        for group in groups:
            if not all(layout.keeps(cx, cy, o['x'], o['y']) for o in group):
                continue
            for o in group:
                entries = []
                for key, kind, value in o['dict']:
                    if key == 'waypointID':
                        kept_waypoints[(copy, value)] = value + copy * (max_waypoint + 1)
                        value = kept_waypoints[(copy, value)]
                    elif key == 'waypointName' or key == 'uniqueID' or key == 'objectName':
                        value = renamed(value, copy, starts) if key == 'waypointName' else (value if copy == 0 or not value else f'{value} {copy + 1}')
                    elif key.startswith('waypointPathLabel') and value:
                        value = ai_renamed(value, copy, starts)
                    entries.append([key, kind, value])
                w = Writer()
                w.bytes(struct.pack('<4f', o['x'] + dx, o['y'] + dy, o['z'], o['angle']))
                w.int(o['flags'])
                w.string(o['name'])
                if o['chunk'].version >= 2:
                    mapfile.write_dict(w, entries)
                out.append(Chunk(o['chunk'].name, o['chunk'].version, bytes(w.out)))
    body = Writer()
    mapfile.write_chunks(body, out)
    return Chunk(chunk.name, chunk.version, bytes(body.out)), kept_waypoints, starts


def tile_triggers(chunk, layout, starts_per_copy):
    if chunk.version < 4:
        raise ValueError('PolygonTriggers before version 4 is not supported')
    r = Reader(chunk.data)
    triggers = []
    for _ in range(r.int()):
        name = r.string()
        layer = r.string()
        trigger_id = r.int()
        water = r.byte()
        river = r.byte()
        river_start = r.int()
        points = [(r.int(), r.int(), r.int()) for _ in range(r.int())]
        triggers.append((name, layer, trigger_id, water, river, river_start, points))
    max_id = max([t[2] for t in triggers] + [0])
    out = []
    combat = None        # (index in out, the points of every copy's combat zone)
    for copy in range(GRID * GRID):
        cx, cy = copy % GRID, copy // GRID
        dx, dy = layout.offset(cx, cy)
        for name, layer, trigger_id, water, river, river_start, points in triggers:
            if not points:
                continue
            mx = sum(p[0] for p in points) / len(points)
            my = sum(p[1] for p in points) / len(points)
            if not layout.keeps(cx, cy, mx, my):
                continue
            moved = [(int(p[0] + dx), int(p[1] + dy), p[2]) for p in points]
            if name == COMBAT_ZONE:
                if combat is None:
                    combat = (len(out), [])
                    out.append((name, layer, trigger_id, water, river, river_start, None))
                combat[1].extend(moved)
                continue
            out.append((ai_renamed(name, copy, starts_per_copy), layer, trigger_id + copy * (max_id + 1), water, river, river_start, moved))
    if combat is not None:
        index, points = combat
        x0, x1 = min(p[0] for p in points), max(p[0] for p in points)
        y0, y1 = min(p[1] for p in points), max(p[1] for p in points)
        z = points[0][2]
        out[index] = out[index][:6] + ([(x0, y0, z), (x1, y0, z), (x1, y1, z), (x0, y1, z)],)
    w = Writer()
    w.int(len(out))
    for name, layer, trigger_id, water, river, river_start, points in out:
        w.string(name)
        w.string(layer)
        w.int(trigger_id)
        w.byte(water)
        w.byte(river)
        w.int(river_start)
        w.int(len(points))
        for p in points:
            w.int(p[0])
            w.int(p[1])
            w.int(p[2])
    return Chunk(chunk.name, chunk.version, bytes(w.out))


def tile_waypoint_links(chunk, kept_waypoints):
    r = Reader(chunk.data)
    links = [(r.int(), r.int()) for _ in range(r.int())]
    out = []
    for copy in range(GRID * GRID):
        for a, b in links:
            if (copy, a) in kept_waypoints and (copy, b) in kept_waypoints:
                out.append((kept_waypoints[(copy, a)], kept_waypoints[(copy, b)]))
    w = Writer()
    w.int(len(out))
    for a, b in out:
        w.int(a)
        w.int(b)
    return Chunk(chunk.name, chunk.version, bytes(w.out))


def tile_preview(source, target):
    """The preview is an uncompressed TGA: the grid of the source, scaled back to the source size."""
    data = open(source, 'rb').read()
    id_length, color_map, kind = data[0], data[1], data[2]
    width, height = struct.unpack('<HH', data[12:16])
    depth = data[16]
    if kind != 2 or color_map != 0 or depth not in (24, 32):
        raise ValueError(f'{source}: only uncompressed true color previews are supported')
    bpp = depth // 8
    pixels = data[18 + id_length:18 + id_length + width * height * bpp]
    out = bytearray(len(pixels))
    for y in range(height):
        for x in range(width):
            # The target pixel covers GRID x GRID source pixels of the repeated image; average them.
            total = [0] * bpp
            for sy in range(GRID):
                for sx in range(GRID):
                    px = (x * GRID + sx) % width
                    py = (y * GRID + sy) % height
                    o = (py * width + px) * bpp
                    for c in range(bpp):
                        total[c] += pixels[o + c]
            o = (y * width + x) * bpp
            for c in range(bpp):
                out[o + c] = total[c] // (GRID * GRID)
    open(target, 'wb').write(data[:18 + id_length] + bytes(out) + data[18 + id_length + len(pixels):])


def main(argv):
    if len(argv) < 5:
        print(__doc__)
        return 2
    source_map, source_tga, out_folder, out_name = argv[1:5]
    mapfile = MapFile.load(source_map)
    height_map, layout = tile_height_map(mapfile.find('HeightMapData'))
    # The objects first: the areas are numbered on with the starts they count.
    tiled_objects, kept_waypoints, starts = tile_objects(mapfile, mapfile.find('ObjectsList'), layout)
    chunks = []
    for chunk in mapfile.chunks:
        if chunk.name == 'HeightMapData':
            chunks.append(height_map)
        elif chunk.name == 'BlendTileData':
            chunks.append(tile_blend_tiles(chunk, layout))
        elif chunk.name == 'ObjectsList':
            chunks.append(tiled_objects)
        elif chunk.name == 'PolygonTriggers':
            chunks.append(tile_triggers(chunk, layout, starts))
        else:
            chunks.append(chunk)
    # Links name waypoints by id, so they follow once the objects are done.
    chunks = [tile_waypoint_links(c, kept_waypoints) if c.name == 'WaypointsList' else c for c in chunks]
    mapfile.chunks = chunks

    os.makedirs(out_folder, exist_ok=True)
    mapfile.save(os.path.join(out_folder, out_name + '.map'))
    tile_preview(source_tga, os.path.join(out_folder, out_name + '.tga'))
    print(f'{out_name}: {layout.new_width}x{layout.new_height} cells, {starts * GRID * GRID} start positions')
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
