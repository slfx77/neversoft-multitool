// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats.Archives;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Qb;

public sealed class DhjWiiCourseLightingTests(TestPaths paths)
{
    private const string Zone = "z_example";
    private const uint Callback = 0x01234567;
    private const uint State = 0x12345678;
    private static readonly uint Startup = Key.HashLower(Zone + "_startup");

    [Fact]
    public void StartupPreservesExplicitSectionIdentityAndOriginalFloatSpecular()
    {
        var light = Read(StartupScript(Callback), CallbackScript());

        Assert.Equal(new(Startup, Callback, State, 45, 180, 0.7f, 1.5f), light);
    }

    [Fact]
    public void UncalledCallbackAndMissingBumpLightFieldAreUnqualified()
    {
        Assert.Null(Read(StartupScript(Callback + 1), CallbackScript()));
        Assert.Null(Read(StartupScript(Callback), CallbackScript(), includePower: false));
    }

    [Fact]
    public void DuplicateCallsAndMalformedSelectedInlineStateAreRejected()
    {
        Assert.Throws<InvalidDataException>(() => Read(StartupScript(Callback, Callback), CallbackScript()));
        var malformed = CallbackScript();
        WriteWord(malformed, 24, 0x13);
        Assert.Throws<InvalidDataException>(() => Read(StartupScript(Callback), malformed));
    }

    [CorpusFact]
    public void EdinburghHeadOwnsItsStartupLightWhileLinkedZoneHasNoOverride()
    {
        var install = Path.Combine(paths.SampleBuildsDir ?? "",
            paths.ResolveBuildName("Tony Hawk's Downhill Jam (2006-11-19, Wii - Final)"));
        var head = Path.Combine(install, "worlds", "worldZones", "Z_EDN");
        var linked = Path.Combine(install, "worlds", "worldZones", "z_edn09", "z_edn09.pak.ngc");
        Assert.SkipUnless(File.Exists(Path.Combine(head, "z_edn.pak.ngc")) && File.Exists(linked),
            "The original Downhill Jam Wii Edinburgh packages are unavailable.");

        var token = TestContext.Current.CancellationToken;
        var ordinary = DhjWiiCourseLighting.Read(DhjWiiZoneSection.Open(install, "Z_EDN", token), token);
        Assert.Equal(new(0xA605CC06, 0x3B0D644D, 0x61FAF730, 45, 180, 0.7f, 1f), ordinary);
        Assert.Null(DhjWiiCourseLighting.Read(DhjWiiZoneSection.Open(install, "Z_EDN09", token), token));

        var net = Path.Combine(head, "z_edn_net.pak.ngc");
        Assert.SkipUnless(File.Exists(net), "The original network Edinburgh head-zone package is unavailable.");
        using var input = File.OpenRead(net);
        Assert.Equal(ordinary,
            DhjWiiCourseLighting.Read(input, PakArchive.GetHeaderRelativeWiiPrimaryFileList(input, token), "z_edn", token));
    }

    private static DhjWiiCourseLight? Read(byte[] startup, byte[] callback, bool includePower = true)
    {
        using var stream = new MemoryStream();
        stream.Write(Convert.FromHexString("00000000000000001C0802041004080C0C0802041402040C10100C00"));
        WriteScript(stream, Startup, startup);
        WriteScript(stream, Callback, callback);

        var state = (int)stream.Position;
        var fields = new (string Key, uint Info, uint Value)[]
        {
            ("bumpLight_pitch", 0x00810000, 45),
            ("bumpLight_heading", 0x00810000, 180),
            ("bumpLight_ambient", 0x00820000, BitConverter.SingleToUInt32Bits(0.7f)),
            ("bumpLight_specularPower", 0x00820000, BitConverter.SingleToUInt32Bits(1.5f))
        };
        var count = includePower ? fields.Length : fields.Length - 1;
        var section = new byte[28 + 16 * count];
        WriteWord(section, 0, 0x00200A00);
        WriteWord(section, 4, State);
        WriteWord(section, 12, (uint)(state + 20));
        WriteWord(section, 20, 0x00000100);
        WriteWord(section, 24, (uint)(state + 28));
        for (var i = 0; i < count; i++)
        {
            var field = 28 + 16 * i;
            var (key, info, value) = fields[i];
            WriteWord(section, field, info);
            WriteWord(section, field + 4, Key.HashLower(key));
            WriteWord(section, field + 8, value);
            WriteWord(section, field + 12, i + 1 == count ? 0u : (uint)(state + field + 16));
        }

        stream.Write(section);
        var bytes = stream.ToArray();
        WriteWord(bytes, 4, (uint)bytes.Length);
        return DhjWiiCourseLighting.Read(bytes, "synthetic.sqb", Zone);
    }

    private static byte[] StartupScript(params uint[] callbacks)
    {
        // The final byte of the index would be an end-of-line token in a bytewise search.
        var first = new byte[] { 1, 0x16, 0, 0, 0, 0, 0x4B, 0, 0, 0, 1 };
        BinaryPrimitives.WriteUInt32LittleEndian(first.AsSpan(2), Key.HashLower("LoadSound"));
        using var stream = new MemoryStream();
        stream.Write(first);
        foreach (var callback in callbacks)
        {
            var action = new byte[] { 1, 0x16, 0, 0, 0, 0, 0x16, 0, 0, 0, 0 };
            BinaryPrimitives.WriteUInt32LittleEndian(action.AsSpan(2), Key.HashLower("SpawnScript"));
            BinaryPrimitives.WriteUInt32LittleEndian(action.AsSpan(7), callback);
            stream.Write(action);
        }
        stream.WriteByte(1);
        stream.WriteByte(0x24);
        return stream.ToArray();
    }

    private static byte[] CallbackScript()
    {
        var bytes = new byte[38];
        bytes[0] = bytes[36] = 1;
        bytes[1] = 0x16;
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), Key.HashLower("TODManager_SetTempTOD"));
        bytes[6] = 0x4A;
        bytes[7] = 24;
        WriteWord(bytes, 12, 0x00000100);
        WriteWord(bytes, 16, 8);
        WriteWord(bytes, 20, 0x008D0000);
        WriteWord(bytes, 28, State);
        bytes[37] = 0x24;
        return bytes;
    }

    private static void WriteScript(Stream stream, uint key, byte[] body)
    {
        var data = new byte[(32 + body.Length + 3) & ~3];
        WriteWord(data, 0, 0x00200700);
        WriteWord(data, 4, key);
        WriteWord(data, 12, (uint)(stream.Position + 20));
        WriteWord(data, 24, (uint)body.Length);
        WriteWord(data, 28, (uint)body.Length);
        body.CopyTo(data, 32);
        stream.Write(data);
    }

    private static void WriteWord(byte[] bytes, int offset, uint value)
        => BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset), value);
}
