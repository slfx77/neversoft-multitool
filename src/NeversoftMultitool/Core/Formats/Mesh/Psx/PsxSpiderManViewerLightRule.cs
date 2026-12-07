// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;

namespace NeversoftMultitool.Core.Formats.Mesh.Psx;

/// <summary>
///     Finds, by its instruction shape, the part of the Spider-Man character viewer's figure constructor that gives the
///     figure the viewer's light only when one of its faces is lit.
/// </summary>
/// <remarks>
///     <para>
///         The constructor walks every mesh of the figure's region (the count at ppModels[-1], the first mesh at
///         ppModels[0], each mesh's faces after its 28-byte header and 8 bytes per vertex and per normal, the next mesh
///         after its last face) and every face record (stride: the first face word shifted right by 18, in words). It
///         tests the first face word with <c>andi 4</c>. When any face has the bit, it stores the viewer's light
///         into the item's light pointer (+0x38) and ORs 0x480 into the item flags (+0). Otherwise the item keeps the
///         default light its base constructor gave it and the flags 0x2 | 0x200, and the item renderer leaves every
///         face its own lighting bits, so a figure with no lit face is drawn with no light at all.
///     </para>
///     <para>
///         The shape read: <c>lw count,-4(models); lw mesh,0(models)</c>, then <c>lhu</c> of +2, +4 and +6 of the
///         mesh and an <c>addiu</c> of 28, within 24 words before the test; <c>lw word,0(face)</c> within 3 words
///         before <c>andi t,word,4; beq t,zero</c>, with <c>srl stride,word,18</c> in the delay slot or the skipped
///         words and <c>li lit,1</c> among the skipped words; then, within 24 words of the test,
///         <c>beq lit,zero</c> over a block holding <c>lui/addiu light</c> (an offset inside the overlay),
///         <c>lhu flags,0(item); ori flags,flags,0x480; sh flags,0(item)</c> and <c>sw light,0x38(item)</c>. Register
///         choice is free. Exactly one such site makes the rule; none or two do not.
///     </para>
///     <para>
///         Found in Spider-Man 2000-9-1 final at shell+0x5340-0x53D4 (light shell+0x19834), the 2000-6-12 prototype at
///         shell+0x2044-0x20D8 (light shell+0x14F04), and Enter Electro prototype, final and rev1 at
///         shell+0x35F8-0x368C, shell+0x35F8-0x368C and shell+0x363C-0x36D0 (lights shell+0x137B4, 0x137A4 and
///         0x137F0). Each of those builds' executables stores M3d_DefaultLight at item +0x38 in the item constructor
///         (SLUS_008.75 0x80058D90, PSX.EXE 0x80058A24, SLUS_013.78 0x80062C50, SLES_036.23 0x80062C1C, rev1
///         SLUS_013.78 0x80062C40), its item renderer turns flags 0x80 and 0x80 | 0x400 into the same face-flag masks
///         (0xFFF70004 and 0xFFFF000C, final 0x80076648-0x80076680), and the viewer's base constructor ORs only 0x2
///         into the flags (final EXE 0x800596D0). The 2000-4-29 prototype has the same walk and test, but its items
///         keep the light at +0x3C (PSX.EXE 0x80058948) and the routine stores there (shell+0x12DC), so the shape does
///         not match and the rule is not read for it. No other overlay or executable of the final holds the shape.
///     </para>
///     <para>
///         Right after the rule the constructor switches on the item's type, and a case of that switch may light its
///         figure whatever its faces (<see cref="PsxSpiderManViewerTypeSwitch" />).
///     </para>
/// </remarks>
internal static class PsxSpiderManViewerLightRule
{
    /// <summary>The face-word bit the viewer tests: the face is lit.</summary>
    private const uint LitFaceBit = 0x4;

    /// <summary>The shift that turns the first face word into the face record's length in words.</summary>
    private const int FaceStrideShift = 18;

    /// <summary>The region's model count sits one word before its model pointers.</summary>
    private const int ModelCountOffset = -4;

    private const int MeshVertexCountOffset = 2;
    private const int MeshNormalCountOffset = 4;
    private const int MeshFaceCountOffset = 6;

    /// <summary>The mesh header the faces follow, before the vertices and normals.</summary>
    private const int MeshHeaderBytes = 28;

    internal const int ItemFlagsOffset = 0;

    /// <summary>The item's light pointer.</summary>
    private const int ItemLightOffset = 0x38;

    /// <summary>The flags the viewer gives a lit figure: every face lit (0x80) with corner normals (0x400).</summary>
    internal const uint LitItemFlags = 0x480;

    /// <summary>How many words before the test the face word may be loaded.</summary>
    private const int FaceLoadWindow = 3;

    /// <summary>The most words the test's branch may skip after its delay slot.</summary>
    private const int MaximumSkippedWords = 4;

    /// <summary>How many words before the test the mesh walk's loads may start.</summary>
    private const int WalkWindowWords = 24;

    /// <summary>How many words after the test the light store's branch may sit, and how long its block may be.</summary>
    private const int StoreWindowWords = 24;

