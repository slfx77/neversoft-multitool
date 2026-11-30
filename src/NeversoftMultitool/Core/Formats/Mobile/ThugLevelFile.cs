using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>Screen-engine tile modules, level maps and authored object tables.</summary>
public sealed class ThugLevelFile
{
    private ThugLevelFile(bool levelPack, ThugSpriteFile sprites, IReadOnlyList<ThugObjectType> types,
        IReadOnlyList<ThugLevel> levels)
    {
        IsLevelPack = levelPack;
        Sprites = sprites;
        ObjectTypes = types;
        Levels = levels;
    }

    public bool IsLevelPack { get; }
    public ThugSpriteFile Sprites { get; }
    public IReadOnlyList<ThugObjectType> ObjectTypes { get; }
    public IReadOnlyList<ThugLevel> Levels { get; }

    public static ThugLevelFile Read(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Read(source.ReadBytes, name => source.TryReadCompanion(name));
    }

    internal static ThugLevelFile Read(Func<byte[]> readMaps, Func<string, byte[]?> readCompanion)
    {
        byte[] Required(string name)
        {
            return readCompanion(name)
                   ?? throw new InvalidDataException($"THUG scene companion {name} is missing.");
        }

        var beach = readCompanion("beach.mod");
        var garden = readCompanion("garden.mod");
        if ((beach is null) == (garden is null))
        {
            throw new InvalidDataException("THUG scene resource family is missing or ambiguous.");
        }

        var levelPack = garden is not null;
        var firstTheme = levelPack ? "garden" : "beach";
        var otherTheme = levelPack ? "frisco" : "street";
        var sets = new[]
        {
            ParseTileSet(firstTheme, garden ?? beach!, Required(firstTheme + ".png")),
            ParseTileSet(otherTheme, Required(otherTheme + ".mod"), Required(otherTheme + ".png"))
        };
        var sprites = ThugSpriteFile.Parse(Required("anim.anm"), Required("anim0.spr"), Required("anim0.pal"),
            Required("anim1.png"));
        // The Level Pack keeps bg0/bg1 PNGs but removes the backdrop loader
        // and draw call. Do not turn those unreferenced assets into a sky layer.
        var backdrops = levelPack
            ? Array.Empty<ThugImage>()
            : new[]
            {
                DecodeImage("bg1.png", Required("bg1.png"), false),
                DecodeImage("bg0.png", Required("bg0.png"), false)
            };
        return Parse(readMaps(), Required("objects.obj"), Required("objects.dat"), sprites, sets, backdrops,
            levelPack);
    }

