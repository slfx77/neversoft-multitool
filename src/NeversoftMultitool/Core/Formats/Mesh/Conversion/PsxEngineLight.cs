using System.Numerics;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Core.Formats.Mesh.Conversion;

/// <summary>
///     A PS1-era <c>M3dLight</c>: the light matrix, colour matrix and ambient
///     colour the engine loads into the GTE before it draws a model with lit
///     faces (face flag 0x0004).
///     <c>M3d_Render</c> takes the lit path when
///     <c>(pModel-&gt;Flags &amp; 4) || (pItem-&gt;Flags &amp; 0x80)</c>, loads
///     the light from <c>pItem-&gt;mpLight</c> (turned by the item's rotation,
///     so the light stays fixed in the world), and shades in two steps.
///     <c>M3dAsm_GetDynamicLighting</c> writes WHITE into the GTE RGB register
///     once, outside its loop (Spider-Man final at 0x8007BFE4), then runs
///     <c>NCCS</c> once per NORMAL. With white in that register the colour step
///     of NCCS only scales by 255/256, so what the routine stores for each
///     normal is the LIGHT alone, cut to steps of 32/4096 and packed into one
///     word (<see cref="StoredLight(Vector3)" />).
///     <c>M3dAsm_ProcessPolys</c> then reloads that word and runs <c>DCPL</c>
///     with the face's AUTHORED colour (the flat colour, or each corner's RGBs
///     palette entry) in the RGB register: the colour is multiplied by the
///     light and the product saturates at 255 (<see cref="Shade" />). The light
///     itself is not clamped to 1.0 — the default rig reaches 1.117 — so a lit
///     face can be brighter than its authored colour.
///     The instruction words of both steps are the same in the THPS2 prototype
///     and in Spider-Man final (SLUS_008.75), so this is engine behaviour
///     rather than a per-game quirk.
/// </summary>
internal sealed record PsxEngineLight(
    Vector3[] Directions,
    Vector3[] ColorRows,
    Vector3 Ambient)
{
    private const float FixedOne = 4096f;

    /// <summary>The largest value a GTE IR register holds after an lm=1 clamp.</summary>
    private const long MaximumLight = 0x7FFF;

    /// <summary><c>GetDynamicLighting</c> keeps each channel to steps of 32/4096 when it packs the word.</summary>
    private const long StoredLightMask = 0xFFE0;

    /// <summary>The white the routine writes into the GTE RGB register before its loop.</summary>
    private const long WhiteRegister = 0xFF;

    /// <summary>
    ///     <c>M3d_DefaultLight</c> — what an item gets when nothing supplies an
    ///     owner-specific descriptor (<c>OB.cpp:233</c>), and therefore the right
    ///     default for a file converted out of context. Byte-identical in THPS2
    ///     (named by the decomp) and in Spider-Man final at 0x800A6214, which is
    ///     how it was identified there without symbols.
    ///     It is a hemisphere rig: light 1 points +Y and light 2 −Y, and PS1
    ///     space is Y-DOWN, so the cool row lights upward-facing surfaces and the
    ///     warm row lights downward-facing ones.
    /// </summary>
    internal static readonly PsxEngineLight Default = new(
        [
            Fixed(0, 0x1000, 0),
            Fixed(0, -0x1000, 0),
            Fixed(0, 0, 0x1000)
        ],
        [
            Fixed(0x1000, 0x0900, 0x0800),
            Fixed(0x0800, 0x0d00, 0x0800),
            Fixed(0x0200, 0x1000, 0x0800)
        ],
        Fixed(0x0200, 0x0200, 0x0200));

    /// <summary>
    ///     <c>Skater_DefaultLight</c> (THPS2 <c>MECH.cpp:172</c>) — the skater's
    ///     rig in ordinary levels. Mono grey, unlike the coloured default. These
    ///     are the constants previously mislabelled in this codebase as a
    ///     "front-end preview light"; they are neither front-end nor a preview.
    /// </summary>
    internal static readonly PsxEngineLight Skater = new(
        [
            Fixed(0, 0x1000, 0),
            Fixed(0, -0x1000, 0),
            Fixed(-3857, 0, 1380)
        ],
        [
            Fixed(640, 2944, 320),
            Fixed(640, 2944, 320),
            Fixed(640, 2944, 320)
        ],
        Fixed(2176, 2176, 2176));

    /// <summary>
    ///     <c>Skater_MarsLight</c> (THPS2 <c>MECH.cpp:189</c>) — the warmer rig
    ///     the generated Mars level swaps in for the skater.
    /// </summary>
    internal static readonly PsxEngineLight SkaterMars = new(
        [
            Fixed(0, 0x1000, 0),
            Fixed(0, -0x1000, 0),
            Fixed(-3857, 0, 1380)
        ],
        [
            Fixed(192, 786, 3072),
            Fixed(192, 705, 2628),
            Fixed(192, 1088, 1992)
        ],
        Fixed(1664, 1664, 1664));

    /// <summary>
    ///     Spider-Man's player rig (final SLUS_008.75 @0x80098F1C). RE'd
    ///     2026-08-03 with no symbols: the binary contains exactly TWO stores of
    ///     a light table into an item's <c>mpLight</c> (offset 0x38) — the item
    ///     constructor at 0x80058D90 assigning <c>M3d_DefaultLight</c>
    ///     (0x800A6214, the same table THPS2 names), and 0x80048214 assigning
    ///     this one. That second constructor (entry 0x80047DF8) is called from
    ///     two sites, each allocating a 0x1020-byte object — by far the largest
    ///     entity in the game — and applies level-specific tweaks off a global
    ///     compared against level ids 6/9/10. That is the structural analogue of
    ///     THPS2's CBruce taking <see cref="Skater" />, so this is the player's
    ///     rig; the entity identification is by analogy, the ADDRESS and the
    ///     assignment are measured.
    ///     A three-point setup, unlike the hemisphere default.
    /// </summary>
    internal static readonly PsxEngineLight SpiderManPlayer = new(
        [
            Fixed(-2430, -2228, -2430),
            Fixed(2509, -2896, 1447),
            Fixed(-648, -3711, -1607)
        ],
        [
            Fixed(3200, 1040, 2048),
            Fixed(2720, 1600, 1920),
            Fixed(2400, 2560, 2048)
        ],
        Fixed(1800, 1800, 1440));

    /// <summary>
    ///     The rigs this tool can name with provenance, keyed by CLI/UI name.
    ///     Only rigs whose SELECTOR is known. Two further Spider-Man candidates
    ///     (0x80098E00 and 0x80098E40) share this rig's direction set and look
    ///     like brightness variants, but a cross-reference scan finds them
    ///     referenced by nothing at all — no lui/lo pair, no pointer word — so
    ///     they are dead data or artefacts of the structural scan, and exposing
    ///     them would be inventing a choice the engine never makes.
    ///     The file records WHICH faces the engine lights, never WHICH light.
    ///     Static items take <see cref="ForStaticItems" /> unless a preset is
    ///     named; characters are lit only by a named preset, because their rig
    ///     belongs to the game object that owns them.
    /// </summary>
    internal static IReadOnlyDictionary<string, PsxEngineLight> Presets { get; } =
        new Dictionary<string, PsxEngineLight>(StringComparer.OrdinalIgnoreCase)
        {
            ["item-default"] = Default,
            ["skater"] = Skater,
            ["skater-mars"] = SkaterMars,
            ["spiderman-player"] = SpiderManPlayer
        };

    private static Vector3 Fixed(int x, int y, int z)
    {
        return new Vector3(x / FixedOne, y / FixedOne, z / FixedOne);
    }

    /// <summary>Resolves a preset name; null (and any unknown name) means "no bake".</summary>
    internal static PsxEngineLight? FromName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return Presets.GetValueOrDefault(name.Trim());
    }

    /// <summary>
    ///     The rig for items the static writer draws: <see cref="Default" />
    ///     when the game's own executable carries it
    ///     (<see cref="PsxEngineProfile.HasDefaultItemLight" />), and null
    ///     otherwise and for the later v6 layout, which the PS1 GTE path does
    ///     not draw. Without a rig a lit face keeps its authored colour.
    ///     <c>M3d_DefaultLight</c> (light rows (0,0x1000,0), (0,-0x1000,0),
    ///     (0,0,0x1000); colour rows (0x1000,0x900,0x800), (0x800,0xD00,0x800),
    ///     (0x200,0x1000,0x800); ambient 0x200) is stored in the THPS1 final
    ///     and prototype, THPS2 prototypes, demo and final, Spider-Man final
    ///     (0x800A6214) and its prototypes, Spider-Man 2: Enter Electro, THPS3
    ///     and THPS4 PS1 executables. Apocalypse's executable has none. Two
    ///     ports store the same table and their code assigns its address to an
    ///     object field: THPS2 for Dreamcast (1ST_READ.BIN) and THPS2X for Xbox
    ///     (default.xbe), so their v4 files take it; the Spider-Man Dreamcast
    ///     prototype and Windows executables do not store it. The ports'
    ///     renderers were not read, so a port's lit face is shaded with the
    ///     PS1 steps of <see cref="StoredLight(Vector3)" /> and
    ///     <see cref="Shade" />.
    ///     Two limits come from the engine. A small model drawn far away takes
    ///     the fast path and is drawn unlit, so in the game a distant lit item
    ///     shows its authored colour. And an environment item of the level file
    ///     has no light of its own, so the default rig is exact only for objects
    ///     the game creates from the object bank.
    /// </summary>
    /// <param name="file">The file whose items are drawn.</param>
    /// <param name="profile">The engine facts of the executable the file is drawn by.</param>
    /// <returns>The rig, or null when the game's rig is not proven.</returns>
    internal static PsxEngineLight? ForStaticItems(PsxMeshFile file, PsxEngineProfile profile)
    {
        return file.Version != 0x06 && profile.HasDefaultItemLight ? Default : null;
    }

    /// <summary>
    ///     The light <c>GetDynamicLighting</c> stores for one normal, as a
    ///     multiple of 1/4096 per channel (4096 is 1.0); see
    ///     <see cref="StoredLight(Vector3)" />.
    /// </summary>
    /// <param name="normal">The normal in the model's own (PS1) space.</param>
    /// <returns>The stored light, which may exceed 1.0.</returns>
    internal Vector4 Evaluate(Vector3 normal)
    {
        var (r, g, b) = StoredLight(normal);
        return new Vector4(r / FixedOne, g / FixedOne, b / FixedOne, 1f);
    }

    /// <summary>
    ///     Reproduces the GTE <c>NCCS</c> of <c>GetDynamicLighting</c> in fixed
    ///     point: each light's intensity is <c>max(0, L·N)</c>; each channel is
    ///     <c>min(0x7FFF, ambient + Σ colour row × intensity)</c>, scaled by the
    ///     white register's 255/256 and cut to steps of 32 by the packing.
    /// </summary>
    /// <param name="normal">The normal in the model's own (PS1) space, 1.0 per unit.</param>
    /// <returns>The stored light per channel, in 4.12 fixed point.</returns>
    internal (int R, int G, int B) StoredLight(Vector3 normal)
    {
        long x = ToFixed(normal.X);
        long y = ToFixed(normal.Y);
        long z = ToFixed(normal.Z);
        var intensity0 = Intensity(Directions[0], x, y, z);
        var intensity1 = Intensity(Directions[1], x, y, z);
        var intensity2 = Intensity(Directions[2], x, y, z);
        return (
            Channel(ColorRows[0], Ambient.X, intensity0, intensity1, intensity2),
            Channel(ColorRows[1], Ambient.Y, intensity0, intensity1, intensity2),
            Channel(ColorRows[2], Ambient.Z, intensity0, intensity1, intensity2));
    }

    /// <summary>
    ///     Reproduces the <c>DCPL</c> of <c>M3dAsm_ProcessPolys</c>: each
    ///     authored channel times the reloaded light, divided by 4096 and
    ///     saturated at 255. The reload reads the packed word back with shifts
    ///     that leave the top bits of the previous channel in the low bits of
    ///     green and blue, so those two take that small extra amount.
    /// </summary>
    /// <param name="r">The authored red byte.</param>
    /// <param name="g">The authored green byte.</param>
    /// <param name="b">The authored blue byte.</param>
    /// <param name="stored">The light from <see cref="StoredLight(Vector3)" />.</param>
    /// <returns>The colour the GPU packet receives.</returns>
    internal static (byte R, byte G, byte B) Shade(byte r, byte g, byte b, (int R, int G, int B) stored)
    {
        var red = stored.R;
        var green = stored.G | (stored.R >> 11);
        var blue = stored.B | (stored.G >> 11);
        return (Modulate(r, red), Modulate(g, green), Modulate(b, blue));
    }

    private static byte Modulate(byte colour, int light)
    {
        return (byte)Math.Min(255, (colour * light) >> 12);
    }

    private static long Intensity(Vector3 direction, long x, long y, long z)
    {
        var dot = ToFixed(direction.X) * x + ToFixed(direction.Y) * y + ToFixed(direction.Z) * z;
        return Math.Clamp(dot >> 12, 0, MaximumLight);
    }

    private static int Channel(Vector3 row, float ambient, long intensity0, long intensity1, long intensity2)
    {
        var sum = ((long)ToFixed(ambient) << 12)
                  + ToFixed(row.X) * intensity0
                  + ToFixed(row.Y) * intensity1
                  + ToFixed(row.Z) * intensity2;
        var light = Math.Clamp(sum >> 12, 0, MaximumLight);
        light = Math.Clamp((WhiteRegister * light) >> 8, 0, MaximumLight);
        return (int)(light & StoredLightMask);
    }

    private static int ToFixed(float value)
    {
        return Math.Clamp((int)MathF.Round(value * FixedOne), short.MinValue, short.MaxValue);
    }
}
