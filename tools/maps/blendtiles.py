"""The textures of a map's terrain: the BlendTileData chunk (WorldHeightMap.cpp ParseBlendTileData, version 8).

Every cell has a tile (a quarter of a 64x64 piece of a texture class), an optional blend over it (an index into the
table of blended tiles: the tile of another class with the direction of its alpha), an optional extra blend, and a
cliff mapping. A tile of a class at a cell follows the pattern WorldBuilder paints (getTileNdxForClass), so a class
tiles across the map without seams.

auto_blend() puts blends where classes meet, the way WorldBuilder's auto edging does (autoBlendOut and
blendToThisClass of WHeightMapEdit.cpp): a cell mostly surrounded by another class becomes that class, and an edge
cell gets the neighbouring class blended over it from the side where it lies.
"""

import os
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from mapfile import Reader, Writer  # noqa: E402

FLAG_VAL = 0x7ADA0000
NUM_BLEND_TILES = 16192
MAP_HEIGHT_SCALE = 10.0 / 16.0
PATHFIND_CLIFF_SLOPE_LIMIT_F = 9.8   # WorldHeightMap.cpp: a cell is a cliff when its corners differ by more


class BlendTiles:
    def __init__(self, data=None, width=0, height=0, version=8):
        self.width, self.height, self.version = width, height, version
        if data is None:
            return
        assert version == 8, version
        r = Reader(data)
        n = r.int()
        assert n == width * height
        self.tiles = list(struct.unpack(f'<{n}h', r.take(2 * n)))
        self.blends = list(struct.unpack(f'<{n}h', r.take(2 * n)))
        self.extra = list(struct.unpack(f'<{n}h', r.take(2 * n)))
        self.cliffs = list(struct.unpack(f'<{n}h', r.take(2 * n)))
        self.cliff_bits = bytearray(r.take(self.stride * height))
        self.num_bitmap_tiles = r.int()
        num_blended = r.int()
        num_cliff_info = r.int()
        self.classes = []
        for _ in range(r.int()):
            first, num, w, legacy = r.int(), r.int(), r.int(), r.int()
            self.classes.append({'first': first, 'num': num, 'width': w, 'legacy': legacy, 'name': r.string()})
        self.num_edge_tiles = r.int()
        self.edge_classes = []
        for _ in range(r.int()):
            first, num, w = r.int(), r.int(), r.int()
            self.edge_classes.append({'first': first, 'num': num, 'width': w, 'name': r.string()})
        self.blended = [None]
        for _ in range(1, num_blended):
            b = (r.int(), r.byte(), r.byte(), r.byte(), r.byte(), r.byte(), r.byte(), r.int())
            assert r.uint() == FLAG_VAL
            self.blended.append(b)
        self.cliff_info = [None]
        for _ in range(1, num_cliff_info):
            self.cliff_info.append((r.int(), struct.unpack('<8f', r.take(32)), r.byte(), r.byte()))
        assert r.at_end(), (r.pos, r.end)
        self._index_blends()

    @property
    def stride(self):
        return (self.width + 7) // 8

    def _index_blends(self):
        self.blend_index = {b: i for i, b in enumerate(self.blended) if b is not None}

    @staticmethod
    def empty_like(source, width, height):
        """Tables of a source (classes, blends, cliff infos) for a new map of another size, all cells empty."""
        bt = BlendTiles(None, width, height, source.version)
        n = width * height
        bt.tiles, bt.blends, bt.extra, bt.cliffs = [0] * n, [0] * n, [0] * n, [0] * n
        bt.cliff_bits = bytearray(bt.stride * height)
        bt.num_bitmap_tiles = source.num_bitmap_tiles
        bt.classes = [dict(c) for c in source.classes]
        bt.num_edge_tiles = source.num_edge_tiles
        bt.edge_classes = [dict(c) for c in source.edge_classes]
        bt.blended = list(source.blended)
        bt.cliff_info = list(source.cliff_info)
        bt._index_blends()
        return bt

    def to_bytes(self):
        w = Writer()
        n = self.width * self.height
        w.int(n)
        for arr in (self.tiles, self.blends, self.extra, self.cliffs):
            assert len(arr) == n
            w.bytes(struct.pack(f'<{n}h', *arr))
        assert len(self.cliff_bits) == self.stride * self.height
        w.bytes(bytes(self.cliff_bits))
        w.int(self.num_bitmap_tiles)
        if len(self.blended) > NUM_BLEND_TILES:
            raise ValueError(f'{len(self.blended)} blended tiles, the engine holds {NUM_BLEND_TILES}')
        w.int(len(self.blended))
        w.int(len(self.cliff_info))
        w.int(len(self.classes))
        for c in self.classes:
            w.int(c['first']); w.int(c['num']); w.int(c['width']); w.int(c['legacy']); w.string(c['name'])
        w.int(self.num_edge_tiles)
        w.int(len(self.edge_classes))
        for c in self.edge_classes:
            w.int(c['first']); w.int(c['num']); w.int(c['width']); w.string(c['name'])
        for b in self.blended[1:]:
            ndx, horiz, vert, rdiag, ldiag, inverted, long_diag, edge = b
            w.int(ndx); w.byte(horiz); w.byte(vert); w.byte(rdiag); w.byte(ldiag); w.byte(inverted); w.byte(long_diag)
            w.int(edge); w.uint(FLAG_VAL)
        for c in self.cliff_info[1:]:
            tile, uv, flip, mutant = c
            w.int(tile); w.bytes(struct.pack('<8f', *uv)); w.byte(flip); w.byte(mutant)
        return bytes(w.out)

    # ------------------------------------------------------------------ classes and tiles
    def class_named(self, name):
        for i, c in enumerate(self.classes):
            if c['name'] == name:
                return i
        raise KeyError(name)

    def class_of_tile(self, tile):
        t = tile >> 2
        for i, c in enumerate(self.classes):
            if c['first'] <= t < c['first'] + c['num']:
                return i
        return -1

    def class_table(self):
        """Class of every tile index, for fast lookups."""
        top = max(c['first'] + c['num'] for c in self.classes) * 4
        table = [-1] * top
        for i, c in enumerate(self.classes):
            for t in range(c['first'] * 4, (c['first'] + c['num']) * 4):
                table[t] = i
        return table

    def tile_for_class(self, x, y, cls):
        """getTileNdxForClass: the tile a class shows at a cell when it tiles across the map."""
        c = self.classes[cls]
        w = c['width']
        ndx = c['first'] + (x // 2) % w + w * ((y // 2) % w)
        return (ndx << 2) + 2 * (y & 1) + (x & 1)

    def blend_entry(self, blend_ndx, horiz, vert, rdiag, ldiag, inverted, long_diag):
        b = (blend_ndx, int(horiz), int(vert), int(rdiag), int(ldiag), int(inverted), int(long_diag), -1)
        i = self.blend_index.get(b)
        if i is None:
            i = len(self.blended)
            if i >= NUM_BLEND_TILES:
                raise ValueError('too many blended tiles')
            self.blended.append(b)
            self.blend_index[b] = i
        return i

    # ------------------------------------------------------------------ cliffs
    def set_cliff_bits_from_heights(self, heights, only=None):
        """setCellCliffFlagFromHeights for every cell (or the cells where only(x, y) is true)."""
        w, h = self.width, self.height
        limit = PATHFIND_CLIFF_SLOPE_LIMIT_F / MAP_HEIGHT_SCALE
        stride = self.stride
        for y in range(h - 1):
            row, up = y * w, (y + 1) * w
            for x in range(w - 1):
                if only is not None and not only(x, y):
                    continue
                a, b, c, d = heights[row + x], heights[row + x + 1], heights[up + x], heights[up + x + 1]
                cliff = max(a, b, c, d) - min(a, b, c, d) > limit
                byte = y * stride + (x >> 3)
                if cliff:
                    self.cliff_bits[byte] |= 1 << (x & 7)
                else:
                    self.cliff_bits[byte] &= ~(1 << (x & 7)) & 0xff

    def copy_cliff_bit(self, x, y, source, sx, sy):
        bit = source.cliff_bits[sy * source.stride + (sx >> 3)] >> (sx & 7) & 1
        byte = y * self.stride + (x >> 3)
        if bit:
            self.cliff_bits[byte] |= 1 << (x & 7)
        else:
            self.cliff_bits[byte] &= ~(1 << (x & 7)) & 0xff

    # ------------------------------------------------------------------ auto edging
    def auto_blend(self, cls, fixed, priority, passes=2):
        """Paints tiles for the class grid `cls` (a list, one class per cell) where `fixed` is false, and blends the
        classes where they meet. `fixed` cells keep their tiles and blends but count as neighbours. A class blends
        over its neighbour when its priority is higher."""
        w, h = self.width, self.height

        def neighbours(x, y, c):
            sides = total = 0
            for j in (y - 1, y, y + 1):
                for i in (x - 1, x, x + 1):
                    if i == x and j == y:
                        continue
                    ci = cls[min(max(j, 0), h - 1) * w + min(max(i, 0), w - 1)]
                    if ci == c:
                        total += 1
                        if i == x or j == y:
                            sides += 1
            return sides, total

        def edges():
            """The cells that touch another class: the only ones that can change or get a blend."""
            out = []
            for y in range(h):
                row = y * w
                for x in range(w):
                    i = row + x
                    if fixed[i]:
                        continue
                    me = cls[i]
                    for j in (y - 1, y, y + 1):
                        jj = min(max(j, 0), h - 1) * w
                        if any(cls[jj + min(max(k, 0), w - 1)] != me for k in (x - 1, x, x + 1)):
                            out.append((x, y))
                            break
            return out

        # A cell mostly surrounded by another class becomes that class: a blend from three sides would hide it.
        for _ in range(passes):
            changed = 0
            for x, y in edges():
                i = y * w + x
                me = cls[i]
                counts = {}
                for j in (y - 1, y, y + 1):
                    for k in (x - 1, x, x + 1):
                        if (k, j) == (x, y):
                            continue
                        c = cls[min(max(j, 0), h - 1) * w + min(max(k, 0), w - 1)]
                        if c != me:
                            counts[c] = counts.get(c, 0) + 1
                for c in sorted(counts, key=lambda c: -counts[c]):
                    sides, total = neighbours(x, y, c)
                    if sides > 2 or total > 5:
                        cls[i] = c
                        changed += 1
                        break
            if not changed:
                break

        for y in range(h):
            for x in range(w):
                i = y * w + x
                if not fixed[i]:
                    self.tiles[i] = self.tile_for_class(x, y, cls[i])
                    self.blends[i] = 0
                    self.extra[i] = 0

        made = 0
        for x, y in edges():
            i = y * w + x
            me = cls[i]
            best, best_key = None, None
            for j in (y - 1, y, y + 1):
                for k in (x - 1, x, x + 1):
                    if (k, j) == (x, y) or not (0 <= k < w and 0 <= j < h):
                        continue
                    c = cls[j * w + k]
                    if c == me or priority[c] <= priority[me]:
                        continue
                    key = (priority[c], neighbours(x, y, c)[1])
                    if best_key is None or key > best_key:
                        best, best_key = c, key
            if best is not None and self.blend_to_class(x, y, best, cls):
                made += 1
        return made

    def blend_to_class(self, x, y, c, cls):
        """blendToThisClass: blends class c, which borders the cell, over it."""
        w, h = self.width, self.height

        def at(i, j):
            return cls[j * w + i] if 0 <= i < w and 0 <= j < h else -1

        sides = total = 0
        for j in (y - 1, y, y + 1):
            for i in (x - 1, x, x + 1):
                if (i, j) != (x, y) and at(min(max(i, 0), w - 1), min(max(j, 0), h - 1)) == c:
                    total += 1
                    if i == x or j == y:
                        sides += 1
        if total < 1:
            return False
        if sides == 0:
            for i in (x - 1, x, x + 1):
                for j in (y - 1, y, y + 1):
                    if (i, j) != (x, y) and at(i, j) == c:
                        return self.blend_specific(x, y, i, j, c, False)
        elif sides == 1:
            for i in (x - 1, x, x + 1):
                for j in (y - 1, y, y + 1):
                    if (i != x and j != y) or (i, j) == (x, y):
                        continue
                    if at(i, j) == c:
                        return self.blend_specific(x, y, i, j, c, False)
        elif sides == 2:
            top = at(x, y + 1) == c
            bottom = at(x, y - 1) == c
            left = at(x - 1, y) == c
            right = at(x + 1, y) == c
            sx, sy = x, y
            if top:
                sy -= 1
            if bottom:
                sy += 1
            if left:
                sx += 1
            if right:
                sx -= 1
            return self.blend_specific(x, y, sx, sy, c, True)
        return False

    def blend_specific(self, x, y, sx, sy, c, long_diag):
        """blendSpecificTiles without the third layer: the tile of class c blends over the cell from (sx, sy)."""
        i = y * self.width + x
        blend_ndx = self.tile_for_class(x, y, c)
        if self.tiles[i] == blend_ndx:
            return False
        horiz = vert = rdiag = ldiag = False
        if sy == y:
            horiz, inverted = True, sx < x
        elif sx == x:
            vert, inverted = True, sy < y
        else:
            if sx > x:
                rdiag = True
            else:
                ldiag = True
            inverted = sy < y
            if long_diag:
                inverted = not inverted
                rdiag, ldiag = not rdiag, not ldiag
        self.blends[i] = self.blend_entry(blend_ndx, horiz, vert, rdiag, ldiag, inverted, long_diag and not (horiz or vert))
        return True


def load_from_model(model):
    raw = model.raw['BlendTileData']
    return BlendTiles(raw.data, model.width, model.height, raw.version)


if __name__ == '__main__':
    import mapmodel
    for p in sys.argv[1:]:
        m = mapmodel.load(p)
        bt = load_from_model(m)
        print(os.path.basename(p), 'blend tiles round trip', 'OK' if bt.to_bytes() == m.raw['BlendTileData'].data else 'DIFFERS',
              'classes', len(bt.classes), 'blended', len(bt.blended))
