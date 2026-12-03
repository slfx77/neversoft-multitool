// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.RenderWare;
using NeversoftMultitool.Core.Formats.Qb;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.RenderWare;

public sealed class Thps3Ps2ParkPropsTests(TestPaths paths)
{
    private const string Build = "Tony Hawk's Pro Skater 3 (2001-10-25, PS2 - Final)";

    [CorpusFact]
    public void FoundryJoinsStartupBouncyNodesInNodeArrayOrderWithoutAddingScriptedOrBspObjects()
    {
        var token = TestContext.Current.CancellationToken;
        var script = Thps3Ps2ParkRestart.ParseScript(Retail("Foun/Levels/Foun/Foun.qb"), token);
        var dff = Retail("FounBSP/Levels/Foun/Foun.dff");
        var props = Thps3Ps2ParkProps.Read(script, dff, token);
        Assert.Equal(["CoolingVat_Crate_01", "Barrel_01", "Barrel_02", "Barrel_03", "Barrel_04", "Barrel_06"],
            props.Select(prop => prop.Name));
        Assert.All(props, prop =>
        {
            Assert.Equal(Key.HashLower(prop.Name), prop.NameChecksum);
            Assert.Equal(prop.NameChecksum, prop.Clump.FreshPs2Metadata?.CatalogKey);
            Assert.Equal([0, 1], prop.IgnoredLights);
            Assert.Null(Assert.Single(prop.Clump.Atomics).SkinData);
            Assert.NotEmpty(Assert.Single(prop.Clump.Geometries).Triangles);
        });

        // A barrel with its own trigger may override the authored start pose. The unscripted crate still qualifies.
        var hitSound = Key.HashLower("HitSound");
        foreach (var name in script.Tokens.Where(t => t.Type == QbTokenType.Name && t.NameChecksum == hitSound))
        {
            name.NameChecksum = Key.HashLower("TriggerScript");
        }
        Assert.Equal("CoolingVat_Crate_01", Assert.Single(Thps3Ps2ParkProps.Read(script, dff, token)).Name);
    }

    [CorpusFact]
    public void CatalogAdmitsOnlyCompleteDeclaredChildrenWithAUniqueTerminalKey()
    {
        var token = TestContext.Current.CancellationToken;
        var script = Thps3Ps2ParkRestart.ParseScript(Retail("Foun/Levels/Foun/Foun.qb"), token);
        byte[] first;
        using (var stream = Retail("FounBSP/Levels/Foun/Foun.dff").OpenRead(token))
        {
            var header = new byte[12];
            stream.ReadExactly(header);
            var size = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(4)));
            first = new byte[header.Length + size + header.Length];
            header.CopyTo(first, 0);
            stream.ReadExactly(first.AsSpan(header.Length));
        }
        Assert.Equal("Barrel_01", Assert.Single(Read(first)).Name);
        Assert.Empty(Read([.. first, .. first]));
        Assert.Empty(Read(first[..^1]));
        Assert.Empty(Read([0, .. first]));

        var wrongBoundary = (byte[])first.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(wrongBoundary.AsSpan(4), (uint)(wrongBoundary.Length - 12));
        Assert.Empty(Read([.. wrongBoundary, .. first]));

        IReadOnlyList<Thps3Ps2ParkProp> Read(byte[] data) =>
            Thps3Ps2ParkProps.Read(script, new BufferedAssetSource("Foundry fixture", "Foun.dff", data), token);
    }

    private FileSystemAssetSource Retail(string relative)
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "THPS3 PS2 retail assets are unavailable.");
        var path = Path.Combine(paths.SampleBuildsDir!, paths.ResolveBuildName(Build), "SKATE3", "pre", relative);
        Assert.SkipUnless(File.Exists(path), $"The retail member {relative} is unavailable.");
        return new FileSystemAssetSource(path);
    }
}
