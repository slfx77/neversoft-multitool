// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     The engine facts this tool reads from one PlayStation executable (a PS-X EXE image), or the default item light
///     alone from a console port's executable, so that behaviour which differs between builds of the same file
///     version is taken from the build's own code.
/// </summary>
/// <remarks>
///     <para>
///         The wibble gate is the immediate of the load-time routine M3dInit_FlagZeroWibbles (named in the THPS2
///         prototype). It sets both zero-amplitude bytes of a tag-6 item, then clears an axis when any corner nibble
///         of any face of the item is the gate or more. Each of its eight tests is
///         <c>srl rd,rt,4; slti/sltiu rs=rd,N; beqz/bnez; delay slot; sb zero,0xE or 0xF(base)</c>, and the tests sit
///         within 12 words of each other. The shipped builds use 6 (Spider-Man 2000-4-29 and 2000-6-12 prototypes and
///         SLUS_008.75; Spider-Man 2 prototype, final and rev1; THPS2 2000-3-29 and 2000-6-2 prototypes) or 2 (THPS2
///         2000-5-9 demo and SLUS_010.66, THPS3 SLUS_014.19, THPS4 SLUS_014.85). THPS1 and its 1999-1-4 prototype,
///         Apocalypse, the Spider-Man 1999-12-15 prototype and the Spider-Man engine of the 2000-2-4 demo disc
///         (HARNESS.EXE) have no such routine, so every non-zero amplitude is drawn.
///     </para>
///     <para>
///         The default item light is M3d_DefaultLight as the executables store it: the light rows (0,4096,0),
///         (0,-4096,0), (0,0,4096) and a zero pad, the colour rows (4096,2304,2048), (2048,3328,2048), (512,4096,2048)
///         and a zero pad, then the ambient 512 three times as 32-bit words (Spider-Man final at 0x800A6214, file offset
///         0x96A14). Every PS1 executable listed above carries it except Apocalypse's.
///     </para>
///     <para>
///         Two console ports carry the same 52 bytes, little-endian like the PS1 image, and their code stores the
///         block's address into a structure field, as the PS1 item constructor stores it into mpLight (the field is
///         named only by that likeness): THPS2 for Dreamcast (1ST_READ.BIN,
///         file offset 0x1C7708, address 0x8C1D7708, two stores) and THPS2X for Xbox (default.xbe, file offset
///         0x27A2B4, address 0x00289134, five stores). <see cref="ReadPort" /> reads only this block from such an
///         executable; the ports' own routines for the wibble gate were not read. The Spider-Man Dreamcast prototype
///         and Windows executables (1ST_READ.BIN, SpideyPC.exe) and the THPS N-Gage executable hold neither of its
///         matrices.
///     </para>
///     <para>
///         The sprite expansion is read by <see cref="PsxSpriteExpansionReader" />: the sprite handler's R11 and the
///         stretch the camera's view build gives view row 0, each from the code that establishes it. Spider-Man final
///         (SLUS_008.75) and its 1999-12-15, 2000-4-29 and 2000-6-12 prototypes, the Spider-Man 2 NTSC prototype and
///         rev1 (SLUS_013.78), THPS1 final (SLUS_008.60) and its 1999-1-4 prototype, THPS2 final (SLUS_010.66), its
///         SLUS_900.86 prototypes and 2000-5-9 demo, THPS3 (SLUS_014.19) and THPS4 (SLUS_014.85) give
///         (10485, 6553, 4096); the Spider-Man 2 PAL final (SLES_036.23) gives (10485, 6144, 4096); Apocalypse
///         (SLUS_003.73), which has no SetResolution, gives (10485, 8, 5). The executables of the 2000-2-4 Spider-Man
///         disc give none (the launcher has no sprite branch, and HARNESS.EXE's callers pass both 512x256 and
///         512x240), and a port's executable is not read for it.
///     </para>
///     <para>
///         How the build runs colour pulses and texture wibbles is read by <see cref="PsxSurfaceEffectReader" />: the
///         16-step tile-wrap cap, the return on region 255, the counter the render setup latches, the regions it
///         passes, the video mode the code sets and the lit helper of ProcessPolys. With the wibble gate they give the
///         build's <see cref="SurfaceEffectVariant" />. Every PlayStation
///         executable listed above has the routines except the 2000-2-4 disc's launcher (SCED_026.36); a port's
///         executable is not read for them.
///     </para>
///     <para>
///         How the build places a face in its ordering table is read by <see cref="PsxOrderingTableReader" />: the bias
///         slot layout, the negative clamp and whether item bytes fill the slots. Every PlayStation executable listed
///         above gives it except the 2000-2-4 disc's launcher; a port's executable is not read for it.
///     </para>
/// </remarks>
/// <param name="WibbleSineGate">
///     The amplitude nibble from which the load-time routine keeps an axis's sine, or null when the executable has
///     no such routine or it was not found.
/// </param>
/// <param name="HasDefaultItemLight">Whether the executable carries the default item light rig.</param>
/// <param name="SpriteExpansion">
///     The constants with which the build expands sprite corners in screen space, or null when the executable does
///     not establish them.
/// </param>
/// <param name="SurfaceEffects">
///     How the build runs colour pulses and texture wibbles, or null when the executable was not read or its
///     routines were not found.
/// </param>
/// <param name="OrderingTable">
///     How the build places a face in its ordering table (<see cref="PsxOrderingTableReader" />), or null when the
///     executable was not read or its bias selection and slot fills were not matched: ordering not read.
/// </param>
internal sealed record PsxEngineProfile(
    int? WibbleSineGate,
    bool HasDefaultItemLight,
    PsxSpriteExpansion? SpriteExpansion = null,
    PsxSurfaceEffectProfile? SurfaceEffects = null,
    PsxOrderingTable? OrderingTable = null)
{
    /// <summary>The PS-X EXE header size; the code and data of the image start here.</summary>
    private const int CodeOffset = 0x800;

    /// <summary>The fewest gate tests that make up the load-time routine.</summary>
    private const int MinimumGateSites = 4;

    /// <summary>The largest distance in words between two neighbouring gate tests of the routine.</summary>
    private const int GateSiteSpacing = 12;

    private const uint SrlFunction = 0x02;
    private const uint SltiOpcode = 0x0A;
    private const uint SltiuOpcode = 0x0B;
    private const uint BeqOpcode = 0x04;
    private const uint BneOpcode = 0x05;
    private const uint SbOpcode = 0x28;
    private const uint ZeroUFlagOffset = 0x0E;
    private const uint ZeroVFlagOffset = 0x0F;

    /// <summary>M3d_DefaultLight as the executables store it, from its first light row to its ambient.</summary>
    private static readonly byte[] DefaultItemLight = CreateDefaultItemLight();

    /// <summary>
    ///     No executable was read: wibbles keep the bytes their file stores, and no default light or sprite expansion
    ///     is known.
    /// </summary>
    internal static PsxEngineProfile Unknown { get; } = new(null, false);

    /// <summary>
    ///     The way this build runs colour pulses and texture wibbles, or null when its routines were not read or no
    ///     executable on hand combines its facts this way.
    /// </summary>
    internal PsxSurfaceEffectVariant? SurfaceEffectVariant => SurfaceEffects?.Variant(WibbleSineGate);

    /// <summary>Whether an image starts with the PS-X EXE magic.</summary>
    /// <param name="image">The file, or at least its first eight bytes.</param>
    /// <returns>Whether it is a PlayStation executable.</returns>
    internal static bool HasMagic(ReadOnlySpan<byte> image) => image.StartsWith("PS-X EXE"u8);

    /// <summary>Reads the engine facts from one executable image.</summary>
    /// <param name="executable">The whole executable file.</param>
    /// <returns>The facts, or <see cref="Unknown" /> when the image does not start with the PS-X EXE magic.</returns>
    internal static PsxEngineProfile Read(ReadOnlySpan<byte> executable)
    {
        if (!HasMagic(executable) || executable.Length <= CodeOffset)
        {
            return Unknown;
        }

        var image = executable[CodeOffset..];
        return new PsxEngineProfile(ReadWibbleSineGate(image), image.IndexOf(DefaultItemLight) >= 0,
            PsxSpriteExpansionReader.Read(executable, out _), PsxSurfaceEffectReader.Read(executable),
            PsxOrderingTableReader.Read(executable, out _));
    }

    /// <summary>Reads the default item light alone from a console port's main executable.</summary>
    /// <param name="executable">The whole executable file, such as a Dreamcast 1ST_READ.BIN or an Xbox default.xbe.</param>
    /// <returns>No wibble gate or sprite expansion, and whether the block is anywhere in the file.</returns>
    internal static PsxEngineProfile ReadPort(ReadOnlySpan<byte> executable) =>
        new(null, executable.IndexOf(DefaultItemLight) >= 0);

    /// <summary>Finds the one group of gate tests and returns the immediate they share.</summary>
    /// <param name="code">The image from the end of the header.</param>
    /// <returns>The gate, or null when there is no group, more than one, or a group whose tests disagree.</returns>
    private static int? ReadWibbleSineGate(ReadOnlySpan<byte> code)
    {
        var wordCount = code.Length / 4;
        var groups = 0;
        var groupSites = 0;
        // Far enough back that the first test always starts a group.
        var lastSite = -GateSiteSpacing - 1;
        int? groupGate = null;
        var groupAgrees = true;
        int? gate = null;
        for (var word = 0; word + 4 < wordCount; word++)
        {
            if (!TryReadGateSite(code, word, out var immediate))
            {
                continue;
            }

            if (word - lastSite > GateSiteSpacing)
            {
                CloseGroup();
                groupSites = 0;
                groupGate = immediate;
                groupAgrees = true;
            }

            groupSites++;
            groupAgrees &= groupGate == immediate;
            lastSite = word;
        }

        CloseGroup();
        return groups == 1 ? gate : null;

        void CloseGroup()
        {
            if (groupSites < MinimumGateSites)
            {
                return;
            }

            groups++;
            gate = groupAgrees ? groupGate : null;
        }
    }

    /// <summary>Tests whether one gate test of the load-time routine starts at a word.</summary>
    /// <param name="code">The image from the end of the header.</param>
    /// <param name="word">The word index of the shift; four more words must follow it.</param>
    /// <param name="immediate">The compared nibble limit when the test matches.</param>
    /// <returns>Whether the five words are a shift, a compare, a branch on zero, a delay slot and a zeroing store.</returns>
    private static bool TryReadGateSite(ReadOnlySpan<byte> code, int word, out int immediate)
    {
        immediate = 0;
        var shift = Word(code, word);
        if (shift >> 26 != 0 || (shift & 0x3F) != SrlFunction || Field(shift, 6) != 4 || Field(shift, 21) != 0)
        {
            return false;
        }

        var compare = Word(code, word + 1);
        var compareOpcode = compare >> 26;
        if ((compareOpcode != SltiOpcode && compareOpcode != SltiuOpcode) || Field(compare, 21) != Field(shift, 11))
        {
            return false;
        }

        var branch = Word(code, word + 2);
        var branchOpcode = branch >> 26;
        if ((branchOpcode != BeqOpcode && branchOpcode != BneOpcode) || Field(branch, 21) != Field(compare, 16) ||
            Field(branch, 16) != 0)
        {
            return false;
        }

        var store = Word(code, word + 4);
        var storeOffset = store & 0xFFFF;
        if (store >> 26 != SbOpcode || Field(store, 16) != 0 ||
            (storeOffset != ZeroUFlagOffset && storeOffset != ZeroVFlagOffset))
        {
            return false;
        }

        immediate = (short)(compare & 0xFFFF);
        return true;
    }

    private static uint Word(ReadOnlySpan<byte> code, int word) =>
        BinaryPrimitives.ReadUInt32LittleEndian(code.Slice(word * 4, 4));

    private static uint Field(uint instruction, int shift) => (instruction >> shift) & 0x1F;

    private static byte[] CreateDefaultItemLight()
    {
        short[] lightRows = [0, 0x1000, 0, 0, -0x1000, 0, 0, 0, 0x1000];
        short[] colourRows = [0x1000, 0x0900, 0x0800, 0x0800, 0x0D00, 0x0800, 0x0200, 0x1000, 0x0800];
        const int ambient = 0x0200;
        var table = new byte[(lightRows.Length + 1 + colourRows.Length + 1) * 2 + 3 * 4];
        var offset = 0;
        foreach (var value in lightRows)
        {
            BinaryPrimitives.WriteInt16LittleEndian(table.AsSpan(offset), value);
            offset += 2;
        }

        // Each 3x3 matrix is followed by a zero pad.
        offset += 2;
        foreach (var value in colourRows)
        {
            BinaryPrimitives.WriteInt16LittleEndian(table.AsSpan(offset), value);
            offset += 2;
        }

        offset += 2;
        for (var channel = 0; channel < 3; channel++)
        {
            BinaryPrimitives.WriteInt32LittleEndian(table.AsSpan(offset), ambient);
            offset += 4;
        }

        return table;
    }
}
