using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Texture;

namespace NeversoftMultitool.Core.Formats.Mobile;

/// <summary>
///     THUG/THUG Level Pack's Nokia Screen engine: ANM sprite definitions and
///     four-byte animation commands, SPR indices, PAL ARGB4444, and anim1.png.
///     See docs/formats/mobile-jamdat.md for the statically inspected Java loader.
/// </summary>
public sealed class ThugSpriteFile
{
    private readonly byte[] _body;
    private readonly int _commandStart;

    private ThugSpriteFile(byte[] body, int commandStart, IReadOnlyList<ThugSprite> sprites, int[] animationOffsets)
    {
        _body = body;
        _commandStart = commandStart;
        Sprites = sprites;
        AnimationOffsets = animationOffsets;
    }

    public IReadOnlyList<ThugSprite> Sprites { get; }
    public IReadOnlyList<int> AnimationOffsets { get; }

    public static ThugSpriteFile Read(AssetSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Parse(source.ReadBytes(), Companion("anim0.spr"), Companion("anim0.pal"), Companion("anim1.png"));

        byte[] Companion(string name)
        {
            return source.TryReadCompanion(name)
                   ?? throw new InvalidDataException($"THUG sprite companion {name} is missing.");
        }
    }

    public static ThugSpriteFile Parse(byte[] anm, byte[] spr, byte[] pal, byte[] sheetPng)
    {
        ArgumentNullException.ThrowIfNull(anm);
        ArgumentNullException.ThrowIfNull(spr);
        ArgumentNullException.ThrowIfNull(pal);
        ArgumentNullException.ThrowIfNull(sheetPng);
        if (anm.Length < 8 || anm.Length - 8 > short.MaxValue || Read16(anm, 0) != anm.Length - 8)
        {
            throw new InvalidDataException("THUG ANM body length does not match the file.");
        }

        var spriteStart = Read16(anm, 2);
        var tableStart = Read16(anm, 4);
        var commandStart = Read16(anm, 6);
        var body = anm.AsSpan(8).ToArray();
        if (spriteStart != 0 || tableStart <= spriteStart || tableStart % 7 != 0 ||
            commandStart <= tableStart || (commandStart - tableStart) % 2 != 0 ||
            commandStart >= body.Length || (body.Length - commandStart) % 4 != 0)
        {
            throw new InvalidDataException("THUG ANM sprite, animation table or command ranges are invalid.");
        }

        var spriteCount = tableStart / 7;
        var animationCount = (commandStart - tableStart) / 2;
        if (spriteCount > 128 || animationCount > 128)
        {
            throw new InvalidDataException("THUG ANM exceeds the signed-byte sprite/animation index range.");
        }

        var indices = ReadPayload(spr, "SPR");
        var colors = ReadPayload(pal, "PAL");
        if (colors.Length != 512)
        {
            throw new InvalidDataException("THUG PAL must contain 256 ARGB4444 words.");
        }

        var sheet = StandardImageFile.Parse(sheetPng);
        if (!sheet.Success || sheet.Textures.Count != 1 || sheet.Textures[0].Pixels == null)
        {
            throw new InvalidDataException($"THUG anim1.png could not be decoded: {sheet.ErrorMessage}");
        }

        var image = sheet.Textures[0];
        var sprites = new List<ThugSprite>(spriteCount);
        var packedOffset = 0;
        for (var index = 0; index < spriteCount; index++)
        {
            var offset = spriteStart + index * 7;
            var x = body[offset];
            var y = body[offset + 1];
            var width = (int)(sbyte)body[offset + 2];
            var height = (int)(sbyte)body[offset + 3];
            var originX = (sbyte)body[offset + 4];
            var originY = (sbyte)body[offset + 5];
            var source = body[offset + 6];
            if (width < 0 || height < 0 || width == 0 != (height == 0))
            {
                throw new InvalidDataException($"THUG sprite {index} has invalid signed dimensions.");
            }

            var pixels = new byte[width * height * 4];
            int? spritePackedOffset = null;
            if (source >= 128)
            {
                spritePackedOffset = packedOffset;
                if (width * height > indices.Length - packedOffset)
                {
                    throw new InvalidDataException($"THUG sprite {index} exceeds the SPR payload.");
                }

                for (var pixel = 0; pixel < width * height; pixel++)
                {
                    var paletteIndex = indices[packedOffset + pixel];
                    // Java baload is signed; this loader does not mask it before saload.
                    if (paletteIndex >= 128)
                    {
                        throw new InvalidDataException($"THUG sprite {index} uses a negative Java palette index.");
                    }

                    Expand4444(Read16(colors, paletteIndex * 2), pixels.AsSpan(pixel * 4, 4));
                }

                packedOffset += width * height;
            }
            else if (source == 1)
            {
                if (x + width > image.Width || y + height > image.Height)
                {
                    throw new InvalidDataException($"THUG sprite {index} exceeds anim1.png.");
                }

                for (var row = 0; row < height; row++)
                {
                    for (var column = 0; column < width; column++)
                    {
                        var pixel = ((y + row) * image.Width + x + column) * 4;
                        // Screen.a(String,short,int,int) reads Nokia RGB444 and
                        // makes every word except the 0x0F0F magenta key opaque.
                        var rgb = ((image.Pixels![pixel] >> 4) << 8) |
                                  ((image.Pixels[pixel + 1] >> 4) << 4) | (image.Pixels[pixel + 2] >> 4);
                        var color = rgb == 0x0F0F ? rgb : rgb | 0xF000;
                        Expand4444(color, pixels.AsSpan((row * width + column) * 4, 4));
                    }
                }
            }
            else if (source != 0 || width != 0 || height != 0)
            {
                throw new NotSupportedException($"THUG sprite {index} uses unsupported image source {source}.");
            }

            sprites.Add(
                new ThugSprite(index, width, height, originX, originY, source, x, y, spritePackedOffset, pixels));
        }

        if (packedOffset != indices.Length)
        {
            throw new InvalidDataException("THUG SPR has bytes not owned by the packed sprite records.");
        }

        var offsets = new int[animationCount];
        for (var index = 0; index < offsets.Length; index++)
        {
            offsets[index] = Read16(body, tableStart + index * 2);
        }

        var result = new ThugSpriteFile(body, commandStart, sprites, offsets);
        foreach (var offset in offsets)
        {
            result.ValidateCommandOffset(offset);
        }

        result.ValidateCommands();
        return result;
    }

