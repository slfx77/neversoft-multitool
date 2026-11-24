// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats.Mesh.Psx;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class PsxParkDepthBiasTests(TestPaths paths)
{
    [CorpusTheory]
    [InlineData("Tony Hawk's Pro Skater (1999-8-22, PSX - Final)", "SLUS_008.60", 512, 1000)]
    [InlineData("Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)", "SLUS_010.66", 1024, 128)]
    public void OriginalTerrainUsesStartupGlobalsAndSignedItemOverrides(string build, string executableName,
        int first, int second)
    {
        var executable = paths.FindSampleFile(build, executableName);
        Assert.SkipWhen(executable is null, "The original US PlayStation executable is unavailable.");
        var park = ThpsPsxLevelCatalog.Read(File.ReadAllBytes(executable), executableName)[0];
        var geometry = ThpsPsxLevelInstall.FindLoose(Path.GetDirectoryName(executable)!, park);
        Assert.NotNull(geometry);
        var trigger = Path.Combine(Path.GetDirectoryName(geometry)!, park.TriggerFile);
        var profile = PsxParkDepthBias.Create(park, TrgFile.Parse(trigger));
        Assert.NotNull(profile);
        Check(profile, new PsxMeshObject(), 0x2000, first);
        Check(profile, new PsxMeshObject(), 0x4000, second);
        var file = PsxMeshFile.Parse(geometry);
        Assert.NotNull(file);
        if (executableName == ThpsPsxLevelCatalog.Thps1ExecutableName)
        {
            CheckFace(59, 0, 384);
            CheckFace(81, 0, -128);
            CheckFace(248, 0, 1000);
        }
        else
        {
            CheckFace(6, 1, 512);
            CheckFace(6, 2, 768);
            CheckFace(40, 7, 1024);
            CheckFace(193, 0, -352);
        }

        void CheckFace(int objectIndex, int faceIndex, int expected)
        {
            var item = file.Objects[objectIndex];
            Check(profile, item, file.Meshes[item.MeshIndex].Faces[faceIndex].Flags, expected);
        }
    }

    [Fact]
    public void DistinguishesBothFlagBitsAndUnresolvedRuntimeState()
    {
        var item = new PsxMeshObject { FirstDepthBias = -4, SecondDepthBias = 8, ThirdDepthBias = -6 };
        var firstGame = PsxParkDepthBias.Create(Park(ThpsPsxLevelCatalog.Thps1ExecutableName), null);
        var secondGame = PsxParkDepthBias.Create(Park(ThpsPsxLevelCatalog.Thps2ExecutableName), null);
        Assert.NotNull(firstGame);
        Assert.NotNull(secondGame);
        Check(firstGame, item, 0x6000, -128);
        Check(secondGame, item, 0x6000, -192);
        Check(secondGame, item, 0x4000, 256);
        Check(secondGame, new PsxMeshObject(), 0, 0);
        Assert.False(secondGame.TryGetBias(new PsxMeshObject(), 0x6000, out _));
        Assert.Null(PsxParkDepthBias.Create(Park(null), null));
    }

    [Fact]
    public void RequiresTheSelectedRestartAndAConsistentSignedGlobal()
    {
        var park = Park(ThpsPsxLevelCatalog.Thps2ExecutableName);
        var restart = new TrgNode { TypeId = 8, Name = "Start", Commands = [Command(0xA6, (ushort)0xFFE0)] };
        var trigger = new TrgFile
        {
            FileName = park.TriggerFile,
            Nodes = [new TrgNode { TypeId = 4, Commands = [Command(0x8C, "Start")] }, restart]
        };
        var item = new PsxMeshObject();
        var profile = PsxParkDepthBias.Create(park, trigger);
        Assert.NotNull(profile);
        Check(profile, item, 0x2000, -32);
        Assert.False(profile.TryGetBias(item, 0x4000, out _));
        trigger.Nodes.Add(new TrgNode { TypeId = 6, Commands = [Command(0xA6, (ushort)42)] });
        profile = PsxParkDepthBias.Create(park, trigger);
        Assert.NotNull(profile);
        Assert.False(profile.TryGetBias(item, 0x2000, out _));
        Check(profile, new PsxMeshObject { FirstDepthBias = -4 }, 0x2000, -128);
    }

    [Theory]
    [InlineData(0x94)] // IfPulseCount
    [InlineData(0xCC)] // IfCareerFlag
    [InlineData(0x7FFF)] // unresolved command and argument boundary
    public void AConditionalOrUnrecognizedPrefixCannotInitializeTheFollowingSlot(int opcode)
    {
        var park = Park(ThpsPsxLevelCatalog.Thps1ExecutableName);
        var trigger = new TrgFile
        {
            FileName = park.TriggerFile,
            Nodes =
            [
                new TrgNode { TypeId = 4, Commands = [Command(0x8C, "Start")] },
                new TrgNode
                {
                    TypeId = 8, Name = "Start",
                    Commands = [Command(0xA6, (ushort)24), Command(opcode, (ushort)1),
                        Command(0xA9, (ushort)32), new TrgCommand { Opcode = 0x95 }]
                }
            ]
        };
        var profile = PsxParkDepthBias.Create(park, trigger);
        Assert.NotNull(profile);
        Check(profile, new PsxMeshObject(), 0x2000, 24);
        Assert.False(profile.TryGetBias(new PsxMeshObject(), 0x4000, out _));
        Check(profile, new PsxMeshObject { SecondDepthBias = 2 }, 0x4000, 64);
    }

    private static ThpsPsxLevelCatalog.Entry Park(string? executable) =>
        new(0, "Park", "", "park.psx", "park_t.trg", "park_o.psx", "park_l.psx", "", "")
            { SourceExecutable = executable };

    private static TrgCommand Command(int opcode, object value) => new() { Opcode = opcode, Args = [value] };

    private static void Check(PsxParkDepthBias profile, PsxMeshObject item, ushort flags, int expected)
    {
        Assert.True(profile.TryGetBias(item, flags, out var actual));
        Assert.Equal(expected, actual);
    }
}
