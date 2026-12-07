"""The string labels a mod's data uses, against the string tables there are.

  labels.py <Zero Hour folder> <mod folder of .big> [<community patch folder>] [--code <labels> <substitutes>] > report.tsv

--code: a list of the labels the engine's code fetches by name (one a line) and of those of them it fetches with a
substitute text (FETCH_OR_SUBSTITUTE), which never print MISSING. They are checked like the data's.

The files of the game as the engine sees them with the mod: the Zero Hour folder's archives (ZH_Generals inside it as
well), the first one in path order that has a file wins, then the mod's archives over them. From their INI files
(Data\\INI\\...) and windows (Window\\*.wnd) every label is taken: the values of INI fields that look like
CATEGORY:Name, and the quoted ones of the windows. Each is looked up (case-insensitively, as the engine does) in:
  str    the mod's Data\\Generals.str, parsed as GameTextManager::parseStringFile does;
  csf    Data\\English\\generals.csf, the mod's when it has one, else the game's;
  cp     the Community Patch's English generals.csf, when its folder is given.
Prints a summary on stderr and one line per label: label, used in (first file), str, csf, cp.
"""
import os
import re
import struct
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
from bigtool import entries, key  # noqa: E402


def archives_of(folder, recursive=True):
    found = []
    for dirpath, _, names in os.walk(folder):
        for n in names:
            if n.lower().endswith(".big"):
                found.append(os.path.join(dirpath, n))
        if not recursive:
            break
    # The engine's order: paths compared lowercased, the first archive that has a file wins.
    return sorted(found, key=lambda p: os.path.relpath(p, folder).replace("/", "\\").lower())


def file_map(game, mod):
    files = {}
    for arc in archives_of(game):
        if arc.lower().replace("\\", "/").endswith("data/ini/inizh.big"):
            continue  # left out by the engine (BIGFileSystem)
        for name, off, size in entries(arc):
            files.setdefault(key(name), (arc, off, size))
    for arc in archives_of(mod):
        for name, off, size in entries(arc):
            files[key(name)] = (arc, off, size)
    return files


def read(loc):
    arc, off, size = loc
    with open(arc, "rb") as f:
        f.seek(off)
        return f.read(size)


WS = b" \t\n\v\f\r"


def str_table(data):
    """The blocks of a .str as GameTextManager::parseStringFile reads them, in order: [(label, text or None)], and
    whether the file ends outside a block (otherwise the engine drops the whole file). A label is any line but a blank
    one or one that starts with //. Its string is the first line that starts with a quote, read from there to the next
    quote no backslash escapes, over lines if need be (the rest of that line names its speech). Only a line that is END,
    in any case, ends the block: a block commented out with ; (Cold War Crisis) runs on into the next one, takes its
    string and ends at its END, and that next label is lost, in the engine as here."""
    pos, size = 0, len(data)

    def line():
        nonlocal pos
        if pos >= size:
            return None
        end = data.find(b"\n", pos)
        end = size if end < 0 else end
        out, pos = data[pos:end], end + 1
        return out

    blocks = []
    while (label := line()) is not None:
        label = label.strip(WS)
        if not label or label.startswith(b"//"):
            continue
        text = None
        while True:
            body = line()
            if body is None:
                blocks.append((label.decode("latin-1"), text))
                return blocks, False
            body = body.strip(WS)
            if body.startswith(b'"'):
                # readToEndOfQuote: the rest of the line with its line end, then the file from there.
                rest = body[1:] + b"\n"
                slash, out, closed = False, bytearray(), False
                for src, start in ((rest, 0), (data, pos)):
                    i = start
                    while i < len(src):
                        ch = src[i]
                        i += 1
                        if ch == 10:
                            slash, ch = False, 32
                        elif ch == 92:
                            slash = not slash
                        elif ch == 34 and not slash:
                            closed = True
                            break
                        else:
                            slash = False
                        out.append(32 if ch in WS else ch)
                    if closed:
                        break
                if not closed:
                    blocks.append((label.decode("latin-1"), text))
                    return blocks, False
                if src is data:
                    # the rest of the line in the file names the speech
                    end = data.find(b"\n", i)
                    pos = size if end < 0 else end + 1
                if text is None:
                    t = out.decode("latin-1").replace("\\n", "\n").replace('\\"', '"').replace("\\\\", "\\")
                    text = re.sub(r" +", " ", t).strip(" ")
            elif body.lower() == b"end":
                break
        blocks.append((label.decode("latin-1"), text))
    return blocks, True


def str_labels(data):
    """The labels of a .str, lower case, as the engine keeps them (str_table)."""
    return {label.lower() for label, _ in str_table(data)[0]}


