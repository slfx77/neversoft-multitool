// SPDX-License-Identifier: 0BSD

namespace NeversoftMultitool.Core.Formats.GameData;

/// <summary>The parts and colours a custom skater's textures come from.</summary>
/// <param name="Head">The head choice.</param>
/// <param name="Upper">The shirt the builder applies: the logo shirt when there is one, else the plain shirt.</param>
/// <param name="Torso">The plain shirt, whose chest and sleeve names select a base-hue override.</param>
/// <param name="Legs">The trousers or shorts.</param>
/// <param name="SecondTexture">Whether the legs' geometry takes a second texture (socks show).</param>
/// <param name="Socks">The socks.</param>
/// <param name="Shoes">The shoes.</param>
/// <param name="ChestLogo">Whether a logo shirt uses the applied chest file, which keeps its upper 128 colours.</param>
/// <param name="Hues">The Cap, Shirt, Sleeve and Pants colour choices, 0 to 35.</param>
internal sealed record ThpsCreateLook(
    ThpsCreateHead Head,
    ThpsCreateUpperBody Upper,
    ThpsCreateUpperBody Torso,
    ThpsCreateLowerBody Legs,
    bool SecondTexture,
    ThpsCreateTexture Socks,
    ThpsCreateTexture Shoes,
    bool ChestLogo,
    IReadOnlyList<int> Hues);

/// <summary>One texture slot the builder filled.</summary>
/// <param name="Slot">The slot: face, top, chest, bicep, forearm, hand, legs, socks or shoes (0 to 8).</param>
/// <param name="File">The BMP loaded, after the skin-tone substitution.</param>
/// <param name="Texture">The hash of the sk2def texture it replaced.</param>
/// <param name="Recoloured">Whether the slot's palette was rebuilt through the hue arithmetic.</param>
internal sealed record ThpsCreateTextureSlot(int Slot, string File, uint Texture, bool Recoloured);

/// <summary>Replaces and recolours a custom skater's textures the way THPS2's retail builder does.</summary>
/// <remarks>
///     <para>
///         The builder (SLUS_010.66 0x80074994) fills nine slots in order: face and top (0x800724CC case 0), chest,
///         bicep, forearm and hand from the applied shirt (case 1), legs (case 4), socks only when the legs take a
///         second texture (case 5), and shoes (case 6). A slot's target is an sk2def texture found from the built
///         parts (0x8007349C): the head's largest or smallest texture for face and top, otherwise the last texture
///         of one part that a neighbouring part does not use (0x800731C8). The slot's file name takes the face's
///         skin-tone digit at its eighth character unless that character is '0' (0x800735F8); the shoe name's fifth
///         character is 'l' over trousers and 's' over shorts (0x80073754).
///     </para>
///     <para>
///         The file is uploaded over the target (DownloadBMP); the chest file also over the pelvis texture. The
///         slot then remembers its palette, the Cap, Shirt, Sleeve and Pants slots take a hue shift from the chosen
///         colour's hue to the palette's base hue (0x80073EE8), and a slot whose name's eighth character is '0' is
///         rebuilt through the hue arithmetic (0x80072D84); the pelvis palette is rebuilt from the chest's.
///     </para>
/// </remarks>
internal static class ThpsCreateTextures
{
    private const int MaximumListed = 6;
    private const int UnchangedFactor = 0x80;
    private const int LogoColours = 0x80;
    private const int AllColours = 0x100;
    private const int Chest = 2;
    private const int SlotCount = 9;
    private static readonly int[] HueSlots = [1, 2, 3, 6];

