using System.CommandLine;
using System.CommandLine.Invocation;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.CLI;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks production command output and borrowed lifetimes without launching converters or redirecting Console.</summary>
public sealed class CapabilitiesCommandTests
{
    /// <summary>Verifies actual managed operations and companion requirements while retaining existing descriptors.</summary>
    /// <returns>Completion after the production JSON is parsed and its invariant descriptor is checked.</returns>
    [Fact]
    public async Task CommandReportsActualRegisteredExecutableRequirements()
    {
        using var output = new MemoryStream();
        var parsed = CapabilitiesCommand.Create(output).Parse([]);
        Assert.Empty(parsed.Errors);

        var exitCode = await parsed.InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        output.Position = 0;
        using var report = await JsonDocument.ParseAsync(output,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, report.RootElement.GetProperty("schemaVersion").GetInt32());
        var operations = report.RootElement.GetProperty("operations").EnumerateArray().ToArray();
        Assert.Equal([
                "archive.extract.bon", "archive.extract.compressed-pre", "archive.extract.cut", "archive.extract.ddx",
                "archive.extract.disc", "archive.extract.dtrz", "archive.extract.gba", "archive.extract.gob", "archive.extract.j2me-resource",
                "archive.extract.jamdat", "archive.extract.jar", "archive.extract.n64", "archive.extract.nds",
                "archive.extract.pak", "archive.extract.pkr", "archive.extract.pre", "archive.extract.wad", "archive.extract.zip",
                "archive.extract.zodiac",
                "audio.convert.adx", "audio.convert.dsp", "audio.convert.fsb3", "audio.convert.gax", "audio.convert.hwas", "audio.convert.kat",
                "audio.convert.kvag", "audio.convert.midi", "audio.convert.ota", "audio.convert.pcm", "audio.convert.pss",
                "audio.convert.seq", "audio.convert.smaf", "audio.convert.snd", "audio.convert.strm",
                "audio.convert.swav", "audio.convert.thaw-xma", "audio.convert.vab", "audio.convert.vag", "audio.convert.xa",
                "audio.convert.zodiac-sfx", "audio.copy.wav", "bitmap.convert",
                "model.export.blend", "model.export.both", "model.export.gba-clip.blend",
                "model.export.gba-clip.both", "model.export.gba-clip.glb", "model.export.gba-clips.blend",
                "model.export.gba-clips.both", "model.export.gba-clips.glb", "model.export.glb",
                "script.export", "script.export.batch",
                "texture.extract.batch.parallel", "texture.extract.fnt", "texture.extract.gba-image", "texture.extract.gbc-images",
                "texture.extract.infospace-images", "texture.extract.n64-tex", "texture.extract.nds-texture-bank", "texture.extract.next-gen-tex",
                "texture.extract.ngc-tex", "texture.extract.ps2-tex", "texture.extract.ps3-img", "texture.extract.psx",
                "texture.extract.pvr", "texture.extract.standard-image", "texture.extract.thps4-j2me-sprites", "texture.extract.thps4-pc-dat-img",
                "texture.extract.xbx-family", "texture.extract.xbx-img", "texture.extract.xbx-tex",
                "video.convert.batch"
            ],
            operations.Select(static item => item.GetProperty("id").GetString()).ToArray());
        var audio = operations.Where(static item => item.GetProperty("id").GetString()!
            .StartsWith("audio.", StringComparison.Ordinal)).ToArray();
        foreach (var item in audio)
        {
            Assert.Equal(["audio"], item.GetProperty("mediaKinds").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            Assert.Equal(["windows", "linux", "macos"], item.GetProperty("platforms").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            if (item.GetProperty("id").GetString() == "audio.convert.seq")
            {
                Assert.Equal("Audio.Convert.SEQ", item.GetProperty("displayNameKey").GetString());
                Assert.Equal(["vab-companion"], item.GetProperty("requiredDependencies").EnumerateArray()
                    .Select(static value => value.GetString()).ToArray());
            }
            else if (item.GetProperty("id").GetString() == "audio.convert.midi")
            {
                Assert.Equal("Audio.Convert.MIDI", item.GetProperty("displayNameKey").GetString());
                Assert.Equal(["fluidsynth-native-library", "soundfont-bank"], item.GetProperty("requiredDependencies").EnumerateArray()
                    .Select(static value => value.GetString()).ToArray());
            }
            else if (item.GetProperty("id").GetString() == "audio.convert.fsb3")
            {
                Assert.Equal("Audio.Convert.FSB3", item.GetProperty("displayNameKey").GetString());
                Assert.Equal(["ffmpeg"], item.GetProperty("requiredDependencies").EnumerateArray()
                    .Select(static value => value.GetString()).ToArray());
            }
            else if (item.GetProperty("id").GetString() == "audio.convert.thaw-xma")
            {
                Assert.Equal("Audio.Convert.ThawXma", item.GetProperty("displayNameKey").GetString());
                Assert.Equal(["ffmpeg", "thaw-xma-dat-companion"], item.GetProperty("requiredDependencies").EnumerateArray()
                    .Select(static value => value.GetString()).ToArray());
            }
            else
            {
                Assert.Empty(item.GetProperty("requiredDependencies").EnumerateArray());
            }
        }
        var copy = Assert.Single(audio, static item => item.GetProperty("id").GetString() == "audio.copy.wav");
        Assert.Equal("Audio.Copy.WAV", copy.GetProperty("displayNameKey").GetString());
        var gax = Assert.Single(audio, static item => item.GetProperty("id").GetString() == "audio.convert.gax");
        Assert.Equal("Audio.Convert.GAX", gax.GetProperty("displayNameKey").GetString());
        var scripts = operations.Where(static item => item.GetProperty("id").GetString()!
            .StartsWith("script.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(["script.export", "script.export.batch"], scripts
            .Select(static item => item.GetProperty("id").GetString()).ToArray());
        Assert.Equal(["Script.Export", "Script.ExportBatch"], scripts
            .Select(static item => item.GetProperty("displayNameKey").GetString()).ToArray());
        foreach (var script in scripts)
        {
            Assert.Equal(["script"], script.GetProperty("mediaKinds").EnumerateArray()
                .Select(static item => item.GetString()).ToArray());
            Assert.Equal(["windows", "linux", "macos"], script.GetProperty("platforms").EnumerateArray()
                .Select(static item => item.GetString()).ToArray());
            Assert.Empty(script.GetProperty("requiredDependencies").EnumerateArray());
        }
        var additions = operations.Where(static item => item.GetProperty("id").GetString()!
            .StartsWith("archive.", StringComparison.Ordinal) || item.GetProperty("id").GetString()!
            .StartsWith("texture.", StringComparison.Ordinal) || item.GetProperty("id").GetString() == "bitmap.convert")
            .ToArray();
        Assert.Equal(39, additions.Length);
        foreach (var item in additions)
        {
            var id = item.GetProperty("id").GetString()!;
            Assert.Equal([id.StartsWith("archive.", StringComparison.Ordinal) ? "archive" : "image"],
                item.GetProperty("mediaKinds").EnumerateArray().Select(static value => value.GetString()).ToArray());
            Assert.Equal(["windows", "linux", "macos"], item.GetProperty("platforms").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            string[] dependencies = id switch
            {
                "archive.extract.wad" => ["hed-companion"],
                "archive.extract.gob" => ["gfc-companion"],
                "texture.extract.ps3-img" => ["ps3-vram-companion"],
                "texture.extract.nds-texture-bank" => ["nds-texture-companions"],
                "texture.extract.thps4-j2me-sprites" => ["thps4-j2me-sprite-companions"],
                _ => []
            };
            Assert.Equal(dependencies, item.GetProperty("requiredDependencies").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            if (id == "texture.extract.xbx-family")
            {
                Assert.Equal("Texture.Extract.XbxFamily", item.GetProperty("displayNameKey").GetString());
            }
        }
        var models = operations.Where(static item => item.GetProperty("id").GetString()!
            .StartsWith("model.export.", StringComparison.Ordinal)).ToArray();
        Assert.Equal(9, models.Length);
        foreach (var item in models)
        {
            var id = item.GetProperty("id").GetString()!;
            Assert.Equal(["model"], item.GetProperty("mediaKinds").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            Assert.Equal(["windows", "linux", "macos"], item.GetProperty("platforms").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
            string[] dependencies = id.EndsWith(".glb", StringComparison.Ordinal) ? [] : ["blender"];
            Assert.Equal(dependencies, item.GetProperty("requiredDependencies").EnumerateArray()
                .Select(static value => value.GetString()).ToArray());
        }
        var operation = Assert.Single(operations,
            static item => item.GetProperty("id").GetString() == "video.convert.batch");
        Assert.Equal("video.convert.batch", operation.GetProperty("id").GetString());
        Assert.Equal("Video.Convert", operation.GetProperty("displayNameKey").GetString());
        Assert.Equal(["video"], operation.GetProperty("mediaKinds").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
        Assert.Equal(["windows", "linux", "macos"], operation.GetProperty("platforms").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
        Assert.Equal(["ffmpeg"], operation.GetProperty("requiredDependencies").EnumerateArray()
            .Select(static item => item.GetString()).ToArray());
    }

    /// <summary>Verifies that invoking the production command does not dispose its caller-owned destination.</summary>
    /// <returns>Completion after another write succeeds on the same output.</returns>
    [Fact]
    public async Task CommandLeavesBorrowedOutputOpen()
    {
        using var output = new MemoryStream();
        var exitCode = await CapabilitiesCommand.Create(output).Parse([]).InvokeAsync(new InvocationConfiguration
        {
            EnableDefaultExceptionHandler = false
        }, TestContext.Current.CancellationToken);

        Assert.Equal(0, exitCode);
        Assert.True(output.CanWrite);
        var reportLength = output.Length;
        output.WriteByte(0x20);
        Assert.Equal(reportLength + 1, output.Length);
    }

    /// <summary>Checks that report bytes remain invariant when the current formatting and UI cultures change.</summary>
    /// <returns>Completion after both production reports match and the original cultures are restored.</returns>
    [Fact]
    public async Task CommandOutputIsCultureInvariant()
    {
        var originalCulture = CultureInfo.CurrentCulture;
        var originalUiCulture = CultureInfo.CurrentUICulture;
        using var english = new MemoryStream();
        using var french = new MemoryStream();
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-US");
            var englishExitCode = await CapabilitiesCommand.Create(english).Parse([]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("fr-FR");
            var frenchExitCode = await CapabilitiesCommand.Create(french).Parse([]).InvokeAsync(
                new InvocationConfiguration { EnableDefaultExceptionHandler = false },
                TestContext.Current.CancellationToken);

            Assert.Equal(0, englishExitCode);
            Assert.Equal(0, frenchExitCode);
            Assert.NotEmpty(english.ToArray());
            Assert.Equal(english.ToArray(), french.ToArray());
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    /// <summary>Checks that pre-cancellation propagates the invocation token without writing or closing the output.</summary>
    /// <returns>Completion after the original cancellation and unchanged destination are verified.</returns>
    [Fact]
    public async Task CommandPreCancellationPreservesTokenAndBorrowedOutput()
    {
        using var output = new MemoryStream();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        await cancellation.CancelAsync();
        var parsed = CapabilitiesCommand.Create(output).Parse([]);
        var action = Assert.IsAssignableFrom<AsynchronousCommandLineAction>(parsed.CommandResult.Command.Action);

        var failure = await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            action.InvokeAsync(parsed, cancellation.Token));

        Assert.Equal(cancellation.Token, failure.CancellationToken);
        Assert.Empty(output.ToArray());
        Assert.True(output.CanWrite);
    }
}