    internal const uint SpecialOpcode = 0x00;
    internal const uint BeqOpcode = 0x04;
    internal const uint AddiuOpcode = 0x09;
    private const uint AndiOpcode = 0x0C;
    internal const uint OriOpcode = 0x0D;
    internal const uint LuiOpcode = 0x0F;
    private const uint LwOpcode = 0x23;
    internal const uint LhuOpcode = 0x25;
    internal const uint ShOpcode = 0x29;
    private const uint SwOpcode = 0x2B;
    private const uint SrlFunction = 0x02;

    /// <summary>No register: a register map entry that holds nothing yet.</summary>
    internal const int None = -1;

    /// <summary>Whether a shell.bin holds the viewer's lit-face rule.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <returns>Whether exactly one site has the shape.</returns>
    internal static bool IsPresent(ReadOnlySpan<byte> shell) => TryFindSite(shell, out _);

    /// <summary>
    ///     The figure types the viewer lights whatever their faces: the cases of the type switch after the rule that
    ///     set the item flags 0x480 with no test (<see cref="PsxSpiderManViewerTypeSwitch" />).
    /// </summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <returns>The types in ascending order; none when the rule is not found or no case lights its figure.</returns>
    internal static int[] FindAlwaysLitTypes(ReadOnlySpan<byte> shell)
    {
        if (!TryFindSite(shell, out var site))
        {
            return [];
        }

        return PsxSpiderManViewerTypeSwitch.ReadAlwaysLitTypes(shell, site.Item, site.BlockEnd);
    }

    /// <summary>Finds the one site of the rule.</summary>
    /// <param name="shell">The whole shell.bin.</param>
    /// <param name="site">The item register and the end of the block that stores the light, when exactly one site has the shape.</param>
    /// <returns>Whether exactly one site has the shape.</returns>
    private static bool TryFindSite(ReadOnlySpan<byte> shell, out Site site)
    {
        var words = shell.Length / 4;
        var sites = 0;
        site = default;
        for (var word = 0; word + 2 < words; word++)
        {
            if (TryReadSite(shell, words, word, out var found))
            {
                site = found;
                sites++;
            }
        }

        return sites == 1;
    }

    /// <summary>Tests whether the face test of the routine is at a word and the rest of the routine is around it.</summary>
    private static bool TryReadSite(ReadOnlySpan<byte> shell, int words, int test, out Site site)
    {
        site = default;
        var andi = Word(shell, test);
        if (Opcode(andi) != AndiOpcode || Immediate(andi) != LitFaceBit)
        {
            return false;
        }

        var faceWord = Rs(andi);
        var branch = Word(shell, test + 1);
        if (Opcode(branch) != BeqOpcode || Rs(branch) != Rt(andi) || Rt(branch) != 0)
        {
            return false;
        }

        var skipEnd = test + 2 + SignedImmediate(branch);
        if (skipEnd <= test + 2 || skipEnd > test + 2 + MaximumSkippedWords || skipEnd > words)
        {
            return false;
        }

        var lit = FindLitFlag(shell, test + 3, skipEnd);
        return lit > 0 &&
               ShiftsTheFaceStride(shell, test + 2, skipEnd, faceWord) &&
               LoadsTheFaceWord(shell, test, faceWord) &&
               WalksEveryMesh(shell, test) &&
               StoresTheLightWhenLit(shell, words, skipEnd, test, lit, out site);
    }

    /// <summary>Finds <c>li lit,1</c> among the words the test skips.</summary>
    /// <returns>The flag register, or <see cref="None" />.</returns>
    private static int FindLitFlag(ReadOnlySpan<byte> shell, int first, int end)
    {
        var lit = None;
        for (var word = first; word < end; word++)
        {
            var instruction = Word(shell, word);
            if ((Opcode(instruction) is AddiuOpcode or OriOpcode) && Rs(instruction) == 0 && Immediate(instruction) == 1)
            {
                lit = (int)Rt(instruction);
            }
        }

        return lit;
    }

