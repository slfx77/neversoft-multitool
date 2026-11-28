// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

public sealed class Ps2WorldzoneStoryDefaultsTests(TestPaths paths)
{
    // Original uncompressed PS2 token sequences surrounding the literal rows.
    // GetArraySize flags; i = 0; begin; ChangeNodeFlag(<flags>[<i>]); i = (<i> + 1); repeat <array_size>.
    private static readonly byte[] TableStart = Convert.FromHexString("011645BEFAF4070501");
    private static readonly byte[] ApplyTable = Convert.FromHexString(
        "060116B0C4B5391645BEFAF401168EC9931907170000000001200116306C0A940E2D1645BEFAF4" +
        "052D168EC99319060F01168EC99319070E2D168EC993190B17010000000F01212D164D3D5B7F0124");

    [CorpusFact]
    public void OriginalFreshStoryEnablesTheIntactCourthouseAndDisablesTheDestroyedRoof()
    {
        var builds = paths.SampleBuildsDir;
        Assert.SkipWhen(builds is null, "Original PS2 game unavailable.");
        var zone = Path.Combine(builds, paths.ResolveBuildName("Tony Hawk's American Wasteland (2005-8-22, PS2 - Final)"),
            "DATAP", "worlds", "worldzones", "z_sm", "z_sm.pak.ps2");
        Assert.SkipWhen(!File.Exists(zone), "Santa Monica WorldZone unavailable.");
        var enabled = Ps2WorldzoneStoryDefaults.TryRead(new FileSystemAssetSource(zone), TestContext.Current.CancellationToken);
        Assert.NotNull(enabled);
        Assert.Equal(141, enabled.Count);
        Assert.Contains(0x15DF2DB7u, enabled);
        Assert.DoesNotContain(Key.HashLower("NODEFLAG_Z_SM_COURTHOUSEROOF_AFTER"), enabled);
        Assert.Contains(Key.HashLower("NODEFLAG_GAMEMODE_STORY"), enabled);
        Assert.DoesNotContain(Key.HashLower("NODEFLAG_GAMEMODE_MULTIPLAYER"), enabled);
    }

    [Fact]
    public void AppliesLiteralRowsInOrderUsingTheirOriginalChecksums()
    {
        var script = Script([.. TableStart, .. Row(25, 1), .. Row(12, 0), .. Row(25, 0), .. Row(12, 1),
            .. Row(44, 0), .. Row(12, 1), .. ApplyTable]);
        var result = Ps2WorldzoneStoryDefaults.ReadInitializer(script, TestContext.Current.CancellationToken);
        Assert.NotNull(result);
        Assert.Equal(12u, Assert.Single(result));
    }

    [Fact]
    public void NetworkCapturesDoNotReadOfflineCareerFlagsAndCancellationPropagates()
    {
        var network = new FileSystemAssetSource("z_sm_net.pak.ps2");
        Assert.Null(Ps2WorldzoneStoryDefaults.TryRead(network, TestContext.Current.CancellationToken));
        var canceled = new CancellationToken(canceled: true);
        Assert.Throws<OperationCanceledException>(() => Ps2WorldzoneStoryDefaults.TryRead(network, canceled));
    }

    [Fact]
    public void RequiresAnUnconditionalBooleanTableAndTheEntireApplyingLoop()
    {
        var row = Row(12, 1);
        var file = Script([.. TableStart, .. row, .. ApplyTable]);
        file.Items.Add(file.Items[0]);
        var token = TestContext.Current.CancellationToken;
        Assert.Null(Ps2WorldzoneStoryDefaults.ReadInitializer(file, token));
        Reject([.. TableStart, .. Row(12, 2), .. ApplyTable]);
        Reject([.. TableStart, .. row, 0x06, 0x01, 0x24]); // Table assigned, never applied.
        Reject([0x25, 0x01, .. TableStart, .. row, .. ApplyTable[..^1], 0x28, 0x01, 0x24]); // if .. endif
        Reject([.. TableStart, .. row, .. ApplyTable[..^1], 0x29, 0x01, 0x24]); // Additional return.
        Reject([.. TableStart, .. row, 0xFE, .. ApplyTable]); // General tokenizer skips this unknown byte.
        var changed = (byte[])ApplyTable.Clone();
        changed[28] ^= 1; // Different command in place of ChangeNodeFlag.
        Reject([.. TableStart, .. row, .. changed]);
        Assert.Null(Ps2WorldzoneStoryDefaults.ReadInitializer(
            Script([.. TableStart, .. row, .. ApplyTable], "create_node_flags"), token));

        void Reject(byte[] body) => Assert.Null(Ps2WorldzoneStoryDefaults.ReadInitializer(Script(body), token));
    }

    private static byte[] Row(uint key, int value)
    {
        byte[] bytes = [0x03, 0x16, 0, 0, 0, 0, 0x17, 0, 0, 0, 0, 0x04, 0x01];
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(2), key);
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(7), value);
        return bytes;
    }

    private static QbFile Script(byte[] body, string name = "game_progress_set_initial_story_mode_nodeflags")
    {
        // Resident, uncompressed PS2 script section, padded to the next 4-byte boundary.
        var bytes = new byte[(60 + body.Length + 3) & ~3];
        Convert.FromHexString("1C0802041004080C0C0802041402040C10100C00").CopyTo(bytes, 8);
        Write(4, (uint)bytes.Length);
        Write(28, 0x00070400);
        Write(32, Key.HashLower(name));
        Write(40, 48);
        Write(52, (uint)body.Length);
        Write(56, (uint)body.Length);
        body.CopyTo(bytes, 60);
        return QbFile.Parse(bytes, "chapter_info.qb.ps2");

        void Write(int offset, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);
    }
}
