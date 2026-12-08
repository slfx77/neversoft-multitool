// SPDX-License-Identifier: 0BSD

using System.Buffers.Binary;
using System.Text;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

/// <summary>
///     Hand-assembled PS-X EXE images for the sprite expansion tests: gp, a caller of SetResolution, SetResolution, the
///     sprite branch and handler and the camera view build at fixed words, no-ops between them, loaded at 0x80010000.
/// </summary>
internal static class PsxSpriteExpansionImage
{
    internal const int HeaderSize = 0x800;
    internal const uint LoadAddress = 0x80010000;
    internal const int CodeWords = 256;

    internal const int GpWord = 4;
    internal const int CallerWord = 8;
    internal const int BodyWord = 32;
    internal const int BranchWord = 72;
    internal const int HandlerWord = 96;
    internal const int ViewWord = 136;

    /// <summary>A free place for a second caller, branch, body or view build; nothing after it is used.</summary>
    internal const int SpareWord = 192;

    /// <summary>The distance from a view build's source pointer to its row counter.</summary>
    internal const int SourceRowDistance = 8;

    /// <summary>The gp-relative offset of PixelAspectX, 0x80020100.</summary>
    internal const short AspectXOffset = 0x100;

    /// <summary>The gp-relative offset of PixelAspectY, 0x80020104.</summary>
    internal const short AspectYOffset = 0x104;

    /// <summary><c>addiu s0,s5,84</c>: the view build's source pointer at the inverse's first row.</summary>
    internal const uint SourceRowZero = 0x26B00054;

    internal const uint Nop = 0;

    /// <summary><c>lui gp,0x8002; addiu gp,gp,0</c>: gp is 0x80020000.</summary>
    internal static readonly uint[] GpSetup = [0x3C1C8002, 0x279C0000];

    /// <summary>The hand-assembled code: gp, the caller, SetResolution, the branch, the handler and the view build.</summary>
    /// <param name="width">The width the caller passes.</param>
    /// <param name="height">The height the caller passes.</param>
    /// <param name="r11">The handler's immediate.</param>
    /// <returns>The code words, no-ops between the pieces.</returns>
    internal static uint[] Code(short width = 512, short height = 240, short r11 = 10485)
    {
        var code = new uint[CodeWords];
        Place(code, GpWord, GpSetup);
        Place(code, CallerWord, Caller(width, height));
        Place(code, BodyWord, SetResolutionBody());
        Place(code, BranchWord, SpriteBranch(BranchWord, HandlerWord));
        Place(code, HandlerWord, SpriteHandler(r11));
        Place(code, ViewWord - SourceRowDistance, [SourceRowZero]);
        Place(code, ViewWord, ViewBuild(AspectYOffset, AspectXOffset));
        return code;
    }

    /// <summary>
    ///     The code of a game without SetResolution: the branch and the handler as in <see cref="Code" />, no caller and
    ///     no body, and the view build that stretches row 0 by 8/5 at <see cref="SpareWord" />.
    /// </summary>
    internal static uint[] FixedStretchCode()
    {
        var code = Code();
        Clear(code, CallerWord, 3);
        Clear(code, BodyWord, 29);
        Place(code, SpareWord, FixedRowZeroBuild());
        return code;
    }

    /// <summary><c>addiu a0,zero,width; jal SetResolution; addiu a1,zero,height</c>.</summary>
    internal static uint[] Caller(short width, short height) =>
        [LoadA0(width), Jal(BodyWord), LoadA1(height)];

    /// <summary><c>addiu a0,zero,value</c>.</summary>
    internal static uint LoadA0(short value) => 0x24040000u | (ushort)value;

    /// <summary><c>addiu a1,zero,value</c>.</summary>
    internal static uint LoadA1(short value) => 0x24050000u | (ushort)value;

    /// <summary>
    ///     SetResolution storing W at 0x800200F8, H at 0x800200FC, PixelAspectX at 0x80020100 and PixelAspectY at
    ///     0x80020104.
    /// </summary>
    internal static uint[] SetResolutionBody() =>
    [
        0x00041040, 0x00443021, 0x3C018002, 0xAC2400F8, 0x00052080, 0x0086182B, 0x3C018002, 0xAC2500FC,
        0x1060000B, 0x00051380, 0x00061300, 0x0044001B, 0x00001012, 0x24031000, 0x3C018002, 0xAC230100,
        0x3C018002, 0xAC220104, 0x03E00008, Nop, 0x0046001B, 0x00001012, 0x24031000, 0x3C018002,
        0xAC230104, 0x3C018002, 0xAC220100, 0x03E00008, Nop
    ];