    /// <summary>Fills the texture slots of a built skater.</summary>
    /// <param name="geometry">The built parts.</param>
    /// <param name="textures">A copy of sk2def's texture section; textures and palettes are replaced in it.</param>
    /// <param name="look">The chosen parts and colours.</param>
    /// <param name="tables">The executable's hue tables.</param>
    /// <param name="readFile">Reads a file from the game's data folder by name; null when absent.</param>
    /// <exception cref="ThpsCreateAssemblyException">A file is missing or does not fit its target texture.</exception>
    internal static IReadOnlyList<ThpsCreateTextureSlot> Apply(ThpsCreateGeometry geometry, PsxV4TextureSection textures,
        ThpsCreateLook look, ThpsCreateExecutableTables tables, Func<string, byte[]?> readFile)
    {
        var state = new State(geometry, textures, look, tables, readFile);
        var upper = look.Upper;
        state.Load(0, state.BySize(larger: true), look.Head.Face);
        if (look.Head.Top is { } top)
        {
            state.Load(1, state.BySize(larger: false), top);
        }

        state.Load(Chest, state.Unique("chest", "left_bicep"), upper.Chest);
        state.Load(3, upper.Forearm is null ? state.Unique("left_bicep", "chest") : state.Unique("left_bicep", "chest", "left_forearm"),
            upper.Bicep);
        if (upper.Forearm is { } forearm)
        {
            state.Load(4, state.Unique("left_forearm", "left_hand"), forearm);
        }

        state.Load(5, state.Unique("left_hand", "left_forearm"), upper.Hand);
        state.Load(6, state.Unique("left_thigh", "pelvis"), look.Legs.Texture);
        if (look.SecondTexture)
        {
            state.Load(7, state.Unique("left_shin", "left_thigh"), look.Socks.Texture);
        }

        state.LoadShoes(state.Unique("left_shoe", "left_shin"), look.Shoes.Texture, overTrousers: !look.SecondTexture);
        return state.Slots;
    }

