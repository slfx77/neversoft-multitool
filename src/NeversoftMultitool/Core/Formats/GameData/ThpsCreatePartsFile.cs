// SPDX-License-Identifier: 0BSD

using System.Text;

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>Reads the Create-A-Skater part list, cretex.bin, of THPS2, THPS3 and THPS4.</summary>
/// <remarks>
///     <para>
///         THPS2's editor (SLUS_010.66 0x8006E908) reads six sections of NUL-terminated strings and single bytes,
///         each ending with an empty string: heads {geometry, face, top, label, byte}; shirts {geometry, byte,
///         chest, bicep, forearm, hand, label}; lower-body geometries {name, byte}; lower bodies {geometry,
///         texture, label}; socks {texture, label}; shoes {texture, label}. An empty top or forearm means none.
///         Zero bytes fill the rest of the file.
///     </para>
///     <para>
///         The head byte is stored at entry +0x42, and the menu's step (0x8006E80C) skips an entry where it is set.
///         The shirt byte marks a logo shirt: the editor links it to the last plain shirt before it. The editor
///         groups faces by the eighth character of the face file name, minus '0'. The lower-geometry byte is copied
///         onto every lower body of that geometry at +0x41, which the skater builder tests (0x800725C4,
///         0x800726E4) before applying a second texture. The THPS3 and THPS4 PS1 files, and the THPS2 Dreamcast
///         and Xbox copies, follow the same grammar; the 2000-5-9 THPS2 demo's file does not and is not read.
///     </para>
/// </remarks>
internal static class ThpsCreatePartsFile
{
    internal const string FileName = "cretex.bin";
    private const int ToneCharacter = 7;

    /// <summary>Reads the part list.</summary>
    /// <param name="data">The whole cretex.bin file.</param>
    /// <returns>The choices, or null when the file breaks the grammar.</returns>
    internal static ThpsCreateParts? Read(ReadOnlySpan<byte> data)
    {
        var reader = new Reader(data);
        var heads = new List<ThpsCreateHead>();
        while (reader.NextRecord())
        {
            var geometry = reader.Text();
            var face = reader.Text();
            var top = reader.Text(allowEmpty: true);
            var label = reader.Text();
            var hidden = reader.Flag();
            if (reader.Failed || face.Length <= ToneCharacter || !char.IsAsciiDigit(face[ToneCharacter]))
            {
                return null;
            }

            heads.Add(new ThpsCreateHead(geometry, face, top.Length == 0 ? null : top, label, hidden,
                face[ToneCharacter] - '0'));
        }

        var upper = new List<ThpsCreateUpperBody>();
        int? plain = null;
        while (reader.NextRecord())
        {
            var geometry = reader.Text();
            var logo = reader.Flag();
            var chest = reader.Text();
            var bicep = reader.Text();
            var forearm = reader.Text(allowEmpty: true);
            var hand = reader.Text();
            var label = reader.Text();
            if (reader.Failed || (logo && plain is null))
            {
                return null;
            }

            plain = logo ? plain : upper.Count;
            upper.Add(new ThpsCreateUpperBody(geometry, logo ? plain : null, chest, bicep,
                forearm.Length == 0 ? null : forearm, hand, label));
        }

        var geometries = new List<ThpsCreateLowerGeometry>();
        while (reader.NextRecord())
        {
            geometries.Add(new ThpsCreateLowerGeometry(reader.Text(), reader.Flag()));
        }

        var lower = new List<ThpsCreateLowerBody>();
        while (reader.NextRecord())
        {
            lower.Add(new ThpsCreateLowerBody(reader.Text(), reader.Text(), reader.Text()));
        }

        var socks = Textures(ref reader);
        var shoes = Textures(ref reader);
        return reader.Failed || !reader.OnlyZeros() || heads.Count == 0 || upper.Count == 0 || lower.Count == 0
            ? null
            : new ThpsCreateParts(heads, upper, geometries, lower, socks, shoes);
    }

    private static List<ThpsCreateTexture> Textures(ref Reader reader)
    {
        var textures = new List<ThpsCreateTexture>();
        while (reader.NextRecord())
        {
            textures.Add(new ThpsCreateTexture(reader.Text(), reader.Text()));
        }

        return textures;
    }

    /// <summary>Walks the file's strings and bytes; any step that breaks the grammar fails the whole read.</summary>
    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _data;
        private int _position;

        internal Reader(ReadOnlySpan<byte> data) => _data = data;

        internal bool Failed { get; private set; }

        /// <summary>Whether another record follows; consumes the empty string that ends a section.</summary>
        internal bool NextRecord()
        {
            if (Failed || _position >= _data.Length)
            {
                Failed = true;
                return false;
            }

            if (_data[_position] != 0)
            {
                return true;
            }

            _position++;
            return false;
        }

        /// <summary>Reads one printable string; returns empty and fails the read when there is none.</summary>
        internal string Text(bool allowEmpty = false)
        {
            if (Failed)
            {
                return string.Empty;
            }

            var remaining = _data[_position..];
            var length = remaining.IndexOf((byte)0);
            if (length < 0 || (length == 0 && !allowEmpty) ||
                remaining[..length].ContainsAnyExceptInRange((byte)' ', (byte)'~'))
            {
                Failed = true;
                return string.Empty;
            }

            _position += length + 1;
            return Encoding.ASCII.GetString(remaining[..length]);
        }

        /// <summary>Reads one byte that must be 0 or 1.</summary>
        internal bool Flag()
        {
            if (Failed || _position >= _data.Length || _data[_position] > 1)
            {
                Failed = true;
                return false;
            }

            return _data[_position++] == 1;
        }

        internal readonly bool OnlyZeros() => !Failed && !_data[_position..].ContainsAnyExcept((byte)0);
    }
}
