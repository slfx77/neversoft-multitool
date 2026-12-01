// SPDX-License-Identifier: 0BSD
using System.Text;
using NeversoftMultitool.Core.Formats;
using NeversoftMultitool.Core.Formats.Mesh.Psx;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Psx;

public sealed class PsxSpiderManCharacterBioTests(TestPaths paths)
{
    private const string SpiderMan = "Spider-Man (2000-9-1, PSX - Final)";
    private const string EnterElectro = "Spider-Man 2 - Enter Electro (2001-8-15, PSX - Final)";
    private const string EnterElectroRev1 = "Spider-Man 2 - Enter Electro (2001-9-28, PSX - Rev1)";
    private const string Format = "\u0002\0\0\0";
    private const string Character = "\u0001spidey\0" + Format + "Name:\0" + Format + "Spider-Man\0";
    private const string Costume = "\u0001spider-man\0" + Format + "Costume bio\0";

    [Theory]
    [InlineData(SpiderMan, 27, "docock", "Doctor Octopus")]
    [InlineData(EnterElectro, 20, "selectro", "Hyper-Electro")]
    [InlineData(EnterElectroRev1, 20, "electro", "Electro")]
    public void RetailFilePreservesCharacterIdentityAndSeparatesOutfitBios(
        string build, int count, string modelId, string title)
    {
        var path = paths.FindSampleFile(build, PsxSpiderManCharacterBio.FileName);
        Assert.SkipWhen(path is null, $"Character bio not available for {build}.");
        var entries = PsxSpiderManCharacterBio.Read(new FileSystemAssetSource(path!),
            TestContext.Current.CancellationToken);
        Assert.Equal(count, entries.Count);
        Assert.Equal(new PsxSpiderManCharacterBio.Entry("spidey", "Spider-Man"), entries[0]);
        Assert.Contains(new PsxSpiderManCharacterBio.Entry(modelId, title), entries);
        Assert.DoesNotContain(entries, static entry => entry.Id is "spider-man" or "phoenix");
    }

    [CorpusTheory]
    [InlineData(SpiderMan, "docock", "Doctor Octopus", 46)]
    [InlineData(EnterElectro, "selectro", "Hyper-Electro", 24)]
    [InlineData(EnterElectroRev1, "electro", "Electro", 25)]
    public void ModelBindingKeepsItsLooseOrPackedOwner(string build, string id, string name, int joints)
    {
        var bio = paths.FindSampleFile(build, PsxSpiderManCharacterBio.FileName);
        Assert.SkipWhen(bio is null, $"Character bio not available for {build}.");
        var install = Directory.GetParent(Path.GetDirectoryName(bio!)!)!.FullName;
        var token = TestContext.Current.CancellationToken;
        var loose = PsxSpiderManCharacterModels.ReadLoose(install, token);
        var model = Assert.Single(loose, item => item.Identity.Id == id);
        Assert.Equal(name, model.Identity.Name);
        Assert.Equal(id + ".psx", model.Source.EntryName, ignoreCase: true);

        var discPath = FileSystemAssetSource.FindRelativeFile(install, PsxSpiderManCharacterModels.DiscName);
        Assert.SkipWhen(discPath is null, $"Original CD.WAD not available for {build}.");
        var archive = ArchiveAssetBackend.TryOpen(discPath!);
        Assert.NotNull(archive);
        using (archive.FileSystem)
        {
            var packed = PsxSpiderManCharacterModels.ReadArchive(archive, token);
            // Both Enter Electro discs have two physically distinct Dazzler mesh entries.
            var uniqueLoose = build == SpiderMan ? loose : loose.Where(item => item.Identity.Id != "daazeve").ToArray();
            Assert.Equal(uniqueLoose.Select(item => item.Identity), packed.Select(item => item.Identity));
            var counterpart = Assert.Single(packed, item => item.Identity.Id == id);
            var source = Assert.IsType<ArchiveAssetSource>(counterpart.Source);
            Assert.Same(archive, source.Backend);
            Assert.Equal(model.Identity, counterpart.Identity);
            var bytes = source.ReadBytes();
            Assert.Equal(model.Source.ReadBytes(), bytes);
            var parsed = PsxMeshFile.Parse(bytes);
            Assert.NotNull(parsed);
            Assert.True(parsed.IsSuperModel && parsed.HasHierarchy);
            Assert.Equal(joints, parsed.Objects.Count);
        }
    }

    [Fact]
    public void StackedStylesAndModelLikeOutfitLabelsDoNotChangeCharacterRows()
    {
        var content = Character + "\u0002\0\u0001\x7F" + Format + "Bio:\0" + "A text line\0" +
                      Costume + "\u0001phoenix\0" + Format + "ID:\0" + Format + "Phoenix\0";
        var entries = Parse(Encode(content));
        Assert.Equal(new PsxSpiderManCharacterBio.Entry("spidey", "Spider-Man"), Assert.Single(entries));
    }

    [Fact]
    public void RejectsDuplicateModelIdsEvenWithDifferentCase()
    {
        var duplicate = "\u0001SPIDEY\0" + Format + "ID:\0" + Format + "Duplicate\0";
        Assert.Throws<InvalidDataException>(() => Parse(Encode(Character + duplicate + Costume)));
    }

    [Fact]
    public void RejectsUnlabeledCharactersAndTrailingData()
    {
        var unlabeled = "\u0001electro\0" + Format + "Electro\0";
        Assert.Throws<InvalidDataException>(() => Parse(Encode(Character + unlabeled + Costume)));
        byte[] trailing = [.. Encode(Character + Costume), 0];
        Assert.Throws<InvalidDataException>(() => Parse(trailing));
    }

    private static byte[] Encode(string content) => [.. Encoding.ASCII.GetBytes(content), 0xFF];

    private static IReadOnlyList<PsxSpiderManCharacterBio.Entry> Parse(byte[] content) =>
        PsxSpiderManCharacterBio.Parse(content, TestContext.Current.CancellationToken);
}