    /// <summary><c>lh t0,6(a0); addiu a0,8; addiu a1,-1; RTPS; andi t0,0x10; bnez t0,handler</c>.</summary>
    internal static uint[] SpriteBranch(int at, int handler) =>
    [
        0x84880006, 0x24840008, 0x24A5FFFF, 0x4A180001, 0x31080010,
        0x15000000u | (ushort)(short)(handler - (at + 6))
    ];

    /// <summary>The handler's first eleven words, loading diag(r11, 4096, 4096) and a zero screen offset.</summary>
    internal static uint[] SpriteHandler(short r11) =>
    [
        0x2484FFF8, 0x24A50001, 0x24080000u | (ushort)r11, 0x48C80000, 0x48C00800, 0x24081000, 0x48C81000,
        0x48C01800, 0x48C82000, 0x48C0C000, 0x48C0C800
    ];

    /// <summary>The view build with base s5, scaling row 0 and row 1 by the globals at the given gp offsets.</summary>
    internal static uint[] ViewBuild(short rowZero, short rowOne) =>
    [
        0x00005021, 0x26A90080, 0x26A80060, 0x26A7007A, 0x26A6005A, 0x26A50074,
        0x8F8C0000 | (ushort)rowZero, 0x8F8B0000 | (ushort)rowOne,
        0x86020000, Nop, 0x004C0018, 0x00001012, 0x00021303, 0xA4A20000, 0x84C30000, Nop, 0x006B0018,
        0x26100002, 0x254A0001, 0x24C60002, 0x24A50002, 0x29420003, 0x00001812, 0x00031B03, 0xA4E30000,
        0x95040000, 0x25080002, 0x24E70002, 0xA5240000, 0x1440FFEA, 0x25290002
    ];

    /// <summary>
    ///     Apocalypse's view build (0x8007EA60): <c>lui a2,0x6666; ori a2,a2,0x6667; move a1,s7</c>, then the loop that
    ///     writes (row 0 &lt;&lt; 3) / 5 and copies rows 1 and 2, three columns.
    /// </summary>
    internal static uint[] FixedRowZeroBuild() =>
    [
        0x3C066666, 0x34C66667, 0x02E02821,
        0x84A30054, Nop, 0x000318C0, 0x00660018, 0x26520001, 0x94A2005A, 0x94A40060, 0x00031FC3, 0xA4A2007A,
        0xA4A40080, 0x00003810, 0x00071043, 0x00431023, 0xA4A20074, 0x2A420003, 0x1440FFF0, 0x24A50002
    ];

    internal static uint Jal(int word) => 0x0C000000 | ((Address(word) >> 2) & 0x03FFFFFF);

    internal static uint Address(int word) => LoadAddress + (uint)word * 4;

    internal static void Place(uint[] code, int at, uint[] words) => words.CopyTo(code, at);

    internal static void Clear(uint[] code, int at, int count) => Array.Clear(code, at, count);

    /// <summary>A PS-X EXE image: the magic, the load address and the code words.</summary>
    internal static byte[] Image(uint[] code, string magic = "PS-X EXE")
    {
        var image = new byte[HeaderSize + code.Length * 4];
        Encoding.ASCII.GetBytes(magic).CopyTo(image, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(0x18), LoadAddress);
        for (var index = 0; index < code.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(image.AsSpan(HeaderSize + index * 4), code[index]);
        }

        return image;
    }

    /// <summary>The word at an address of an executable loaded at 0x80010000.</summary>
    internal static uint WordAt(byte[] image, uint address) =>
        BinaryPrimitives.ReadUInt32LittleEndian(image.AsSpan(HeaderSize + (int)(address - LoadAddress)));

    /// <summary>A copy of an executable loaded at 0x80010000 with one word changed.</summary>
    internal static byte[] Patched(byte[] image, uint address, uint word)
    {
        var copy = image.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(HeaderSize + (int)(address - LoadAddress)), word);
        return copy;
    }
}
