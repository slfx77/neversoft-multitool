using JetBrains.Annotations;
using NeversoftMultitool.Core.Formats.Mesh.XbxScene;

namespace NeversoftMultitool.Core.Formats.Mesh.Psp;

/// <summary>
///     Draw-time GE resource resolution for the unrelocated C0EDBABE model
///     dialect. Unlike a level container, its addresses are offsets inside the
///     header's texture blob. FF marks vertex groups, not a GE state reset.
/// </summary>
internal sealed class PspGeMeshMaterials(bool buildPixels, int textureBlobLength)
{
    private const uint MaterialBase = 0x50535001;
    private const uint TextureBase = 0x50540001;
    private readonly Dictionary<MaterialKey, uint> _materialByKey = [];
    private readonly uint?[] _registers = new uint?[256];
    private readonly Dictionary<TextureKey, PspGeMeshTexture> _textureByKey = [];
    private readonly Dictionary<PspGeDrawTexture, uint> _externalTextures = [];
    private int _loadedPaletteBytes;
    private uint? _loadedPalettePointer;
    private uint _textureChecksum;
    private bool _textureDirty = true;

    public List<XbxMaterial> Materials { get; } = [];
    public List<PspGeMeshTexture> Textures { get; } = [];

    public void Observe(byte command, uint argument)
    {
        if (command is not (0x17 or 0x1D or 0x1E or 0x21 or 0x22 or 0x57 or 0x5B or 0x9B
            or >= 0xA0 and <= 0xB1 or >= 0xB8 and <= 0xC9
            or 0x23 or 0xDB or 0xDE or 0xDF or 0xE0 or 0xE1 or 0xE7))
        {
            return;
        }

        if (command is 0x17 or 0x1D or 0x1E or 0x21 or 0x22 && argument > 1)
        {
            throw new InvalidDataException($"PSP GE boolean register {command:X2} is not zero/one");
        }
        // LOADCLUT is an action even when its argument equals the previous
        // command. Later CLUTADDR writes do not change the already loaded bank.
        if (command == 0xC4)
        {
            if (argument is < 1 or > 32)
            {
                throw new InvalidDataException("PSP GE embedded palette load is outside 1..32 blocks");
            }

            var pointer = Required(0xB0);
            var bytes = checked((int)argument * 32);
            CheckRange(pointer, bytes, textureBlobLength, "palette load");
            if (_loadedPalettePointer != pointer || _loadedPaletteBytes != bytes)
            {
                _textureDirty = true;
            }

            _loadedPalettePointer = pointer;
            _loadedPaletteBytes = bytes;
        }

        if (_registers[command] == argument)
        {
            return;
        }

        _registers[command] = argument;
        if (command is >= 0xA0 and <= 0xB1 or >= 0xB8 and <= 0xBF or 0xC2 or 0xC3 or 0xC4 or 0xC5)
        {
            _textureDirty = true;
        }
    }

