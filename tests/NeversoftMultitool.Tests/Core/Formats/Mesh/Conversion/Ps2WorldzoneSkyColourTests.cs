// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Mesh.Ps2Scene;
using NeversoftMultitool.Tests.Core.Formats.Archives;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneSkyColourTests(TestPaths paths)
{
    private const string Script = "worlds/worldzones/z_sm/z_sm_scripts.qb.ps2";
    private const uint Red = 0xBFAC0E79, Green = 0xCFC99E4A, Blue = 0x18AFBF41;

    [CorpusFact]
    public void OriginalSantaMonicaSkyUsesTheSelectedRetailPreset()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Original PS2 game unavailable.");
        var path = Path.Combine(builds, paths.ResolveBuildName("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)"),
            "DATAP", "worlds", "worldzones", "z_sm", "z_sm.pak.ps2");
        Assert.SkipWhen(!File.Exists(path), "THAW PS2 Santa Monica source is unavailable.");
        var bytes = File.ReadAllBytes(path);
        var token = TestContext.Current.CancellationToken;
        Assert.Equal(0x809B8076u, Ps2WorldzoneSkyColour.TryRead(bytes, WorldzoneTimeOfDay.Day, token));
        Assert.Equal(0x809B8076u, Ps2WorldzoneSkyColour.TryRead(bytes, WorldzoneTimeOfDay.All, token));
        Assert.Equal(0x801C1423u, Ps2WorldzoneSkyColour.TryRead(bytes, WorldzoneTimeOfDay.Night, token));
    }

    [Fact]
    public void RequiresUniqueOwningScriptAndThreeUniqueByteRangeIntegerFields()
    {
        var token = TestContext.Current.CancellationToken;
        var valid = Section((Red, 5), (Green, 200), (Blue, 129));
        Assert.Equal(0x8081C805u, Read(Package(Script, valid)));
        Assert.Null(Read(Package("other/z_sm_scripts.qb.ps2", valid)));
        Assert.Null(Read(Package(Script, valid, valid)));
        Assert.Null(Read(Package(Script, Section((Red, 5), (Green, 200)))));
        Assert.Null(Read(Package(Script, Section((Red, 5), (Green, 200), (Blue, 256)))));
        Assert.Null(Read(Package(Script, Section((Red, 5), (Green, 200), (Red, 6), (Blue, 129)))));
        Assert.Null(Ps2WorldzoneSkyColour.TryRead(Package(Script, valid), WorldzoneTimeOfDay.Night, token));

        uint? Read(byte[] bytes) => Ps2WorldzoneSkyColour.TryRead(bytes, WorldzoneTimeOfDay.Day, token);
    }

    private static byte[] Package(string path, params byte[][] payloads)
    {
        var bytes = PakRetainedArchiveFixture.Stored(false, true,
            payloads.Select(payload => (path, 0x5D796624u, 0x3E8D19D7u, payload)).ToArray());
        for (var i = 0; i < payloads.Length; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 192 + 12), 0xCF960AE2);
        }
        return bytes;
    }

    // One original-format PS2 section containing a linked list of integer fields.
    private static byte[] Section(params (uint Key, uint Value)[] fields)
    {
        var bytes = new byte[56 + fields.Length * 16];
        Convert.FromHexString("1C0802041004080C0C0802041402040C10100C00").CopyTo(bytes, 8);
        Write(4, (uint)bytes.Length);
        Write(28, 0x000A0400);
        Write(32, 0x21F8C5E8);
        Write(40, 48);
        Write(48, 0x10000);
        Write(52, 56);
        for (var i = 0; i < fields.Length; i++)
        {
            var offset = 56 + i * 16;
            Write(offset, 0x300);
            Write(offset + 4, fields[i].Key);
            Write(offset + 8, fields[i].Value);
            Write(offset + 12, i + 1 < fields.Length ? (uint)(offset + 16) : 0u);
        }
        return bytes;

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}