    public static ThugLevelFile Parse(byte[] maps, byte[] objects, byte[] typeData, ThugSpriteFile sprites,
        IReadOnlyList<ThugTileSet> tileSets, IReadOnlyList<ThugImage> backdrops, bool levelPack)
    {
        ArgumentNullException.ThrowIfNull(maps);
        ArgumentNullException.ThrowIfNull(objects);
        ArgumentNullException.ThrowIfNull(typeData);
        ArgumentNullException.ThrowIfNull(sprites);
        ArgumentNullException.ThrowIfNull(tileSets);
        ArgumentNullException.ThrowIfNull(backdrops);
        if (maps.Length is 0 or > 1_048_576 || objects.Length is 0 or > 65_535)
        {
            throw new InvalidDataException("THUG map/object file length is outside the supported bounds.");
        }

        if (tileSets.Count != 2 || (!levelPack && backdrops.Count != 2))
        {
            throw new InvalidDataException(
                "THUG scene requires two alternating tile sets and the original game's two backdrops.");
        }

        if (typeData.Length != 290 || Read16(typeData, 0) != 288)
        {
            throw new InvalidDataException("THUG objects.dat must contain 36 eight-byte type definitions.");
        }

        var types = Enumerable.Range(0, 36).Select(index => new ThugObjectType(index,
            typeData.AsSpan(2 + index * 8, 8).ToArray().Select(value => (sbyte)value).ToArray())).ToArray();
        var levels = new List<ThugLevel>();
        var mapOffset = 0;
        var objectOffset = 0;
        while (mapOffset < maps.Length)
        {
            if (levels.Count >= 32 || maps.Length - mapOffset < 4)
            {
                throw new InvalidDataException("THUG level header is truncated or level count is excessive.");
            }

            var fileOffset = mapOffset;
            var marker = maps[mapOffset++];
            var width = maps[mapOffset++];
            var height = maps[mapOffset++];
            var bits = maps[mapOffset++];
            if (marker != 1 || bits != 8 || width == 0 || height == 0)
            {
                throw new InvalidDataException("Unsupported THUG level marker, dimensions or index width.");
            }

            var area = width * height;
            if (area > maps.Length - mapOffset || (long)area * 512 > 16 * 1024 * 1024)
            {
                throw new InvalidDataException("THUG module map exceeds its source or sixteen-megapixel render limit.");
            }

            var set = tileSets[levels.Count % 2];
            var ids = maps.AsSpan(mapOffset, area).ToArray().Select(value => (int)value).ToArray();
            if (ids.Any(index => index >= set.Modules.Count))
            {
                throw new InvalidDataException($"THUG level {levels.Count} references a missing {set.Name} module.");
            }

            mapOffset += area;
            if (objectOffset >= objects.Length)
            {
                throw new InvalidDataException("THUG level is missing its object table.");
            }

            var objectTableOffset = objectOffset;
            var count = objects[objectOffset++];
            if (count > (levelPack ? 84 : 102) || count * 11 > objects.Length - objectOffset)
            {
                throw new InvalidDataException("THUG object count exceeds the native array capacity or source file.");
            }

            var placements = new List<ThugLevelObject>(count);
            for (var index = 0; index < count; index++)
            {
                var offset = objectOffset;
                var type = objects[objectOffset++];
                var rawFlags = objects[objectOffset++];
                if (type >= types.Length)
                {
                    throw new InvalidDataException($"THUG object {index} has unsupported type {type}.");
                }

                var x = Read16(objects, objectOffset);
                var y = Read16(objects, objectOffset + 2);
                var depth = Read16(objects, objectOffset + 4);
                objectOffset += 6;
                var paramA = (sbyte)objects[objectOffset++];
                var paramB = (sbyte)objects[objectOffset++];
                var paramC = (sbyte)objects[objectOffset++];
                var flags = type switch
                {
                    0 => (byte)(rawFlags | 128),
                    33 or 35 => (byte)(rawFlags | 2),
                    _ => rawFlags
                };
                var animation = type switch { 0 => 0, >= 27 and <= 31 => type + 10, _ => 1 };
                if (animation >= sprites.AnimationOffsets.Count || type >= sprites.Sprites.Count)
                {
                    throw new InvalidDataException("THUG object references a missing sprite or animation.");
                }

                var adjustedY = y + (types[type].Fields[1] != 0 ? types[type].Fields[7] : 0);
                placements.Add(new ThugLevelObject(index, offset, type, rawFlags, flags, x, y, depth,
                    adjustedY, paramA, paramB, paramC, animation, x - depth,
                    adjustedY + depth + height * 16 + types[type].Fields[1]));
            }

            levels.Add(new ThugLevel(levels.Count, fileOffset, objectTableOffset, width, height, ids, set,
                levelPack ? null : backdrops[levels.Count % 2], placements));
        }

        if (objectOffset != objects.Length)
        {
            throw new InvalidDataException("THUG objects.obj has records without a matching level map.");
        }

        return new ThugLevelFile(levelPack, sprites, types, levels);
    }

    public static ThugTileSet ParseTileSet(string name, byte[] moduleData, byte[] png)
    {
        ArgumentNullException.ThrowIfNull(moduleData);
        if (moduleData.Length == 0 || moduleData[0] is 0 or >= 128 || moduleData.Length != 1 + moduleData[0] * 11)
        {
            throw new InvalidDataException("THUG MOD count/record length does not match the file.");
        }

        var image = DecodeImage(name + ".png", png, true);
        if (image.Width % 8 != 0 || image.Height % 8 != 0)
        {
            throw new InvalidDataException("THUG tile sheet is not aligned to eight-pixel tiles.");
        }

        var tileCount = image.Width / 8 * (image.Height / 8);
        var modules = new List<int[]>(moduleData[0]);
        for (var index = 0; index < moduleData[0]; index++)
        {
            var offset = 1 + index * 11;
            if (moduleData[offset] != 4 || moduleData[offset + 1] != 2 || moduleData[offset + 2] != 8)
            {
                throw new InvalidDataException("Unsupported THUG module dimensions or tile-index width.");
            }

            var tiles = moduleData.AsSpan(offset + 3, 8).ToArray().Select(value => (int)value).ToArray();
            if (tiles.Any(tile => tile >= tileCount))
            {
                throw new InvalidDataException("THUG module references a missing sheet tile.");
            }

            modules.Add(tiles);
        }

        return new ThugTileSet(name, image, modules);
    }

    internal static ThugImage DecodeImage(string name, byte[] png, bool magentaKey)
    {
        var result = StandardImageFile.Parse(png);
        if (!result.Success || result.Textures.Count != 1 || result.Textures[0].Pixels == null)
        {
            throw new InvalidDataException($"Invalid THUG image {name}: {result.ErrorMessage}");
        }

        var image = result.Textures[0];
        var pixels = image.Pixels!;
        for (var index = 0; index < pixels.Length; index += 4)
        {
            var r = pixels[index] >> 4;
            var g = pixels[index + 1] >> 4;
            var b = pixels[index + 2] >> 4;
            pixels[index] = (byte)(r * 17);
            pixels[index + 1] = (byte)(g * 17);
            pixels[index + 2] = (byte)(b * 17);
            pixels[index + 3] = (byte)(magentaKey && r == 15 && g == 0 && b == 15 ? 0 : 255);
        }

        return new ThugImage(name, image.Width, image.Height, pixels);
    }

    private static short Read16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadInt16LittleEndian(data.AsSpan(offset, 2));
    }
}
