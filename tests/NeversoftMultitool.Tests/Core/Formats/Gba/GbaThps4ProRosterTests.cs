using NeversoftMultitool.Core.Formats.Gba;

namespace NeversoftMultitool.Tests.Core.Formats.Gba;

public sealed class GbaThps4ProRosterTests(TestPaths paths)
{
    [Fact]
    public void OriginalProfilesSelectTheirOwnOutfitDeckAndVisibleGroups()
    {
        var path = paths.FindSampleFile("Tony Hawk's Pro Skater 4 (2002-10-23, GBA - Final)",
            "Tony Hawk's Pro Skater 4 (USA, Europe).gba");
        Assert.SkipWhen(path == null, "THPS4 GBA ROM sample not available");
        var rom = File.ReadAllBytes(path);
        var profiles = GbaThps4ProRoster.Read(rom);

        Assert.Equal(18, profiles.Count);
        Assert.Equal("Roger", profiles[^1].Name);
        Assert.All(profiles, profile =>
        {
            Assert.Equal(0x0C5028 + profile.Index * 0x44, profile.RecordOffset);
            Assert.Equal(0x0C198C, profile.ModelDirectoryOffset);
            Assert.Equal(profile.Index * 2, profile.OutfitIndex);
            Assert.Equal(profile.Index * 10, profile.DeckIndex);
            Assert.Equal(profile.Index == 14 ? 2 : -1, profile.AlternatePart);
            Assert.Equal(profile, GbaThps4ProRoster.TryResolve(rom, rom.AsSpan(profile.RecordOffset, 0x44)));
        });

        var rider = GbaThps4RiderModel.TryLocate(rom)!.Models[0];
        var faces = GbaThps4RiderModel.ReadFaces(rider);
        var tony = profiles[0];
        var rune = profiles[4];
        var elissa = profiles[12];
        Assert.Equal(("Tony Hawk", (byte)0xC5, 212), (tony.Name, tony.FaceGroupMask, faces.Count(tony.DrawsFace)));
        Assert.Equal(("Rune Glifberg", (byte)0xCB, 220), (rune.Name, rune.FaceGroupMask, faces.Count(rune.DrawsFace)));
        Assert.Equal(("Elissa Steamer", (byte)0xD3, 217),
            (elissa.Name, elissa.FaceGroupMask, faces.Count(elissa.DrawsFace)));
        Assert.Equal(("Mindy", (byte)0xD5, 2), (profiles[14].Name, profiles[14].FaceGroupMask, profiles[14].AlternatePart));

        var customProfile = rom.AsSpan(profiles[^1].RecordOffset + 0x44, 0x44);
        Assert.Null(GbaThps4ProRoster.TryResolve(rom, customProfile));
        rom.AsSpan(tony.RecordOffset, 0x44).CopyTo(rom.AsSpan(rune.RecordOffset));
        Assert.Null(GbaThps4ProRoster.TryResolve(rom, rom.AsSpan(tony.RecordOffset, 0x44)));
    }

    [Fact]
    public void UnrelatedOrTruncatedCartridgesDoNotAcquireProfiles()
    {
        Assert.Empty(GbaThps4ProRoster.Read([]));
        var header = new byte[0xC0];
        "BTOE"u8.CopyTo(header.AsSpan(0xAC));
        Assert.Empty(GbaThps4ProRoster.Read(header));
        "AT6E"u8.CopyTo(header.AsSpan(0xAC));
        Assert.Empty(GbaThps4ProRoster.Read(header));
        Assert.Null(GbaThps4ProRoster.TryResolve(header, new byte[0x30]));
    }
}
