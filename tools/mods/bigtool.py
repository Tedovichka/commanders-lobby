r"""BIG archives of Generals (BIGF), for the Contra prototype.

  bigtool.py list <archive>                  entries: size and path
  bigtool.py merge <out dir> <max bytes> <prefix> <archive>...
      Files of the archives, lowest priority first: a later archive's copy of a path replaces an earlier one, as the
      first archive in the game's load order wins. Writes <prefix>NN.big, each at most <max bytes>, no path in two of
      them, and <out dir>/manifest.tsv with the path, size, sha1 and the archive each file came from. Each file is
      copied byte for byte: the merge changes the container, not the mod.
  bigtool.py verify <out dir> [--loose <archive>] <archive>...
      Checks a merge against its sources, apart from the order merge was given: the winner of each path again from the
      sources' names alone, as the game orders the archives of its folder (names lowercased, .ctr or .gib read as .big, the
      first one that has a file wins; and the same with Windows' uppercase order), then each file of the merged
      archives against that winner's bytes (SHA-1), and every winning path present once. --loose: the mod's loose files
      packed (pack-dir), which win over every archive as loose files of the game's folder do.
  bigtool.py extract <archive> <out dir> <path>...   copies the named entries out (paths as listed)
  bigtool.py pack <out.big> <path in archive>=<file>...   a new archive of these files
  bigtool.py pack-dir <out.big> <folder>     a new archive of the regular files under the folder, named by their paths
"""
import hashlib
import os
import struct
import sys


def entries(path):
    with open(path, "rb") as f:
        head = f.read(16)
        if head[:4] not in (b"BIGF", b"BIG4"):
            raise SystemExit(f"{path}: not a BIG archive ({head[:4]!r})")
        count = struct.unpack(">I", head[8:12])[0]
        out = []
        for _ in range(count):
            offset, size = struct.unpack(">II", f.read(8))
            name = bytearray()
            while True:
                c = f.read(1)
                if not c:
                    raise SystemExit(f"{path}: truncated directory")
                if c == b"\0":
                    break
                name += c
            out.append((name.decode("latin-1"), offset, size))
        return out


def key(name):
    return name.replace("/", "\\").lower()


def write_big(path, files):
    """files: list of (name, source archive, offset, size)."""
    names = [n.encode("latin-1") for n, _, _, _ in files]
    header_size = 16 + sum(8 + len(n) + 1 for n in names) + 8  # + "L253" and 4 bytes, as EA's archives have
    total = header_size + sum(s for _, _, _, s in files)
    with open(path, "wb") as out:
        out.write(b"BIGF" + struct.pack("<I", total) + struct.pack(">II", len(files), header_size))
        offset = header_size
        for n, (_, _, _, size) in zip(names, files):
            out.write(struct.pack(">II", offset, size) + n + b"\0")
            offset += size
        out.write(b"L253" + b"\0" * 4)
        handles = {}
        for _, src, off, size in files:
            f = handles.get(src) or handles.setdefault(src, open(src, "rb"))
            f.seek(off)
            left = size
            while left:
                block = f.read(min(left, 1 << 20))
                out.write(block)
                left -= len(block)
        for f in handles.values():
            f.close()
    return total


def sha1_of(src, off, size):
    h = hashlib.sha1()
    with open(src, "rb") as f:
        f.seek(off)
        left = size
        while left:
            block = f.read(min(left, 1 << 20))
            h.update(block)
            left -= len(block)
    return h.hexdigest()


def game_order(archives, upper=False):
    """The archives as the game takes them from its folder, the first one winning: names compared lowercased
    (FileSystem::comparePath), or uppercased as Windows sorts them. Another kind than .big (Contra's .ctr, ShockWave's
    .gib) is read as the .big its launcher makes of it."""
    def name(a):
        n = os.path.basename(a)
        n = os.path.splitext(n)[0] + ".big" if os.path.splitext(n)[1].lower() in (".ctr", ".gib") else n
        return n.upper() if upper else n.lower()
    return sorted(archives, key=name)