    /// <summary>
    ///     Executes the statically verified Screen.h(int) command order, one call
    ///     per returned tick. Stops at a repeated control state or FD deletion.
    ///     Tick rate and game event handling are deliberately not fabricated.
    ///     FC retains a caller-supplied sprite, or null when that state is unknown.
    /// </summary>
    public ThugAnimation TraceAnimation(int animationIndex, int maximumTicks = 512, int? initialSprite = null,
        byte initialFlags = 0)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(animationIndex);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(animationIndex, AnimationOffsets.Count);

        if (maximumTicks is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumTicks));
        }

        if (initialSprite is < 0 || initialSprite >= Sprites.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(initialSprite));
        }

        var frames = new List<ThugAnimationFrame>();
        var visited = new Dictionary<(int Pc, int Animation, byte Flags, int? Sprite), (int Frame, int X, int Y)>();
        var activeAnimation = animationIndex;
        var pc = AnimationOffsets[animationIndex];
        var flags = initialFlags;
        var sprite = initialSprite;
        var x = 0;
        var y = 0;
        while (frames.Count < maximumTicks)
        {
            var key = (pc, activeAnimation, flags, sprite);
            if (visited.TryGetValue(key, out var cycle))
            {
                return new ThugAnimation(animationIndex, frames, "cycle", cycle.Frame, x - cycle.X, y - cycle.Y);
            }

            visited.Add(key, (frames.Count, x, y));
            var cursor = pc;
            ValidateCommandOffset(cursor);
            if (_body[cursor] == 0xFB)
            {
                flags = (byte)(((flags & _body[cursor + 1]) | _body[cursor + 2]) ^ _body[cursor + 3]);
                cursor += 4;
                ValidateCommandOffset(cursor);
            }

            if (_body[cursor] == 0xFF)
            {
                cursor = Read16(_body, cursor + 1);
                ValidateCommandOffset(cursor);
            }

            if (_body[cursor] == 0xFE)
            {
                var target = (int)(sbyte)_body[cursor + 1];
                if (target != activeAnimation)
                {
                    activeAnimation = target;
                    pc = AnimationOffsets[target];
                }

                // n(int,int) is a no-op when the animation is already active:
                // then the increment applies to the previous stored PC.
                pc += _body[cursor + 2] * 4;
                cursor = pc;
                ValidateCommandOffset(cursor);
            }

            if (_body[cursor] == 0xFD)
            {
                return new ThugAnimation(animationIndex, frames, "deleted", null, 0, 0);
            }

            var keep = _body[cursor] == 0xFC;
            if (!keep)
            {
                if (_body[cursor] >= Sprites.Count)
                {
                    throw new NotSupportedException(
                        $"THUG animation {animationIndex} reaches unsupported control ordering at 0x{cursor:X}.");
                }

                sprite = _body[cursor];
                x += ((flags & 4) == 0 ? 1 : -1) * (sbyte)_body[cursor + 1];
                y += (sbyte)_body[cursor + 2];
            }

            pc = cursor + 4;
            frames.Add(new ThugAnimationFrame(frames.Count, cursor, activeAnimation, sprite, x, y, flags,
                _body[cursor + 3], keep));
        }

        throw new InvalidDataException(
            $"THUG animation {animationIndex} exceeds {maximumTicks} ticks without a verified cycle or deletion.");
    }

    private void ValidateCommands()
    {
        for (var offset = _commandStart; offset < _body.Length; offset += 4)
        {
            var opcode = _body[offset];
            if (opcode < Sprites.Count || opcode is 0xFB or 0xFC or 0xFD)
            {
                continue;
            }

            if (opcode == 0xFF)
            {
                ValidateCommandOffset(Read16(_body, offset + 1));
            }
            else if (opcode == 0xFE)
            {
                var index = (int)(sbyte)_body[offset + 1];
                if (index < 0 || index >= AnimationOffsets.Count)
                {
                    throw new InvalidDataException($"THUG animation transfer at 0x{offset:X} has an invalid target.");
                }

                ValidateCommandOffset(AnimationOffsets[index] + _body[offset + 2] * 4);
            }
            else
            {
                throw new NotSupportedException($"Unknown THUG ANM opcode 0x{opcode:X2} at 0x{offset:X}.");
            }
        }
    }

    private void ValidateCommandOffset(int offset)
    {
        if (offset < _commandStart || offset > _body.Length - 4 || (offset - _commandStart) % 4 != 0)
        {
            throw new InvalidDataException(
                $"THUG animation command offset 0x{offset:X} is outside the command region.");
        }
    }

    private static byte[] ReadPayload(byte[] data, string name)
    {
        // Screen.b(InputStream) leaves the high byte signed. Negative Java
        // array lengths must not become accepted unsigned resource extents.
        if (data.Length < 2 || data.Length - 2 > short.MaxValue || Read16(data, 0) != data.Length - 2)
        {
            throw new InvalidDataException($"THUG {name} payload length does not match the file.");
        }

        return data.AsSpan(2).ToArray();
    }

    private static ushort Read16(byte[] data, int offset)
    {
        return BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(offset, 2));
    }

    private static void Expand4444(int color, Span<byte> output)
    {
        output[0] = (byte)(((color >> 8) & 15) * 17);
        output[1] = (byte)(((color >> 4) & 15) * 17);
        output[2] = (byte)((color & 15) * 17);
        output[3] = (byte)(((color >> 12) & 15) * 17);
    }
}
