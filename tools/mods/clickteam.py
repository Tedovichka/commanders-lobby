r"""The files of a Clickteam Install Creator installer (ShockWave's), without running it.

  clickteam.py list <installer.exe>              entries: size and path
  clickteam.py extract <installer.exe> <out dir> [<pattern>...]
      Writes the files whose path matches a pattern (fnmatch, case-insensitive; all without one) under <out dir>, at their
      paths in the installer with the installer's variables (%InstallPath%...) as plain folder names. Each file's size
      is checked against the installer's list.

A port of the parts of cicdec 3.0.1 (https://github.com/Bioruebe/cicdec) that read the installer's data section:
the blocks after the signature 77 77 67 54 29 48, the file list (block 0x143A) and the files of the data block
(0x7F7F), stored, deflated or bzip2. Installer versions 2.0 to 4.0 are told apart as cicdec does, by the first layout
of the file list whose every entry is sane. Data files beside the installer (.D01...) are not read.

cicdec: BSD 3-Clause License, Copyright (c) 2019-2021, William Engelmann. All rights reserved.
Redistribution and use in source and binary forms, with or without modification, are permitted provided that the
following conditions are met: 1. Redistributions of source code must retain the above copyright notice, this list of
conditions and the following disclaimer. 2. Redistributions in binary form must reproduce the above copyright notice,
this list of conditions and the following disclaimer in the documentation and/or other materials provided with the
distribution. 3. Neither the name of the copyright holder nor the names of its contributors may be used to endorse or
promote products derived from this software without specific prior written permission. THIS SOFTWARE IS PROVIDED BY
THE COPYRIGHT HOLDERS AND CONTRIBUTORS "AS IS" AND ANY EXPRESS OR IMPLIED WARRANTIES, INCLUDING, BUT NOT LIMITED TO,
THE IMPLIED WARRANTIES OF MERCHANTABILITY AND FITNESS FOR A PARTICULAR PURPOSE ARE DISCLAIMED. IN NO EVENT SHALL THE
COPYRIGHT HOLDER OR CONTRIBUTORS BE LIABLE FOR ANY DIRECT, INDIRECT, INCIDENTAL, SPECIAL, EXEMPLARY, OR CONSEQUENTIAL
DAMAGES (INCLUDING, BUT NOT LIMITED TO, PROCUREMENT OF SUBSTITUTE GOODS OR SERVICES; LOSS OF USE, DATA, OR PROFITS; OR
BUSINESS INTERRUPTION) HOWEVER CAUSED AND ON ANY THEORY OF LIABILITY, WHETHER IN CONTRACT, STRICT LIABILITY, OR TORT
(INCLUDING NEGLIGENCE OR OTHERWISE) ARISING IN ANY WAY OUT OF THE USE OF THIS SOFTWARE, EVEN IF ADVISED OF THE
POSSIBILITY OF SUCH DAMAGE.
"""
import bz2
import fnmatch
import io
import os
import struct
import sys
import zlib

SIGNATURE = bytes([0x77, 0x77, 0x67, 0x54, 0x29, 0x48])
FILE_LIST, FILE_DATA = 0x143A, 0x7F7F
NONE, DEFLATE, BZ2 = 0, 1, 2


def find_signature(f):
    f.seek(0)
    tail, pos = b"", 0
    while True:
        chunk = f.read(1 << 20)
        if not chunk:
            raise SystemExit("no Clickteam data section (signature 77 77 67 54 29 48)")
        data = tail + chunk
        i = data.find(SIGNATURE)
        if i >= 0:
            return pos - len(tail) + i + len(SIGNATURE)
        tail = data[-(len(SIGNATURE) - 1):]
        pos += len(chunk)


def inflate(f, method, packed, size, out):
    """Unpacks `packed` bytes at f's position into out (a file), `size` bytes as the list gives them."""
    left = size
    if method == NONE:
        while left:
            block = f.read(min(left, 1 << 20))
            if not block:
                raise ValueError("data ends early")
            out.write(block)
            left -= len(block)
        return
    if method == DEFLATE:
        f.read(2)  # the zlib header: the data are raw deflate
        d = zlib.decompressobj(-15)
    elif method == BZ2:
        d = bz2.BZ2Decompressor()
    else:
        raise ValueError(f"compression {method}: encrypted or unknown")
    while left:
        block = f.read(1 << 20)
        if not block:
            raise ValueError("data ends early")
        got = d.decompress(block)
        got = got[:left]
        out.write(got)
        left -= len(got)
        if getattr(d, "eof", False) and left:
            raise ValueError(f"stream ends {left} bytes short")


def blocks(f, size):
    """The data section's blocks: (id, start of its data, size)."""
    pos = find_signature(f)
    found = []
    while pos + 64 <= size:
        f.seek(pos)
        block_id, _, block_size = struct.unpack("<HHI", f.read(8))
        found.append((block_id, pos + 8, block_size))
        if block_id == FILE_DATA:
            break
        pos += 8 + block_size
    return found


class Entry:
    def __init__(self, start, node_size, kind):
        self.start, self.node_size, self.kind = start, node_size, kind
        self.end = start + node_size
        self.offset = self.packed = self.size = self.index = 0
        self.path = ""

    def sane(self, data_size):
        bad = '<>"|?*' + "".join(chr(c) for c in range(32))
        return not (self.offset > data_size or (self.packed == 0 and self.size > 3000000000)
                    or (self.size > 10 and self.packed > 10 and self.packed > self.size * 5) or self.index > 1000000000
                    or any(c in bad for c in self.path))


