using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using Lobby.Contracts;

namespace Lobby.Client.Services;

/// <summary>
/// A map as the game shows it before a game: its picture, its size, and where the players start
/// and the supplies and tech buildings stand, as shares of the width and the height from the top left.
/// </summary>
public sealed record MapPicture(Bitmap? Image, double Width, double Height, IReadOnlyList<Point> Starts, IReadOnlyList<Point> Supplies, IReadOnlyList<Point> Techs);

/// <summary>
/// Reads the maps out of the game, as its skirmish menu does: the maps of the game are in MapsZH.big,
/// each with its picture, and MapCache.ini there has their sizes and start positions. A custom map
/// is a .map and a .tga in Maps of the game folder, where the lobby put it; its start positions come
/// out of the .map itself.
/// </summary>
public sealed partial class MapArt
{
    private readonly Func<string?> _gameDirectory;
    private readonly Dictionary<string, Task<MapPicture?>> _pictures = new();
    private readonly object _lock = new();
    private OfficialMaps? _official;

    public MapArt(Func<string?> gameDirectory)
    {
        _gameDirectory = gameDirectory;
    }

    /// <summary>The picture of the map, or null when the game does not have it.</summary>
    public Task<MapPicture?> GetAsync(MapInfo map)
    {
        lock (_lock)
        {
            if (!_pictures.TryGetValue(map.Id, out Task<MapPicture?>? task) || (task.IsCompleted && task.Result is null && map.IsCustom))
            {
                task = LoadAsync(map);
                _pictures[map.Id] = task;
            }
            return task;
        }
    }

    private async Task<MapPicture?> LoadAsync(MapInfo map)
    {
        Loaded? loaded = await Task.Run(() =>
        {
            try
            {
                return map.IsCustom ? LoadCustom(map) : LoadOfficial(map);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or IndexOutOfRangeException)
            {
                ClientLog.Write($"The picture of the map {map.Id} could not be read: {exception.Message}");
                return null;
            }
        });
        if (loaded is null)
            return null;
        // Bitmaps are made where they are drawn.
        Bitmap? image = loaded.Pixels is null ? null : await Dispatcher.UIThread.InvokeAsync(() => ToBitmap(loaded.Pixels, loaded.PixelWidth, loaded.PixelHeight));
        return new MapPicture(image, loaded.Layout.Width, loaded.Layout.Height, loaded.Layout.Starts, loaded.Layout.Supplies, loaded.Layout.Techs);
    }

    private sealed record Layout(double Width, double Height, IReadOnlyList<Point> Starts, IReadOnlyList<Point> Supplies, IReadOnlyList<Point> Techs);

    private sealed record Loaded(Layout Layout, byte[]? Pixels, int PixelWidth, int PixelHeight);

    private static WriteableBitmap ToBitmap(byte[] bgra, int width, int height)
    {
        var bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
        using ILockedFramebuffer buffer = bitmap.Lock();
        for (int y = 0; y < height; ++y)
            System.Runtime.InteropServices.Marshal.Copy(bgra, y * width * 4, buffer.Address + y * buffer.RowBytes, width * 4);
        return bitmap;
    }

    // ------------------------------------------------------------------------------------------
    // The maps of the game

    private sealed class OfficialMaps
    {
        public required string Archive { get; init; }
        public required Dictionary<string, (long Offset, int Size)> Files { get; init; }
        /// <summary>By the folder of the map, letters and digits only.</summary>
        public required Dictionary<string, (string Folder, Layout Layout)> Layouts { get; init; }
    }

    private Loaded? LoadOfficial(MapInfo map)
    {
        OfficialMaps? official = Official();
        if (official is null)
            return null;
        if (!official.Layouts.TryGetValue(Key(map.Id), out var found) && !official.Layouts.TryGetValue(Key(map.Name), out found))
            return null;
        byte[]? tga = null;
        if (official.Files.TryGetValue($"maps\\{found.Folder}\\{found.Folder}.tga", out var entry))
        {
            using FileStream file = File.OpenRead(official.Archive);
            file.Seek(entry.Offset, SeekOrigin.Begin);
            tga = new byte[entry.Size];
            file.ReadExactly(tga);
        }
        return WithPicture(found.Layout, tga);
    }