    public uint Resolve(ReadOnlySpan<byte> blob, PspGeDrawTexture? replacement = null)
    {
        // An authored disabled draw must not inherit the preceding image.
        // Synthetic/plain geometry without texture commands remains usable.
        var enabled = _registers[0x1E] == 1;
        var checksum = 0u;
        if (replacement is not null)
        {
            if (!enabled)
            {
                throw new InvalidDataException("PSP texture replacement refers to a draw with texturing disabled.");
            }
            if (!_externalTextures.TryGetValue(replacement, out checksum))
            {
                checksum = checked(TextureBase + (uint)Textures.Count);
                Textures.Add(new PspGeMeshTexture(checksum, replacement.PixelFormat, [replacement.Image]));
                _externalTextures.Add(replacement, checksum);
            }
        }
        else if (enabled)
        {
            if (_textureDirty)
            {
                var key = CreateTextureKey(blob.Length);
                if (!_textureByKey.TryGetValue(key, out var texture))
                {
                    texture = DecodeTexture(blob, key, checked(TextureBase + (uint)Textures.Count));
                    _textureByKey.Add(key, texture);
                    Textures.Add(texture);
                }

                _textureChecksum = texture.Checksum;
                _textureDirty = false;
            }

            checksum = _textureChecksum;
        }

        var info = new PspGeMaterialInfo(
            _registers[0x1D], _registers[0x1E], _registers[0x21], _registers[0x22],
            _registers[0xC9], _registers[0xC6], _registers[0xC7], _registers[0xDB],
            _registers[0xDF], _registers[0xE0], _registers[0xE1],
            _registers[0xC0], _registers[0xC1], _registers[0x9B],
            replacement?.TextureMode ?? _registers[0xC2], _registers[0x17],
            _registers[0x57], _registers[0x5B])
        {
            TextureLevel = _registers[0xC8],
            DepthTestEnable = _registers[0x23],
            DepthFunction = _registers[0xDE],
            DepthWriteDisable = _registers[0xE7]
        };
        var materialKey = new MaterialKey(checksum, info);
        if (_materialByKey.TryGetValue(materialKey, out var materialChecksum))
        {
            return materialChecksum;
        }

        materialChecksum = checked(MaterialBase + (uint)Materials.Count);
        var wrap = info.TextureWrap ?? 0;
        if ((wrap & 0xFFFEFE) != 0)
        {
            throw new InvalidDataException($"PSP GE texture wrap 0x{wrap:X6} is unsupported");
        }

        XbxPass[] passes = checksum == 0
            ? []
            :
            [
                new XbxPass
                {
                    TextureChecksum = checksum,
                    UAddressing = (wrap & 1) * 3u,
                    VAddressing = ((wrap >> 8) & 1) * 3u,
                    FilteringMode = info.TextureFilter ?? 0
                }
            ];
        Materials.Add(new XbxMaterial
        {
            Checksum = materialChecksum,
            NameChecksum = materialChecksum,
            NumPasses = passes.Length,
            SingleSided = info.CullEnable == 1,
            NoBfc = info.CullEnable != 1,
            Passes = passes,
            PspGe = info
        });
        _materialByKey.Add(materialKey, materialChecksum);
        return materialChecksum;
    }

    private TextureKey CreateTextureKey(int blobLength)
    {
        var format = Required(0xC3);
        if (format is not 4 and not 5)
        {
            throw new InvalidDataException($"PSP GE embedded texture format {format} is not T4/T8");
        }

        var mode = Required(0xC2);
        if ((mode & 0xFFFF) != 1 || mode >> 16 > 7)
        {
            throw new InvalidDataException($"PSP GE embedded texture mode 0x{mode:X6} is unsupported");
        }
        // All three supported executables establish C500FF03 before model
        // submission: RGBA8888, shift 0, mask FF, start 0. This is a runtime
        // contract, NOT the GE power-on register value. Do not accept a local
        // override as if it had those same palette semantics.
        if (_registers[0xC5] is { } clutMode && clutMode != 0xFF03)
        {
            throw new InvalidDataException($"PSP GE embedded CLUT mode 0x{clutMode:X6} is unsupported");
        }

        var palettePointer = _loadedPalettePointer
                             ?? throw new InvalidDataException("PSP GE texture-enabled draw has no loaded palette");
        var paletteBytes = _loadedPaletteBytes;
        CheckRange(palettePointer, paletteBytes, blobLength, "palette");
        var mipCount = checked((int)(mode >> 16) + 1);
        var levels = new TextureLevel[mipCount];
        var baseWidthExponent = 0;
        var baseHeightExponent = 0;
        for (var mip = 0; mip < mipCount; mip++)
        {
            var pointer = Required(0xA0 + mip);
            // The runtime overwrites the upper address bits, retaining only
            // the GE buffer-width field from the serialized command.
            var serializedWidth = checked((int)(Required(0xA8 + mip) & 0x7FF));
            var pitchAlignment = format == 4 ? 32 : 16;
            // GE ignores the sub-16-byte pitch bits, with a one-tile minimum.
            // Rounding UP would silently change row addresses for widths33/65.
            var bufferWidth = Math.Max(pitchAlignment, serializedWidth & ~(pitchAlignment - 1));
            var size = Required(0xB8 + mip);
            var widthExponent = (int)(size & 0xFF);
            var heightExponent = (int)((size >> 8) & 0xFF);
            if ((size & 0xFF0000) != 0 || widthExponent > 9 || heightExponent > 9)
            {
                throw new InvalidDataException("PSP GE embedded texture dimensions exceed the hardware range");
            }

            if (mip == 0)
            {
                baseWidthExponent = widthExponent;
                baseHeightExponent = heightExponent;
            }
            else if (widthExponent != Math.Max(0, baseWidthExponent - mip)
                     || heightExponent != Math.Max(0, baseHeightExponent - mip))
            {
                throw new InvalidDataException("PSP GE embedded mip dimensions do not descend from mip zero");
            }

            var width = 1 << widthExponent;
            var height = 1 << heightExponent;
            if (bufferWidth < width)
            {
                throw new InvalidDataException("PSP GE embedded texture buffer width is smaller than its image");
            }

            var bpp = format == 4 ? 4 : 8;
            var rowBytes = checked(((bufferWidth * bpp + 7) / 8 + 15) & ~15);
            var logicalRowBytes = checked((width * bpp + 7) / 8);
            var sampledBytes = checked(PspGeTextureDecoder.SwizzledByteOffset(
                logicalRowBytes - 1, height - 1, rowBytes) + 1);
            var encodedBytes = Math.Max(checked(rowBytes * height), sampledBytes);
            CheckRange(pointer, encodedBytes, blobLength, $"mip {mip}");
            levels[mip] = new TextureLevel(pointer, width, height, rowBytes, encodedBytes);
        }

        return new TextureKey((int)format, palettePointer, paletteBytes, levels);
    }