def csf_table(data):
    """label (lower case) -> text of a CSF, as GameTextManager::parseCSF reads it: the first string of each label, its
    UTF-16 units stored inverted."""
    if data[:4] != b" FSC":
        raise ValueError("not a CSF")
    count = struct.unpack("<I", data[8:12])[0]
    pos = 24
    table = {}
    for _ in range(count):
        if data[pos:pos + 4] != b" LBL":
            raise ValueError("bad label at %d" % pos)
        strings, length = struct.unpack("<II", data[pos + 4:pos + 12])
        label = data[pos + 12:pos + 12 + length].decode("latin-1").lower()
        pos += 12 + length
        text = ""
        for i in range(strings):
            kind = data[pos:pos + 4]
            n = struct.unpack("<I", data[pos + 4:pos + 8])[0]
            if i == 0:
                text = bytes(~b & 0xFF for b in data[pos + 8:pos + 8 + 2 * n]).decode("utf-16-le", "replace")
            pos += 8 + 2 * n
            if kind == b"WRTS":
                m = struct.unpack("<I", data[pos:pos + 4])[0]
                pos += 4 + m
        table.setdefault(label, text)
    return table


def csf_labels(data):
    return set(csf_table(data))


LABEL = re.compile(r"\b([A-Za-z][A-Za-z0-9_]*:[A-Za-z0-9_][A-Za-z0-9_\-\.]*)")


def used_labels(files, categories):
    used = {}
    for k, loc in sorted(files.items()):
        if k.startswith("data\\ini\\") and k.endswith(".ini"):
            text = read(loc).decode("latin-1")
            for line in text.splitlines():
                line = line.split(";", 1)[0].split("//", 1)[0]
                if "=" not in line:
                    continue
                for m in LABEL.finditer(line.split("=", 1)[1]):
                    if m.group(1).split(":", 1)[0].lower() in categories:
                        used.setdefault(m.group(1).lower(), (m.group(1), k))
        elif k.startswith("window\\") and k.endswith(".wnd"):
            text = read(loc).decode("latin-1")
            for m in re.finditer(r'"([A-Za-z][A-Za-z0-9_]*:[^"\s]+)"', text):
                if m.group(1).split(":", 1)[0].lower() in categories:
                    used.setdefault(m.group(1).lower(), (m.group(1), k))
    return used


def main():
    args = sys.argv[1:]
    code = substitutes = None
    if "--code" in args:
        i = args.index("--code")
        code = {l.strip() for l in open(args[i + 1]) if l.strip()}
        substitutes = {l.strip().lower() for l in open(args[i + 2]) if l.strip()}
        del args[i:i + 3]
    game, mod = args[0], args[1]
    cp = args[2] if len(args) > 2 else None
    files = file_map(game, mod)
    strs = str_labels(read(files["data\\generals.str"])) if "data\\generals.str" in files else set()
    csf = csf_labels(read(files["data\\english\\generals.csf"]))
    cp_labels = set()
    if cp:
        for arc in archives_of(cp):
            for name, off, size in entries(arc):
                if key(name) == "data\\english\\generals.csf":
                    cp_labels = csf_labels(read((arc, off, size)))
    # The categories of labels: those the tables use (OBJECT, CONTROLBAR, GUI, ...).
    categories = {l.split(":", 1)[0] for l in strs | csf | cp_labels if ":" in l}
    used = used_labels(files, categories)
    if code:
        for l in code:
            used.setdefault(l.lower(), (l, "(engine code, with a substitute)" if l.lower() in substitutes else "(engine code)"))
    # The table the engine reads: Data\\Generals.str when there is one, else the CSF of the language (GameTextManager::init).
    has_str = "data\\generals.str" in files
    table = strs if has_str else csf
    missing = [l for l in used if l not in table]
    print("label\tused in\tstr\tcsf\tcp")
    for l, (orig, where) in sorted(used.items()):
        print(f"{orig}\t{where}\t{int(l in strs)}\t{int(l in csf)}\t{int(l in cp_labels)}")
    by_file = {}
    for l in missing:
        where = used[l][1]
        kind = "ini" if where.endswith(".ini") else "wnd" if where.endswith(".wnd") else "code+substitute" if "substitute" in where else "code"
        by_file[kind] = by_file.get(kind, 0) + 1
    print(f"tables: str {len(strs)} labels, game csf {len(csf)}, cp csf {len(cp_labels)}", file=sys.stderr)
    print(f"labels used by the INI and windows: {len(used)}; not in the mod's {'.str' if has_str else 'csf'}: {len(missing)} {by_file}; "
          f"of those in the game's csf: {sum(1 for l in missing if l in csf)}, in the cp's csf: {sum(1 for l in missing if l in cp_labels)}, "
          f"in neither: {sum(1 for l in missing if l not in csf and l not in cp_labels)}", file=sys.stderr)


if __name__ == "__main__":
    main()