    /// <summary>Whether <c>srl stride,word,18</c> is in the delay slot or the skipped words.</summary>
    private static bool ShiftsTheFaceStride(ReadOnlySpan<byte> shell, int first, int end, uint faceWord)
    {
        for (var word = first; word < end; word++)
        {
            var instruction = Word(shell, word);
            if (Opcode(instruction) == SpecialOpcode && (instruction & 0x3F) == SrlFunction &&
                Rt(instruction) == faceWord && Field(instruction, 6) == FaceStrideShift)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether <c>lw word,0(face)</c> sits just before the test.</summary>
    private static bool LoadsTheFaceWord(ReadOnlySpan<byte> shell, int test, uint faceWord)
    {
        for (var word = Math.Max(0, test - FaceLoadWindow); word < test; word++)
        {
            var instruction = Word(shell, word);
            if (Opcode(instruction) == LwOpcode && Rt(instruction) == faceWord && SignedImmediate(instruction) == 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Whether the model count and first mesh are loaded from the region's model pointers before the test, and the
    ///     mesh's vertex, normal and face counts and header size are read after them.
    /// </summary>
    private static bool WalksEveryMesh(ReadOnlySpan<byte> shell, int test)
    {
        var walk = None;
        uint mesh = 0;
        for (var word = Math.Max(0, test - WalkWindowWords); word + 1 < test; word++)
        {
            var count = Word(shell, word);
            var first = Word(shell, word + 1);
            if (Opcode(count) == LwOpcode && SignedImmediate(count) == ModelCountOffset &&
                Opcode(first) == LwOpcode && SignedImmediate(first) == 0 && Rs(first) == Rs(count))
            {
                walk = word;
                mesh = Rt(first);
            }
        }

        if (walk == None)
        {
            return false;
        }

        bool vertices = false, normals = false, faces = false, header = false;
        for (var word = walk + 2; word < test; word++)
        {
            var instruction = Word(shell, word);
            if (Opcode(instruction) == LhuOpcode && Rs(instruction) == mesh)
            {
                vertices |= SignedImmediate(instruction) == MeshVertexCountOffset;
                normals |= SignedImmediate(instruction) == MeshNormalCountOffset;
                faces |= SignedImmediate(instruction) == MeshFaceCountOffset;
            }

            header |= Opcode(instruction) == AddiuOpcode && SignedImmediate(instruction) == MeshHeaderBytes;
        }

        return vertices && normals && faces && header;
    }

    /// <summary>Whether a branch on the lit flag guards the light and flag stores into one item.</summary>
    /// <param name="site">The item's register and the word the guarded block ends at, when it does.</param>
    private static bool StoresTheLightWhenLit(ReadOnlySpan<byte> shell, int words, int from, int test, int lit,
        out Site site)
    {
        site = default;
        for (var word = from; word < Math.Min(words - 1, test + StoreWindowWords); word++)
        {
            var branch = Word(shell, word);
            if (Opcode(branch) != BeqOpcode || (int)Rs(branch) != lit || Rt(branch) != 0)
            {
                continue;
            }

            var end = word + 1 + SignedImmediate(branch);
            if (end <= word + 1 || end > word + 1 + StoreWindowWords || end > words)
            {
                continue;
            }

            var item = FindTheItemStoredInto(shell, word + 1, end);
            if (item != None)
            {
                site = new Site(item, end);
                return true;
            }
        }

        return false;
    }

    /// <summary>
    ///     Finds the item of a block that loads the item flags, ORs 0x480 into them and stores them back, and stores a
    ///     pointer it forms inside the overlay into the same item's light.
    /// </summary>
    /// <returns>The item's register, or <see cref="None" /> when the block does not store both into one item.</returns>
    private static int FindTheItemStoredInto(ReadOnlySpan<byte> shell, int first, int end)
    {
        Span<long> pointers = stackalloc long[32];
        Span<int> loadedFrom = stackalloc int[32];
        Span<int> raisedFrom = stackalloc int[32];
        pointers.Fill(None);
        loadedFrom.Fill(None);
        raisedFrom.Fill(None);
        var flagsItem = None;
        var lightItem = None;
        for (var word = first; word < end; word++)
        {
            var instruction = Word(shell, word);
            var rs = (int)Rs(instruction);
            var rt = (int)Rt(instruction);
            switch (Opcode(instruction))
            {
                case LuiOpcode:
                    pointers[rt] = (long)Immediate(instruction) << 16;
                    break;
                case AddiuOpcode when rs == rt && pointers[rt] != None:
                    pointers[rt] += SignedImmediate(instruction);
                    break;
                case LhuOpcode when SignedImmediate(instruction) == ItemFlagsOffset:
                    loadedFrom[rt] = rs;
                    break;
                case OriOpcode when Immediate(instruction) == LitItemFlags && loadedFrom[rs] != None:
                    raisedFrom[rt] = loadedFrom[rs];
                    break;
                case ShOpcode when SignedImmediate(instruction) == ItemFlagsOffset && raisedFrom[rt] == rs:
                    flagsItem = rs;
                    break;
                case SwOpcode when SignedImmediate(instruction) == ItemLightOffset && pointers[rt] > 0 &&
                                   pointers[rt] < shell.Length:
                    lightItem = rs;
                    break;
            }
        }

        return flagsItem == lightItem ? flagsItem : None;
    }

    internal static uint Word(ReadOnlySpan<byte> shell, int word) =>
        BinaryPrimitives.ReadUInt32LittleEndian(shell.Slice(word * 4, 4));

    internal static uint Opcode(uint instruction) => instruction >> 26;

    internal static uint Rs(uint instruction) => Field(instruction, 21);

    internal static uint Rt(uint instruction) => Field(instruction, 16);

    internal static uint Field(uint instruction, int shift) => (instruction >> shift) & 0x1F;

    internal static uint Immediate(uint instruction) => instruction & 0xFFFF;

    internal static int SignedImmediate(uint instruction) => (short)(instruction & 0xFFFF);

    /// <summary>The rule's one site: the register that holds the item, and the word its guarded light store ends at.</summary>
    private readonly record struct Site(int Item, int BlockEnd);
}