def read_path(r, e):
    n = e.end - r.tell()
    if n < 1:
        return
    raw = r.read(n)
    raw = raw.split(b"\0", 1)[0]  # a shortcut's name may follow the path after a zero
    e.path = raw.decode("cp1252", "replace")


def u16(r):
    return struct.unpack("<H", r.read(2))[0]


def u32(r):
    return struct.unpack("<I", r.read(4))[0]


def parse20(r):
    e = Entry(r.tell(), u32(r), u16(r))
    if e.kind:
        return e
    r.read(14)
    e.size, e.offset, e.packed = u32(r), u32(r), u32(r)
    r.read(24)
    read_path(r, e)
    return e


def parse24(r):
    e = Entry(r.tell(), u16(r), u16(r))
    if e.kind:
        return e
    r.read(2)
    e.offset, e.packed, _, e.size = u32(r), u32(r), u32(r), u32(r)
    r.read(16 + 24)
    read_path(r, e)
    return e


def parse30(r):
    e = Entry(r.tell(), u16(r), u16(r))
    if e.kind:
        return e
    r.read(2)
    e.offset, e.packed, _, e.size = u32(r), u32(r), u32(r), u32(r)
    r.read(18)
    e.index = u32(r)
    r.read(24)
    read_path(r, e)
    return e


def parse35(r):
    e = Entry(r.tell(), u32(r), u16(r))
    if e.kind:
        return e
    r.read(3)
    r.read(30 if r.read(1) == b"\xe2" else 14)
    size = u32(r)
    e.offset, e.packed, _ = u32(r), u32(r), u32(r)
    e.size = size
    e.index = u32(r)
    r.read(2 + 24)
    read_path(r, e)
    return e


def parse40(r):
    e = Entry(r.tell(), u32(r), u16(r))
    if e.kind:
        return e
    r.read(3)
    if r.read(1) == b"\xe2":  # an empty file: no sizes or times
        r.read(30)
    else:
        r.read(14)
        e.size, e.offset, e.packed = u32(r), u32(r), u32(r)
        r.read(4 + 24)
    read_path(r, e)
    return e


LAYOUTS = [(40, parse40), (35, parse35), (30, parse30), (24, parse24), (20, parse20)]


def file_list(path):
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        found = blocks(f, size)
        lists = [b for b in found if b[0] == FILE_LIST]
        datas = [b for b in found if b[0] == FILE_DATA]
        if not lists or not datas:
            raise SystemExit(f"{path}: blocks {[hex(b[0]) for b in found]}: no file list or no data block")
        _, start, block_size = lists[0]
        f.seek(start)
        unpacked = u32(f)
        method = f.read(1)[0]
        buf = io.BytesIO()
        inflate(f, method, block_size - 5, unpacked, buf)
    data_start = datas[0][1]
    data_size = size - data_start
    r = io.BytesIO(buf.getvalue())
    count = u16(r)
    r.read(2)
    first = r.tell()
    for version, parse in LAYOUTS:
        r.seek(first)
        entries, ok = [], True
        try:
            for _ in range(count):
                e = parse(r)
                if not e.sane(data_size):
                    ok = False
                    break
                if e.kind:
                    r.seek(e.end)
                else:
                    entries.append(e)
        except struct.error:
            ok = False
        if ok:
            return version, data_start, entries
    raise SystemExit(f"{path}: no known layout of the file list (versions 2.0-4.0)")


def safe_path(out, name):
    parts = [p for p in name.replace("\\", "/").split("/") if p not in ("", ".")]
    if not parts or any(p == ".." or ":" in p for p in parts):
        raise SystemExit(f"unsafe path in the installer: {name!r}")
    return os.path.join(out, *parts)


def main():
    if len(sys.argv) >= 3 and sys.argv[1] == "list":
        version, _, entries = file_list(sys.argv[2])
        print(f"# Clickteam Install Creator, layout {version}, {len(entries)} files")
        for e in entries:
            print(f"{e.size}\t{e.path}")
    elif len(sys.argv) >= 4 and sys.argv[1] == "extract":
        installer, out, patterns = sys.argv[2], sys.argv[3], [p.lower() for p in sys.argv[4:]]
        version, data_start, entries = file_list(installer)
        chosen = [e for e in entries if not patterns or any(fnmatch.fnmatch(e.path.lower(), p) for p in patterns)]
        with open(installer, "rb") as f:
            for e in chosen:
                target = safe_path(out, e.path)
                os.makedirs(os.path.dirname(target), exist_ok=True)
                with open(target, "wb") as o:
                    if e.size:
                        f.seek(data_start + e.offset + 4)
                        inflate(f, f.read(1)[0], e.packed - 7 - 5, e.size, o)
                if os.path.getsize(target) != e.size:
                    raise SystemExit(f"{e.path}: {os.path.getsize(target)} bytes written, the list says {e.size}")
                print(f"{e.size}\t{e.path}")
        print(f"# layout {version}: {len(chosen)} of {len(entries)} files", file=sys.stderr)
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