def verify(out, archives, loose=None):
    winners = []
    for upper in (False, True):
        w = {}
        for arc in ([loose] if loose else []) + game_order(archives, upper):
            # Inside one archive the last entry of a path wins (ArchiveFile::addFile), Contra X's Maps has one twice.
            inside = {key(name): (arc, off, size) for name, off, size in entries(arc)}
            for k, v in inside.items():
                w.setdefault(k, v)
        winners.append(w)
    differ = [k for k in winners[0] if winners[0][k][0] != winners[1][k][0]]
    if differ:
        raise SystemExit(f"{len(differ)} paths win from another archive in Windows' order, e.g. {differ[0]}")
    winner = winners[0]
    seen, bad = set(), []
    for big in sorted(n for n in os.listdir(out) if n.lower().endswith(".big")):
        with open(os.path.join(out, big), "rb") as f:
            for name, off, size in entries(os.path.join(out, big)):
                k = key(name)
                if k in seen:
                    bad.append(f"{name}: in two merged archives")
                seen.add(k)
                if k not in winner:
                    bad.append(f"{name}: in no source")
                    continue
                f.seek(off)
                got = hashlib.sha1(f.read(size)).hexdigest()
                arc, woff, wsize = winner[k]
                if wsize != size or got != sha1_of(arc, woff, wsize):
                    bad.append(f"{name}: differs from {os.path.basename(arc)}")
    missing = [k for k in winner if k not in seen]
    for line in bad[:20] + [f"{k}: missing" for k in missing[:20]]:
        print(line)
    print(f"verify: {len(seen)} files, {len(winner)} winning paths, {len(bad)} wrong, {len(missing)} missing")
    if bad or missing:
        raise SystemExit(1)


def main():
    cmd = sys.argv[1]
    if cmd == "list":
        for name, _, size in entries(sys.argv[2]):
            print(f"{size}\t{name}")
    elif cmd == "extract":
        arc, out = sys.argv[2], sys.argv[3]
        want = {key(p) for p in sys.argv[4:]}
        with open(arc, "rb") as f:
            for name, off, size in entries(arc):
                if key(name) in want:
                    dest = os.path.join(out, key(name).replace("\\", "_"))
                    f.seek(off)
                    with open(dest, "wb") as d:
                        d.write(f.read(size))
                    print(dest)
    elif cmd == "pack":
        # pack <out.big> <path in archive>=<file>...: a new archive of the given files.
        files = []
        for spec in sys.argv[3:]:
            name, src = spec.split("=", 1)
            files.append((name, src, 0, os.path.getsize(src)))
        print(write_big(sys.argv[2], files), "bytes")
    elif cmd == "pack-dir":
        folder = sys.argv[3]
        files = []
        for root, _, names in os.walk(folder):
            for n in names:
                path = os.path.join(root, n)
                if os.path.isfile(path) and not os.path.islink(path):
                    files.append((os.path.relpath(path, folder).replace(os.sep, "\\"), path, 0, os.path.getsize(path)))
        print(write_big(sys.argv[2], sorted(files, key=lambda f: key(f[0]))), "bytes,", len(files), "files")
    elif cmd == "merge":
        out, limit, prefix, archives = sys.argv[2], int(sys.argv[3]), sys.argv[4], sys.argv[5:]
        os.makedirs(out, exist_ok=True)
        winner = {}
        for arc in archives:
            for name, off, size in entries(arc):
                winner[key(name)] = (name, arc, off, size)
        origin = {k: os.path.basename(v[1]) for k, v in winner.items()}
        # Files in path order, so that a folder stays together; a new archive when the next file would pass the limit.
        groups, current, used = [], [], 16 + 8
        for k in sorted(winner):
            name, arc, off, size = winner[k]
            cost = 8 + len(name) + 1 + size
            if current and used + cost > limit:
                groups.append(current)
                current, used = [], 16 + 8
            current.append(winner[k])
            used += cost
        if current:
            groups.append(current)
        with open(os.path.join(out, "manifest.tsv"), "w") as m:
            m.write("archive\tpath\tsize\tsha1\tfrom\n")
            for i, group in enumerate(groups):
                big = f"{prefix}{i:02d}.big"
                total = write_big(os.path.join(out, big), group)
                print(f"{big}\t{len(group)} files\t{total} bytes")
                for name, arc, off, size in group:
                    m.write(f"{big}\t{name}\t{size}\t{sha1_of(arc, off, size)}\t{origin[key(name)]}\n")
    elif cmd == "verify":
        args = sys.argv[3:]
        loose = None
        if args[:1] == ["--loose"]:
            loose, args = args[1], args[2:]
        verify(sys.argv[2], args, loose)
    else:
        raise SystemExit(__doc__)


if __name__ == "__main__":
    main()
