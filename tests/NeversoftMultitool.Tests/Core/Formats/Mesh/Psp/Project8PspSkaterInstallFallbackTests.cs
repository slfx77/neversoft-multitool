// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psp;
using NeversoftMultitool.Tests.Core.Formats.Archives;
using NeversoftMultitool.Tests.Core.Formats.Script;
using Key = NeversoftMultitool.Core.QbKey.QbKey;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psp;

public sealed class Project8PspSkaterInstallFallbackTests(TestPaths paths)
{
    private const string Profile = "scripts/game/skater/skater_profile.qb.psp";
    private const string Menu = "scripts/game/menu/skateshop.qb.psp";
    private const string Zone = "worlds/worldzones/z_mainmenu/z_mainmenu.pak.psp";
    private const string Usrdir = "PSP_GAME/USRDIR/";
    private const uint HawkIcon = 0xF8D64938;
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [CorpusFact]
    public async Task EmptyLooseRosterFallsBackAsAWholeOnlyForTheOwningInstall()
    {
        var data = OriginalData();
        var profile = await File.ReadAllBytesAsync(Path.Combine(data, "pak/qb.pak", Profile), Token);
        var menu = await File.ReadAllBytesAsync(Path.Combine(data, "pak/qb.pak", Menu), Token);
        var zonePath = Path.Combine(data, Zone);
        var portrait = PspProject8ParkPackage.ReadPackage(new FileSystemAssetSource(zonePath), package =>
        {
            var entry = Assert.Single(package.Entries, entry => entry.PakAssetChecksum == HawkIcon);
            using var stream = package.OpenRead(entry, Token);
            var bytes = new byte[checked((int)entry.Size)];
            stream.ReadExactly(bytes);
            return bytes;
        }, Token);
        Assert.NotNull(portrait);
        var scripts = Pak(
            (Profile, PakRetainedArchiveFixture.QbType, Key.HashLower(Profile.Replace('/', '\\')), profile),
            (Menu, PakRetainedArchiveFixture.QbType, Key.HashLower(Menu.Replace('/', '\\')), menu));
        var zone = await File.ReadAllBytesAsync(zonePath, Token);

        using var fixture = new ScriptSourceScannerFixture();
        var loosePackage = await fixture.WriteFileAsync(Usrdir + "datap/pak/qb.pak.psp", scripts, Token);
        var looseData = Path.Combine(fixture.DirectoryPath, "PSP_GAME", "USRDIR", "datap");
        Assert.Equal(looseData, PspProject8SkaterPortraits.FindData(fixture.DirectoryPath));
        // Neither incomplete owner may borrow the other's missing scripts or artwork.
        await WriteDisc(fixture, (Zone, zone));
        Assert.Empty(PspProject8SkaterPortraits.ReadInstall(fixture.DirectoryPath, Token));

        var disc = await WriteDisc(fixture, ("pak/qb.pak.psp", scripts), (Zone, zone));
        Assert.Empty(PspProject8SkaterPortraits.ReadInstall(loosePackage, Token));
        Assert.Empty(PspProject8SkaterPortraits.ReadInstall(looseData, Token));
        var packed = PspProject8SkaterPortraits.ReadInstall(fixture.DirectoryPath, Token);
        Assert.Equal(17, packed.Count);
        var fallback = Assert.Single(packed, actor => actor.Id == "hawk");
        Assert.Equal("Tony Hawk", fallback.Name);
        Assert.Equal(looseData, fallback.DataDirectory);
        Assert.Contains(Path.GetFileName(disc) + "::", fallback.Artwork.DisplayName, StringComparison.Ordinal);
        Assert.Equal(portrait, fallback.Artwork.ReadBytes());

        // A complete loose owner keeps precedence.
        await fixture.WriteFileAsync(Usrdir + "datap/" + Zone, zone, Token);
        var preferred = PspProject8SkaterPortraits.ReadInstall(fixture.DirectoryPath, Token);
        Assert.Equal(17, preferred.Count);
        var preferredHawk = Assert.Single(preferred, actor => actor.Id == "hawk");
        Assert.Equal(looseData, preferredHawk.DataDirectory);
        Assert.DoesNotContain(Path.GetFileName(disc) + "::", preferredHawk.Artwork.DisplayName,
            StringComparison.OrdinalIgnoreCase);
        Assert.Equal(portrait, preferredHawk.Artwork.ReadBytes());
    }

    private string OriginalData()
    {
        Assert.SkipWhen(paths.SampleBuildsDir is null, "Project 8 PSP corpus unavailable.");
        var data = Path.Combine(paths.SampleBuildsDir!,
            paths.ResolveBuildName("Tony Hawk's Project 8 (2006-10-15, PSP - Final)"), "PSP_GAME", "USRDIR", "datap");
        Assert.SkipUnless(File.Exists(Path.Combine(data, "pak/qb.pak", Profile)) &&
            File.Exists(Path.Combine(data, "pak/qb.pak", Menu)) && File.Exists(Path.Combine(data, Zone)),
            "Original Project 8 PSP roster scripts and main-menu zone unavailable.");
        return data;
    }

    private static byte[] Pak(params (string Name, uint Type, uint Key, byte[] Bytes)[] entries)
    {
        var bytes = PakRetainedArchiveFixture.Stored(false, true, entries);
        for (var index = 0; index < entries.Length; index++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(index * 192 + 12), entries[index].Key);
        }
        return bytes;
    }

    private static async Task<string> WriteDisc(ScriptSourceScannerFixture fixture,
        params (string Name, byte[] Bytes)[] entries)
    {
        using var index = new MemoryStream();
        using var data = new MemoryStream();
        using (var writer = new BinaryWriter(index, Encoding.ASCII, true))
        {
            foreach (var entry in entries)
            {
                writer.Write(checked((uint)data.Position));
                writer.Write(checked((uint)entry.Bytes.Length));
                writer.Write(Encoding.ASCII.GetBytes(entry.Name + "\0"));
                writer.Write(new byte[(4 - index.Position % 4) % 4]);
                data.Write(entry.Bytes);
            }
            writer.Write(uint.MaxValue);
        }
        await fixture.WriteFileAsync(Usrdir + "datap.HED", index.ToArray(), Token);
        return await fixture.WriteFileAsync(Usrdir + "datap.WAD", data.ToArray(), Token);
    }
}
