// SPDX-License-Identifier: 0BSD
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     A level file its trigger loads with command 0x80 is an environment region, so its pulses and wibbles run in every
///     build; banks, items and models are not, and keep their name rules.
/// </summary>
public sealed class PsxEnvironmentSpoolTests(TestPaths paths)
{
    private const string Apocalypse = "Apocalypse (1998-10-13, PSX - Final)";
    private const string Thps1Final = "Tony Hawk's Pro Skater (1999-8-22, PSX - Final)";
    private const string Thps2Final = "Tony Hawk's Pro Skater 2 (2000-9-19, PSX - Final)";
    private const string SpiderManFinal = "Spider-Man (2000-9-1, PSX - Final)";

    [CorpusFact]
    public void LevelGeometryIsAnEnvironmentAndItsBanksAreNot()
    {
        AssertSpool(Thps2Final, "skhan.psx", true);
        AssertSpool(Thps2Final, "skhan_o.psx", false);
        AssertSpool(Thps2Final, "items.psx", false);
        AssertSpool(Thps1Final, "skdown_2.psx", true);
        AssertSpool(Apocalypse, "city_1.psx", true);
        AssertSpool(Apocalypse, "city_2.psx", true);
        AssertSpool(SpiderManFinal, "l1a1_g.psx", true);
        AssertSpool(SpiderManFinal, "l1a1_o.psx", false);
    }

    [CorpusFact]
    public void ABareStemLevelNoLongerStopsAtItsRegion()
    {
        var path = paths.FindSampleFile(Thps2Final, "skhan.psx");
        Assert.SkipWhen(path is null, "THPS2 skhan.psx is not available");
        var document = new MeshModelParser().Parse(new MeshImportRequest
        {
            Source = new FileSystemAssetSource(path),
            FileName = "skhan.psx",
            OutputStem = "skhan",
            SourceKind = ModelSourceKind.Psx,
            IncludeLevelObjects = true
        });
        var native = (PsxNativeSource)document.NativeSource!;

        Assert.True(native.SpooledAsEnvironment);
        PsxPacketSurfaceAdmission.TryRead(document, native, out _, out var reason, TestContext.Current.CancellationToken);
        Assert.NotEqual(NeversoftStrings.Format("Psx.SurfaceEffects.RegionNotRead", "skhan"), reason);
    }

    private void AssertSpool(string build, string fileName, bool expected)
    {
        var path = paths.FindSampleFile(build, fileName);
        Assert.SkipWhen(path is null, $"{build} {fileName} is not available");
        Assert.True(expected == PsxEnvironmentSpool.IsSpooledAsEnvironment(new FileSystemAssetSource(path), fileName, null),
            $"{build} {fileName}: expected spooled as environment = {expected}");
    }
}