    private OfficialMaps? Official()
    {
        lock (_lock)
        {
            if (_official is not null)
                return _official;
        }
        string? game = _gameDirectory();
        string archive = game is null ? "" : Path.Combine(game, "MapsZH.big");
        if (!File.Exists(archive))
            return null;
        Dictionary<string, (long Offset, int Size)> files = ReadArchiveIndex(archive);
        var layouts = new Dictionary<string, (string Folder, Layout Layout)>();
        if (files.TryGetValue("maps\\mapcache.ini", out var cache))
        {
            using FileStream file = File.OpenRead(archive);
            file.Seek(cache.Offset, SeekOrigin.Begin);
            var bytes = new byte[cache.Size];
            file.ReadExactly(bytes);
            foreach ((string path, Layout layout) in ReadMapCache(Encoding.Latin1.GetString(bytes)))
            {
                string[] parts = path.Split('\\');
                if (parts.Length >= 3)
                    layouts[Key(parts[1])] = (parts[1], layout);
            }
        }
        var official = new OfficialMaps { Archive = archive, Files = files, Layouts = layouts };
        lock (_lock)
            _official = official;
        return official;
    }

    /// <summary>The files of a BIG archive by their lower case names: offset and size.</summary>
    private static Dictionary<string, (long Offset, int Size)> ReadArchiveIndex(string path)
    {
        using FileStream file = File.OpenRead(path);
        var header = new byte[16];
        file.ReadExactly(header);
        if (header[0] != 'B' || header[1] != 'I' || header[2] != 'G')
            throw new InvalidDataException("not a BIG archive");
        int count = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(8));
        int firstFile = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(12));
        var index = new byte[Math.Max(0, firstFile - 16)];
        file.ReadExactly(index);
        var files = new Dictionary<string, (long, int)>(count);
        int at = 0;
        for (int i = 0; i < count && at + 8 < index.Length; ++i)
        {
            uint offset = BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(at));
            int size = BinaryPrimitives.ReadInt32BigEndian(index.AsSpan(at + 4));
            int end = Array.IndexOf(index, (byte)0, at + 8);
            if (end < 0)
                break;
            files[Encoding.Latin1.GetString(index, at + 8, end - at - 8).ToLowerInvariant()] = (offset, size);
            at = end + 1;
        }
        return files;
    }

    [GeneratedRegex(@"X:(-?[0-9.]+)\s+Y:(-?[0-9.]+)")]
    private static partial Regex CoordPattern();

    /// <summary>The entries of a MapCache.ini of the game: the path of the map and its layout.</summary>
    private static IEnumerable<(string Path, Layout Layout)> ReadMapCache(string text)
    {
        string? path = null;
        Point low = default, high = default;
        var starts = new SortedDictionary<int, Point>();
        var supplies = new List<Point>();
        var techs = new List<Point>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.Trim();
            if (line.StartsWith("MapCache ", StringComparison.Ordinal))
            {
                path = DecodeCacheName(line[9..].Trim()).ToLowerInvariant();
                starts.Clear();
                supplies = new List<Point>();
                techs = new List<Point>();
                continue;
            }
            if (path is null)
                continue;
            if (line == "END")
            {
                var layout = Normalized(low, high, starts.Values, supplies, techs);
                if (layout is not null)
                    yield return (path, layout);
                path = null;
                continue;
            }
            int equals = line.IndexOf('=');
            if (equals < 0)
                continue;
            string key = line[..equals].Trim();
            Match coord = CoordPattern().Match(line, equals);
            if (!coord.Success)
                continue;
            var point = new Point(double.Parse(coord.Groups[1].Value, CultureInfo.InvariantCulture), double.Parse(coord.Groups[2].Value, CultureInfo.InvariantCulture));
            if (key == "extentMin")
                low = point;
            else if (key == "extentMax")
                high = point;
            else if (key == "supplyPosition")
                supplies.Add(point);
            else if (key == "techPosition")
                techs.Add(point);
            else if (key.StartsWith("Player_", StringComparison.Ordinal) && key.EndsWith("_Start", StringComparison.Ordinal)
                && int.TryParse(key.AsSpan(7, key.Length - 13), NumberStyles.Integer, CultureInfo.InvariantCulture, out int number))
                starts[number] = point;
        }
    }

    /// <summary>MapCache.ini writes the paths with _XX for every other character, like _5C for \.</summary>
    private static string DecodeCacheName(string name)
    {
        var text = new StringBuilder(name.Length);
        for (int i = 0; i < name.Length; ++i)
        {
            if (name[i] == '_' && i + 2 < name.Length && int.TryParse(name.AsSpan(i + 1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
            {
                text.Append((char)code);
                i += 2;
            }
            else
                text.Append(name[i]);
        }
        return text.ToString();
    }

    /// <summary>World positions as shares of the map from the top left: the game has y upwards.</summary>
    private static Layout? Normalized(Point low, Point high, IEnumerable<Point> starts, IEnumerable<Point> supplies, IEnumerable<Point> techs)
    {
        double width = high.X - low.X;
        double height = high.Y - low.Y;
        if (width <= 0 || height <= 0)
            return null;
        // A start beyond the edge of the playing field, as the bases of the computer on maps of Art of
        // Defense have, shows at the edge of the picture.
        const double Edge = 0.04;
        Point Share(Point p) => new(Math.Clamp((p.X - low.X) / width, Edge, 1 - Edge), Math.Clamp(1 - (p.Y - low.Y) / height, Edge, 1 - Edge));
        return new Layout(width, height, starts.Select(Share).ToList(), supplies.Select(Share).ToList(), techs.Select(Share).ToList());
    }

    /// <summary>Letters and digits only, lower case: the id "tournament-desert" finds the folder "Tournament Desert".</summary>
    private static string Key(string name) => new(name.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static Loaded WithPicture(Layout layout, byte[]? tga)
    {
        if (tga is not null && DecodeTga(tga) is (byte[] pixels, int width, int height))
            return new Loaded(layout, pixels, width, height);
        return new Loaded(layout, null, 0, 0);
    }

    // ------------------------------------------------------------------------------------------
    // Custom maps

    private Loaded? LoadCustom(MapInfo map)
    {
        string? game = _gameDirectory();
        if (game is null || map.Files is null)
            return null;
        // The names come from the lobby, as for the download: only files in the folder of the map.
        string? folder = MapFolders.Inside(Path.Combine(game, "Maps"), map.Folder);
        MapFileInfo? mapFile = map.Files.FirstOrDefault(f => f.Name.EndsWith(".map", StringComparison.OrdinalIgnoreCase));
        string? mapPath = folder is not null && mapFile is not null ? MapFolders.Inside(folder, mapFile.Name) : null;
        if (folder is null || mapPath is null || !File.Exists(mapPath))
            return null;
        Layout? layout = ReadMapFile(File.ReadAllBytes(mapPath));
        if (layout is null)
            return null;
        MapFileInfo? picture = map.Files.FirstOrDefault(f => f.Name.EndsWith(".tga", StringComparison.OrdinalIgnoreCase));
        string? picturePath = picture is not null ? MapFolders.Inside(folder, picture.Name) : null;
        byte[]? tga = picturePath is not null && File.Exists(picturePath) ? File.ReadAllBytes(picturePath) : null;
        return WithPicture(layout, tga);
    }

    // The objects that the skirmish menu marks on the picture: KindOf SUPPLY_SOURCE_ON_PREVIEW and TECH_BUILDING.
    private static readonly HashSet<string> SupplyObjects = new(StringComparer.OrdinalIgnoreCase) { "SupplyDock", "SupplyPile", "SupplyPileSmall", "SupplyWarehouse", "ToxinRepository" };

    private static bool IsTech(string name) => name.StartsWith("Tech", StringComparison.OrdinalIgnoreCase);

    /// <summary>The size and the start positions out of a .map file, which is a file of data chunks.</summary>
    private static Layout? ReadMapFile(byte[] data)
    {
        if (data.Length > 8 && data[0] == 'E' && data[1] == 'A' && data[2] == 'R' && data[3] == 0)
            data = RefPack.Decompress(data.AsSpan(8), BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4)));
        var reader = new ChunkReader(data);
        if (reader.Ascii(4) != "CkMp")
            throw new InvalidDataException("not a map file");
        int names = reader.Int();
        var nameOf = new Dictionary<int, string>(names);
        for (int i = 0; i < names; ++i)
        {
            string name = reader.Ascii(reader.Byte());
            nameOf[reader.Int()] = name;
        }

        int mapWidth = 0, mapHeight = 0;
        var waypoints = new Dictionary<string, Point>(StringComparer.OrdinalIgnoreCase);
        var supplies = new List<Point>();
        var techs = new List<Point>();
        while (reader.Left >= 10)
        {
            (string chunk, int version, int size) = reader.Chunk(nameOf);
            int end = reader.Position + size;
            if (chunk == "HeightMapData")
            {
                int width = reader.Int();
                int height = reader.Int();
                int border = version >= 3 ? reader.Int() : 0;
                mapWidth = width - 2 * border;
                mapHeight = height - 2 * border;
            }
            else if (chunk == "ObjectsList")
            {
                while (reader.Position < end)
                {
                    (string inner, int objectVersion, int objectSize) = reader.Chunk(nameOf);
                    int objectEnd = reader.Position + objectSize;
                    if (inner == "Object")
                    {
                        var position = new Point(reader.Float(), reader.Float());
                        reader.Float(); // z
                        reader.Float(); // angle
                        reader.Int();   // flags
                        string template = reader.Ascii(reader.UShort());
                        string? waypoint = null;
                        bool isWaypoint = false;
                        if (objectVersion >= 2)
                        {
                            int entries = reader.UShort();
                            for (int i = 0; i < entries; ++i)
                            {
                                int keyAndType = reader.Int();
                                string key = nameOf.GetValueOrDefault(keyAndType >> 8, "");
                                switch (keyAndType & 0xFF)
                                {
                                    case 0: reader.Byte(); break;
                                    case 1: reader.Int(); isWaypoint |= key == "waypointID"; break;
                                    case 2: reader.Float(); break;
                                    case 3:
                                        string value = reader.Ascii(reader.UShort());
                                        if (key == "waypointName")
                                            waypoint = value;
                                        break;
                                    case 4: reader.Skip(reader.UShort() * 2); break;
                                    default: throw new InvalidDataException("a broken dictionary");
                                }
                            }
                        }
                        if (isWaypoint && waypoint is not null)
                            waypoints[waypoint] = position;
                        else if (SupplyObjects.Contains(template))
                            supplies.Add(position);
                        else if (IsTech(template))
                            techs.Add(position);
                    }
                    reader.Position = objectEnd;
                }
            }
            reader.Position = end;
        }
        var starts = new List<Point>();
        for (int i = 1; waypoints.TryGetValue($"Player_{i}_Start", out Point start); ++i)
            starts.Add(start);
        const double GridWidth = 10.0; // MAP_XY_FACTOR of the game
        return Normalized(new Point(0, 0), new Point(mapWidth * GridWidth, mapHeight * GridWidth), starts, supplies, techs);
    }

    private sealed class ChunkReader
    {
        private readonly byte[] _data;

        public ChunkReader(byte[] data) => _data = data;

        public int Position { get; set; }

        public int Left => _data.Length - Position;

        public (string Name, int Version, int Size) Chunk(Dictionary<int, string> names)
        {
            int id = Int();
            int version = UShort();
            int size = Int();
            if (size < 0 || size > Left)
                throw new InvalidDataException("a chunk past the end");
            return (names.GetValueOrDefault(id, ""), version, size);
        }

        public int Byte() => _data[Position++];

        public int UShort()
        {
            int value = BinaryPrimitives.ReadUInt16LittleEndian(_data.AsSpan(Position));
            Position += 2;
            return value;
        }

        public int Int()
        {
            int value = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(Position));
            Position += 4;
            return value;
        }

        public float Float()
        {
            float value = BinaryPrimitives.ReadSingleLittleEndian(_data.AsSpan(Position));
            Position += 4;
            return value;
        }

        public string Ascii(int length)
        {
            string value = Encoding.Latin1.GetString(_data, Position, length);
            Position += length;
            return value;
        }

        public void Skip(int count) => Position += count;
    }

    /// <summary>The compression of the game's files, "EAR" and a RefPack stream.</summary>
    private static class RefPack
    {
        public static byte[] Decompress(ReadOnlySpan<byte> source, int size)
        {
            var output = new byte[size];
            int i = 0, o = 0;
            int flags = source[i];
            i += 2; // flags and 0xFB
            i += (flags & 0x80) != 0 ? 4 : 3; // the size again
            if ((flags & 0x01) != 0)
                i += (flags & 0x80) != 0 ? 4 : 3; // the compressed size
            while (i < source.Length && o < size)
            {
                int b0 = source[i++];
                int literal, length = 0, distance = 0;
                if (b0 < 0x80)
                {
                    int b1 = source[i++];
                    literal = b0 & 3;
                    length = ((b0 & 0x1C) >> 2) + 3;
                    distance = ((b0 & 0x60) << 3) + b1 + 1;
                }
                else if (b0 < 0xC0)
                {
                    int b1 = source[i++], b2 = source[i++];
                    literal = b1 >> 6;
                    length = (b0 & 0x3F) + 4;
                    distance = ((b1 & 0x3F) << 8) + b2 + 1;
                }
                else if (b0 < 0xE0)
                {
                    int b1 = source[i++], b2 = source[i++], b3 = source[i++];
                    literal = b0 & 3;
                    length = ((b0 & 0x0C) << 6) + b3 + 5;
                    distance = ((b0 & 0x10) << 12) + (b1 << 8) + b2 + 1;
                }
                else if (b0 < 0xFC)
                {
                    literal = ((b0 & 0x1F) << 2) + 4;
                }
                else
                {
                    literal = b0 & 3;
                    source.Slice(i, literal).CopyTo(output.AsSpan(o));
                    o += literal;
                    break;
                }
                source.Slice(i, literal).CopyTo(output.AsSpan(o));
                i += literal;
                o += literal;
                for (int k = 0; k < length; ++k, ++o)
                    output[o] = output[o - distance];
            }
            return output;
        }
    }

    /// <summary>The pixels of a TGA picture, top row first, as BGRA: true color, plain or run length coded.</summary>
    private static (byte[] Pixels, int Width, int Height)? DecodeTga(byte[] tga)
    {
        if (tga.Length < 18)
            return null;
        int idLength = tga[0];
        int type = tga[2];
        int width = BinaryPrimitives.ReadUInt16LittleEndian(tga.AsSpan(12));
        int height = BinaryPrimitives.ReadUInt16LittleEndian(tga.AsSpan(14));
        int bits = tga[16];
        bool topFirst = (tga[17] & 0x20) != 0;
        if ((type != 2 && type != 10) || (bits != 24 && bits != 32) || width == 0 || height == 0 || width > 4096 || height > 4096)
            return null;
        int bytesPerPixel = bits / 8;
        var pixels = new byte[width * height * 4];
        int at = 18 + idLength + (tga[1] != 0 ? BinaryPrimitives.ReadUInt16LittleEndian(tga.AsSpan(5)) * ((tga[7] + 7) / 8) : 0);
        int count = width * height;
        int n = 0;
        void Put(int index, int from)
        {
            int x = index % width;
            int y = index / width;
            int row = topFirst ? y : height - 1 - y;
            int target = (row * width + x) * 4;
            pixels[target] = tga[from];
            pixels[target + 1] = tga[from + 1];
            pixels[target + 2] = tga[from + 2];
            pixels[target + 3] = 255;
        }
        if (type == 2)
        {
            if (at + count * bytesPerPixel > tga.Length)
                return null;
            for (; n < count; ++n)
                Put(n, at + n * bytesPerPixel);
        }
        else
        {
            while (n < count && at < tga.Length)
            {
                int header = tga[at++];
                int run = (header & 0x7F) + 1;
                if ((header & 0x80) != 0)
                {
                    for (int k = 0; k < run && n < count; ++k)
                        Put(n++, at);
                    at += bytesPerPixel;
                }
                else
                {
                    for (int k = 0; k < run && n < count; ++k, at += bytesPerPixel)
                        Put(n++, at);
                }
            }
        }
        return (pixels, width, height);
    }
}
