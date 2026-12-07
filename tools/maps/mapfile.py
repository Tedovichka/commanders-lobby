"""Reads and writes Zero Hour map files (.map): the chunk format of DataChunk.cpp, compressed with RefPack.

A map file is "CkMp", a table of chunk and dictionary key names, then nested chunks:
<u32 name id><u16 version><i32 size><data>. Maps from the game come compressed: "EAR\\0", the
uncompressed size, then RefPack data (EAC/refdecode.cpp). Written maps stay uncompressed, which the
game reads as well.
"""

import struct

DICT_BOOL, DICT_INT, DICT_REAL, DICT_ASCIISTRING, DICT_UNICODESTRING = range(5)


def refpack_decode(src):
    """Decodes RefPack data (EAC/refdecode.cpp)."""
    s = 0
    kind = (src[0] << 8) | src[1]
    s = 2
    if kind & 0x8000:
        if kind & 0x100:
            s += 4
        size = int.from_bytes(src[s:s + 4], 'big')
        s += 4
    else:
        if kind & 0x100:
            s += 3
        size = int.from_bytes(src[s:s + 3], 'big')
        s += 3
    out = bytearray()

    def copy(distance, count):
        start = len(out) - distance
        for i in range(count):
            out.append(out[start + i])

    while True:
        first = src[s]
        s += 1
        if not first & 0x80:
            second = src[s]
            s += 1
            run = first & 3
            out += src[s:s + run]
            s += run
            copy(((first & 0x60) << 3) + second + 1, ((first & 0x1c) >> 2) + 3)
        elif not first & 0x40:
            second, third = src[s], src[s + 1]
            s += 2
            run = second >> 6
            out += src[s:s + run]
            s += run
            copy(((second & 0x3f) << 8) + third + 1, (first & 0x3f) + 4)
        elif not first & 0x20:
            second, third, fourth = src[s], src[s + 1], src[s + 2]
            s += 3
            run = first & 3
            out += src[s:s + run]
            s += run
            copy((((first & 0x10) >> 4) << 16) + (second << 8) + third + 1, (((first & 0x0c) >> 2) << 8) + fourth + 5)
        else:
            run = ((first & 0x1f) << 2) + 4
            if run <= 112:
                out += src[s:s + run]
                s += run
                continue
            run = first & 3
            out += src[s:s + run]
            break
    if len(out) != size:
        raise ValueError(f'RefPack size mismatch: {len(out)} != {size}')
    return bytes(out)


class Reader:
    def __init__(self, data, pos=0, end=None):
        self.data = data
        self.pos = pos
        self.end = len(data) if end is None else end

    def take(self, n):
        if self.pos + n > self.end:
            raise ValueError('read past the end of the chunk')
        value = self.data[self.pos:self.pos + n]
        self.pos += n
        return value

    def int(self):
        return struct.unpack('<i', self.take(4))[0]

    def uint(self):
        return struct.unpack('<I', self.take(4))[0]

    def short(self):
        return struct.unpack('<H', self.take(2))[0]

    def real(self):
        return struct.unpack('<f', self.take(4))[0]

    def byte(self):
        return self.take(1)[0]

    def string(self):
        return self.take(self.short()).decode('latin-1')

    def unicode(self):
        return self.take(self.short() * 2).decode('utf-16-le')

    def at_end(self):
        return self.pos >= self.end


class Writer:
    def __init__(self):
        self.out = bytearray()

    def int(self, v):
        self.out += struct.pack('<i', v)

    def uint(self, v):
        self.out += struct.pack('<I', v)

    def short(self, v):
        self.out += struct.pack('<H', v)

    def real(self, v):
        self.out += struct.pack('<f', v)

    def byte(self, v):
        self.out.append(v & 0xff)

    def bytes(self, b):
        self.out += b

    def string(self, s):
        b = s.encode('latin-1')
        self.short(len(b))
        self.out += b

    def unicode(self, s):
        b = s.encode('utf-16-le')
        self.short(len(b) // 2)
        self.out += b


class Chunk:
    """A chunk with its raw data; nested chunks are parsed on demand."""

    def __init__(self, name, version, data):
        self.name = name
        self.version = version
        self.data = data


class MapFile:
    def __init__(self, names, chunks):
        self.names = names          # id -> name, for chunk labels and dictionary keys
        self.chunks = chunks        # top-level chunks in file order

    @staticmethod
    def load(path):
        raw = open(path, 'rb').read()
        if raw[:4] == b'EAR\0':
            raw = refpack_decode(raw[8:])
        if raw[:4] != b'CkMp':
            raise ValueError(f'{path} is not a map file')
        r = Reader(raw, 4)
        names = {}
        for _ in range(r.int()):
            name = r.take(r.byte()).decode('latin-1')
            names[r.uint()] = name
        chunks = MapFile.read_chunks(raw, r.pos, len(raw), names)
        return MapFile(names, chunks)

    @staticmethod
    def read_chunks(data, pos, end, names):
        chunks = []
        r = Reader(data, pos, end)
        while not r.at_end():
            chunk_id = r.uint()
            version = r.short()
            size = r.int()
            chunks.append(Chunk(names[chunk_id], version, r.take(size)))
        return chunks

    def id_of(self, name):
        for chunk_id, known in self.names.items():
            if known == name:
                return chunk_id
        chunk_id = max(self.names) + 1 if self.names else 1
        self.names[chunk_id] = name
        return chunk_id

    def write_chunks(self, w, chunks):
        for chunk in chunks:
            w.uint(self.id_of(chunk.name))
            w.short(chunk.version)
            w.int(len(chunk.data))
            w.bytes(chunk.data)

    def save(self, path):
        body = Writer()
        self.write_chunks(body, self.chunks)
        w = Writer()
        w.bytes(b'CkMp')
        w.int(len(self.names))
        for chunk_id, name in self.names.items():
            b = name.encode('latin-1')
            w.byte(len(b))
            w.bytes(b)
            w.uint(chunk_id)
        w.bytes(body.out)
        open(path, 'wb').write(w.out)

    def find(self, name):
        for chunk in self.chunks:
            if chunk.name == name:
                return chunk
        return None

    # Dictionaries: (key name, type, value) in order.
    def read_dict(self, r):
        entries = []
        for _ in range(r.short()):
            key_and_type = r.int()
            kind = key_and_type & 0xff
            key = self.names[key_and_type >> 8]
            if kind == DICT_BOOL:
                value = r.byte() != 0
            elif kind == DICT_INT:
                value = r.int()
            elif kind == DICT_REAL:
                value = r.real()
            elif kind == DICT_ASCIISTRING:
                value = r.string()
            elif kind == DICT_UNICODESTRING:
                value = r.unicode()
            else:
                raise ValueError(f'unknown dictionary type {kind}')
            entries.append([key, kind, value])
        return entries

    def write_dict(self, w, entries):
        w.short(len(entries))
        for key, kind, value in entries:
            w.int((self.id_of(key) << 8) | kind)
            if kind == DICT_BOOL:
                w.byte(1 if value else 0)
            elif kind == DICT_INT:
                w.int(value)
            elif kind == DICT_REAL:
                w.real(value)
            elif kind == DICT_ASCIISTRING:
                w.string(value)
            else:
                w.unicode(value)