    private PspGeMeshTexture DecodeTexture(ReadOnlySpan<byte> blob, TextureKey key, uint checksum)
    {
        var palette = blob.Slice(checked((int)key.PalettePointer), key.PaletteBytes);
        var mipLevels = new PspGeMeshTextureMip[key.Levels.Length];
        // Preserve every authored logical image; generating a new pyramid from
        // mip zero discards source art. Inspection still validates every fetch
        // without retaining any RGBA arrays. No arbitrary bytes from elsewhere
        // in the model may supply a missing palette/mip.
        for (var mip = 0; mip < key.Levels.Length; mip++)
        {
            var level = key.Levels[mip];
            var rgba = buildPixels ? new byte[checked(level.Width * level.Height * 4)] : null;
            var packed = blob.Slice(checked((int)level.Pointer), level.EncodedBytes);
            for (var y = 0; y < level.Height; y++)
            {
                for (var x = 0; x < level.Width; x++)
                {
                    var xByte = key.Format == 5 ? x : x / 2;
                    var value = packed[PspGeTextureDecoder.SwizzledByteOffset(xByte, y, level.RowBytes)];
                    var index = key.Format == 5 ? value : (value >> ((x & 1) * 4)) & 15;
                    if (index >= palette.Length / 4)
                    {
                        throw new InvalidDataException($"PSP GE embedded mip {mip} index exceeds its loaded palette");
                    }

                    if (rgba != null)
                    {
                        palette.Slice(index * 4, 4).CopyTo(rgba.AsSpan((y * level.Width + x) * 4, 4));
                    }
                }
            }

            mipLevels[mip] = new PspGeMeshTextureMip(level.Width, level.Height, rgba);
        }

        return new PspGeMeshTexture(checksum, key.Format, mipLevels);
    }

    private uint Required(int command)
    {
        return _registers[command]
               ?? throw new InvalidDataException($"PSP GE texture-enabled draw has no register {command:X2}");
    }

    private static void CheckRange(uint pointer, int size, int length, string name)
    {
        if ((pointer & 15) != 0 || (ulong)pointer + (uint)size > (ulong)length)
        {
            throw new InvalidDataException(
                $"PSP GE embedded {name} is outside/aligned incorrectly in its texture blob");
        }
    }

    // Generated equality and hashing read every component of this dictionary key.
    [UsedImplicitly(ImplicitUseKindFlags.Access, ImplicitUseTargetFlags.Members)]
    private readonly record struct MaterialKey(uint TextureChecksum, PspGeMaterialInfo State);

    private readonly record struct TextureLevel(uint Pointer, int Width, int Height, int RowBytes, int EncodedBytes);

    private sealed record TextureKey(int Format, uint PalettePointer, int PaletteBytes, TextureLevel[] Levels)
    {
        public bool Equals(TextureKey? other)
        {
            return other != null && Format == other.Format
                                 && PalettePointer == other.PalettePointer && PaletteBytes == other.PaletteBytes
                                 && Levels.AsSpan().SequenceEqual(other.Levels);
        }

        public override int GetHashCode()
        {
            var hash = new HashCode();
            hash.Add(Format);
            hash.Add(PalettePointer);
            hash.Add(PaletteBytes);
            foreach (var level in Levels)
            {
                hash.Add(level);
            }

            return hash.ToHashCode();
        }
    }
}