    private sealed class State(
        ThpsCreateGeometry geometry,
        PsxV4TextureSection textures,
        ThpsCreateLook look,
        ThpsCreateExecutableTables tables,
        Func<string, byte[]?> readFile)
    {
        private readonly Dictionary<string, List<uint>> _lists = Lists(geometry, textures);

        internal List<ThpsCreateTextureSlot> Slots { get; } = new(SlotCount);

        /// <summary>FindUniqueBySize over the head: the first largest or first smallest texture by area.</summary>
        internal uint BySize(bool larger)
        {
            var list = List("head");
            uint chosen = 0;
            int best = larger ? -1 : int.MaxValue;
            foreach (var hash in list)
            {
                var texture = textures.FindByHash(hash)!.Value;
                var area = (texture.Width & 0xFF) * (texture.Height & 0xFF);
                if (larger ? area > best : area < best)
                {
                    best = area;
                    chosen = hash;
                }
            }

            return chosen;
        }

        /// <summary>FindUnique: the only texture of part a, else its last texture that b and c do not use.</summary>
        internal uint Unique(string a, string b, string? c = null)
        {
            var listA = List(a);
            if (listA.Count == 1)
            {
                return listA[0];
            }

            var others = List(b).Concat(c is null ? [] : List(c)).ToHashSet();
            return listA.LastOrDefault(hash => !others.Contains(hash));
        }

        internal void Load(int slot, uint target, string file)
        {
            var name = Toned(file);
            var texture = Upload(target, name);
            PsxV4Texture? pelvis = null;
            if (slot == Chest)
            {
                pelvis = Upload(Unique("pelvis", "thigh"), name);
            }

            if (texture is not { } loaded)
            {
                Slots.Add(new ThpsCreateTextureSlot(slot, name, target, false));
                return;
            }

            var palette = textures.Palette(loaded);
            var saved = ThpsCreateColour.Remember(palette);
            var logo = slot == Chest && look.ChestLogo;
            var (shift, saturation, value) = HueSlots.Contains(slot) ? Parameters(slot, saved, logo) : (0, UnchangedFactor, UnchangedFactor);
            var recolour = name[7] == '0';
            if (recolour)
            {
                var count = logo ? LogoColours : AllColours;
                shift %= 360;
                ThpsCreateColour.Apply(palette, saved, shift, saturation, value, count);
                if (pelvis is { } waist)
                {
                    ThpsCreateColour.Apply(textures.Palette(waist), saved, shift, saturation, value, count);
                }
            }

            Slots.Add(new ThpsCreateTextureSlot(slot, name, target, recolour));
        }

        internal void LoadShoes(uint target, string file, bool overTrousers)
        {
            if (file.Length < 8)
            {
                throw new ThpsCreateAssemblyException($"The shoe file name {file} is too short to choose a length.");
            }

            var name = string.Concat(file.AsSpan(0, 4), overTrousers ? "l" : "s", file.AsSpan(5));
            Upload(target, name);
            Slots.Add(new ThpsCreateTextureSlot(8, name, target, false));
        }

        private (int Shift, int Saturation, int Value) Parameters(int slot, ThpsCreateHsv[] saved, bool logo)
        {
            var choice = look.Hues[Array.IndexOf(HueSlots, slot)];
            if (choice == 0)
            {
                return (0, UnchangedFactor, UnchangedFactor);
            }

            var row = tables.Hues[choice];
            var baseHue = ThpsCreateColour.BaseHue(saved, logo ? LogoColours : AllColours);
            var overrideName = slot switch
            {
                Chest => look.Torso.Chest,
                3 => look.Torso.Bicep,
                6 => look.Legs.Texture,
                _ => null
            };
            if (overrideName is not null && tables.BaseHueOverrides.TryGetValue(overrideName, out var fixedHue))
            {
                baseHue = fixedHue;
            }

            return (row.Hue - baseHue, row.Saturation, row.Value);
        }

        /// <summary>ReplaceTexture: uploads a file over the texture with <paramref name="hash" />.</summary>
        private PsxV4Texture? Upload(uint hash, string name)
        {
            if (hash == 0 || textures.FindByHash(hash) is not { } texture)
            {
                return null;
            }

            var bytes = readFile(name) ?? throw new ThpsCreateAssemblyException($"The game file {name} is missing.");
            var image = PsxBmpUpload.Read(bytes, name);
            if (!texture.IsEightBit || image.Width != texture.Width || image.Height != texture.Height)
            {
                throw new ThpsCreateAssemblyException(
                    $"{name} is {image.Width}x{image.Height} but replaces a {texture.Width}x{texture.Height} " +
                    $"{(texture.IsEightBit ? "8" : "4")}-bit texture.");
            }

            var palette = textures.Palette(texture);
            if (palette.Length != image.Palette.Length)
            {
                throw new ThpsCreateAssemblyException($"The texture {name} replaces has no 256-colour palette.");
            }

            image.Texels.CopyTo(textures.Texels(texture));
            image.Palette.CopyTo(palette);
            return texture;
        }

        private string Toned(string file)
        {
            var face = look.Head.Face;
            if (file.Length < 8 || face.Length < 8)
            {
                throw new ThpsCreateAssemblyException($"The texture file name {file} is too short for a skin tone.");
            }

            return file[7] == '0' ? file : string.Concat(file.AsSpan(0, 7), face.AsSpan(7, 1), file.AsSpan(8));
        }

        /// <summary>A part's distinct textures in face order; the game's lists hold six, so a longer one is refused.</summary>
        private List<uint> List(string bareName)
        {
            var list = _lists.GetValueOrDefault(bareName) ?? [];
            return list.Count <= MaximumListed
                ? list
                : throw new ThpsCreateAssemblyException($"The {bareName} part uses more textures than the game lists.");
        }

        private static Dictionary<string, List<uint>> Lists(ThpsCreateGeometry geometry, PsxV4TextureSection textures)
        {
            var lists = new Dictionary<string, List<uint>>(StringComparer.Ordinal);
            foreach (var part in geometry.Parts)
            {
                var list = new List<uint>();
                for (var face = 0; face < part.Mesh.FaceCount; face++)
                {
                    if (part.Mesh.FaceTextureIndex(face) is int index && (uint)index < (uint)textures.Hashes.Count &&
                        textures.Hashes[index] is var hash && textures.FindByHash(hash) is not null && !list.Contains(hash))
                    {
                        list.Add(hash);
                    }
                }

                lists[part.Source.BareName] = list;
            }

            return lists;
        }
    }
}
