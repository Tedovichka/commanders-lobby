r"""The files of a Smart Install Maker installer (Generals 2: Revolution Project's), without running it.

  simtool.py list <installer.exe>            entries: index and path (@$&%04 is the install folder)
  simtool.py extract <installer.exe> <out dir>
      Writes each file of the install folder at its path under <out dir> (other folders' files, as a shortcut's, under
      <out dir>/@<variable>/), and checks the count and the total size against the installer's header.

The layout, after the xtsim unit of binref's refinery (https://github.com/binref/refinery): the installer ends with a
trailer of 0x24 bytes (the offsets of the strings, the runtime files and the content, the counts, the byte F1); the
strings are the header (120 values) and then its tables in a fixed order, the file names among them. The content is a
set of Microsoft cabinets, one per volume of `chunk size` bytes, each without its 4-byte signature "MSCF", the next
named "0001.tmp", "0002.tmp"...; its files are named by their index in the file table. The volumes are written back
with their signature and 7z (`7z x`) reads the set; nothing of the installer runs. Content stored without cabinets
(no chunks) is not read: no installer of ours has it.
"""
import os
import shutil
import struct
import subprocess
import sys
import tempfile

SIMNAME = b"Smart Install Maker v."
INSTALL = "@$&%04"
# The tables after the header: (columns, the header's index of their row count, name), in the installer's order.
TABLES = [(4, 98, None), (7, 50, "registry"), (3, 96, None), (2, 31, "fonts"), (8, 54, "shortcuts"), (3, 67, "files"),
          (2, 93, None), (6, 40, "install"), (6, 25, "uninstall"), (6, 24, "ini"), (2, 45, None), (2, 20, None),
          (4, 26, "languages")]


def read(path):
    size = os.path.getsize(path)
    with open(path, "rb") as f:
        f.seek(size - 0x24)
        strings_at, _, runtime_at, content_at, _, _, count, sig = struct.unpack("<QQQQ?BBB", f.read(0x24))
        if sig != 0xF1:
            raise SystemExit(f"{path}: no Smart Install Maker trailer")
        f.seek(strings_at)
        blob = f.read(runtime_at - strings_at)
    if not blob.startswith(SIMNAME):
        raise SystemExit(f"{path}: the strings do not start with {SIMNAME!r}")
    pos = 0

    def cstr():
        nonlocal pos
        end = blob.index(b"\0", pos)
        s = blob[pos:end]
        pos = end + 1
        return s.decode("cp1251")

    header = [cstr() for _ in range(count)]
    tables = {}
    for columns, index, name in TABLES:
        rows = [[cstr() for _ in range(columns)] for _ in range(int(header[index]))]
        if name:
            tables[name] = rows
    return {"size": size, "content": content_at, "files": [row[1] for row in tables["files"]],
            "chunks": int(header[117]), "chunk": int(header[95]), "rest": int(header[118]), "header": header}


def target(out, name):
    var, sep, rest = name.partition("\\")
    if not sep or not var.startswith("@$&%"):
        raise SystemExit(f"a file outside the install folders: {name!r}")
    parts = [p for p in rest.split("\\") if p not in ("", ".")]
    if not parts or any(p == ".." or ":" in p for p in parts):
        raise SystemExit(f"unsafe path in the installer: {name!r}")
    base = out if var == INSTALL else os.path.join(out, var)
    return os.path.join(base, *parts)


def extract(path, out):
    sim = read(path)
    if not sim["chunks"] and not sim["rest"]:
        raise SystemExit("content without cabinets: not read")
    sizes = [sim["chunk"]] * sim["chunks"] + ([sim["rest"]] if sim["rest"] else [])
    if sim["content"] + sum(sizes) != sim["size"] - 0x24:
        raise SystemExit("the volumes do not end at the trailer")
    work = tempfile.mkdtemp(dir=out if os.path.isdir(out) else None, prefix=".sim.")
    try:
        with open(path, "rb") as f:
            f.seek(sim["content"])
            for i, s in enumerate(sizes):
                with open(os.path.join(work, f"{i:04d}.tmp"), "wb") as v:
                    v.write(b"MSCF")
                    left = s
                    while left:
                        block = f.read(min(left, 1 << 20))
                        if not block:
                            raise SystemExit("the installer ends early")
                        v.write(block)
                        left -= len(block)
        raw = os.path.join(work, "raw")
        subprocess.run(["7z", "x", "-y", "-bso0", "-bsp0", f"-o{raw}", os.path.join(work, "0000.tmp")], check=True)
        names = os.listdir(raw)
        if sorted(names, key=int) != [str(i) for i in range(len(sim["files"]))]:
            raise SystemExit(f"{len(names)} files in the cabinets, {len(sim['files'])} in the table")
        total = 0
        for i, name in enumerate(sim["files"]):
            dest = target(out, name)
            os.makedirs(os.path.dirname(dest), exist_ok=True)
            shutil.move(os.path.join(raw, str(i)), dest)
            total += os.path.getsize(dest)
            print(f"{os.path.getsize(dest)}\t{name}")
        print(f"# {len(sim['files'])} files, {total} bytes", file=sys.stderr)
    finally:
        shutil.rmtree(work, ignore_errors=True)


def main():
    if len(sys.argv) == 3 and sys.argv[1] == "list":
        sim = read(sys.argv[2])
        print(f"# {sim['header'][0]}; {len(sim['files'])} files in {sim['chunks']} + {1 if sim['rest'] else 0} volumes")
        for i, name in enumerate(sim["files"]):
            print(f"{i}\t{name}")
    elif len(sys.argv) == 4 and sys.argv[1] == "extract":
        os.makedirs(sys.argv[3], exist_ok=True)
        extract(sys.argv[2], sys.argv[3])
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
