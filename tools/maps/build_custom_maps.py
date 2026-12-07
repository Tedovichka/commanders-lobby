"""Builds the lobby's custom maps from the maps of the game:

    python3 build_custom_maps.py <Zero Hour folder> <custom maps folder>

Each custom map gets a folder with its .map and .tga, as the lobby serves them and the game reads
them from its Maps folder. The source maps come from MapsZH.big, so only this script is in the
repository, not the maps.
"""

import os
import struct
import sys
import tempfile

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import tile_map  # noqa: E402

# (source map folder in MapsZH.big, custom map folder)
CUSTOM_MAPS = [
    ('Destruction Station', 'Destruction Station 32'),
]


def read_big(path):
    """The files of a BIG archive: name -> (offset, size). Names use backslashes."""
    data = open(path, 'rb').read()
    if data[:4] not in (b'BIGF', b'BIG4'):
        raise ValueError(f'{path} is not a BIG archive')
    count = struct.unpack('>I', data[8:12])[0]
    files = {}
    pos = 16
    for _ in range(count):
        offset, size = struct.unpack('>II', data[pos:pos + 8])
        end = data.index(b'\0', pos + 8)
        files[data[pos + 8:end].decode('latin-1').lower()] = (offset, size)
        pos = end + 1
    return data, files


def main(argv):
    if len(argv) != 3:
        print(__doc__)
        return 2
    game, output = argv[1], argv[2]
    data, files = read_big(os.path.join(game, 'MapsZH.big'))
    with tempfile.TemporaryDirectory() as scratch:
        for source, target in CUSTOM_MAPS:
            extracted = {}
            for extension in ('map', 'tga'):
                name = f'maps\\{source.lower()}\\{source.lower()}.{extension}'
                if name not in files:
                    raise SystemExit(f'{name} is not in MapsZH.big')
                offset, size = files[name]
                extracted[extension] = os.path.join(scratch, f'{source}.{extension}')
                with open(extracted[extension], 'wb') as out:
                    out.write(data[offset:offset + size])
            result = tile_map.main(['tile_map.py', extracted['map'], extracted['tga'], os.path.join(output, target), target])
            if result != 0:
                return result
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
