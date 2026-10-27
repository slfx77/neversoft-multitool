// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Settings;
using Spectre.Console;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks retained console catalogs at conversion, validation and asynchronous publication boundaries.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class ConsoleCommandLocalizationTests
{
    /// <summary>Every console asset family retains its construction catalog without interpreting source names as markup.</summary>
    /// <param name="family">The command whose ordinary missing-source path is invoked.</param>
    [Theory]
    [InlineData("chk-rename")]
    [InlineData("cas")]
    [InlineData("wgt")]
    [InlineData("col")]
    [InlineData("ngccol")]
    [InlineData("ddm")]
    [InlineData("fnt")]
    [InlineData("psx")]
    [InlineData("psxmesh")]
    [InlineData("ps2geom")]
    [InlineData("ps2scene")]
    [InlineData("xbxscene")]
    [InlineData("rwbsp")]
    [InlineData("rwdff")]
    [InlineData("ska")]
    [InlineData("thps2x-anim")]
    [InlineData("psxanim-export")]
    [InlineData("n64tex")]
    [InlineData("nds-mesh")]
    [InlineData("nds-texture")]
    [InlineData("ngctex")]
    [InlineData("ps2tex")]
    [InlineData("pvr")]
    [InlineData("rle")]
    [InlineData("xbxtex")]
    [InlineData("glb-render")]
    [InlineData("glb-gif")]
    public void MissingInputUsesCapturedCatalogAndLeavesDestinationUntouched(string family)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[missing]{0}");
        var output = Path.Combine(temp.Path, "output");
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = Create(family);
        }
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        using var scope = CliHelp.Use(english);
        string[] args = family == "chk-rename" ? [input] : [input, "--output", output];
        var parsed = command.Parse(args);
        Assert.Empty(parsed.Errors);
        var exit = -1;
        var text = CliConsoleCapture.Run(() => exit = parsed.Invoke(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false }));
        Assert.Equal(1, exit);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Console.", text, StringComparison.Ordinal);
        if (family is not ("pvr" or "ska"))
        {
            Assert.Contains(input, text, StringComparison.Ordinal);
        }
        Assert.Same(english, CliHelp.Catalog);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
    }

    /// <summary>A complete bitmap batch retains partial success, image bytes and the caller's numeric culture.</summary>
    /// <param name="cultureName">The caller's numeric culture, independent of the message catalog.</param>
    /// <param name="partial">Whether one malformed source accompanies the successfully decoded image.</param>
    [Theory]
    [InlineData("en-US", false)]
    [InlineData("en-US", true)]
    [InlineData("fr-FR", false)]
    [InlineData("fr-FR", true)]
    public void BitmapBatchPreservesFilesFailuresAndNumericCulture(string cultureName, bool partial)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "input");
        Directory.CreateDirectory(input);
        var sourcePath = Path.Combine(input, "[good]{0}.tga");
        var original = OnePixelTga();
        File.WriteAllBytes(sourcePath, original);
        if (partial) { File.WriteAllBytes(Path.Combine(input, "[bad]{0}.rle"), "NOPE"u8.ToArray()); }
        var previous = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            byte[]? englishImage = null;
            foreach (var pseudo in new[] { false, true })
            {
                Command command;
                using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo)))
                {
                    command = RleCommand.Create();
                }
                using var caller = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US")));
                var output = Path.Combine(temp.Path, pseudo ? "pseudo" : "english");
                var parsed = command.Parse([input, "-o", output, "-v"]);
                Assert.Empty(parsed.Errors);
                var exit = -1;
                var text = CliConsoleCapture.Run(() => exit = parsed.Invoke(
                    new InvocationConfiguration { EnableDefaultExceptionHandler = false }));
                Assert.Equal(partial ? 1 : 0, exit);
                Assert.Equal(pseudo, text.Contains("~~~", StringComparison.Ordinal));
                Assert.Contains(partial ? "Converted 1/2 files" : "Converted 1/1 files", text, StringComparison.Ordinal);
                Assert.Contains("[good]{0}.tga: 1x1", text, StringComparison.Ordinal);
                Assert.Matches(@"in \d+" + Regex.Escape(CultureInfo.CurrentCulture.NumberFormat.NumberDecimalSeparator)
                    + @"\d{2}s", text);
                Assert.DoesNotContain("CLI.Console.", text, StringComparison.Ordinal);
                var image = File.ReadAllBytes(Assert.Single(Directory.EnumerateFiles(output)));
                if (pseudo) { Assert.Equal(englishImage, image); }
                else { englishImage = image; }
                Assert.Equal(original, File.ReadAllBytes(sourcePath));
                if (partial)
                {
                    Assert.Contains("[bad]{0}.rle", text, StringComparison.Ordinal);
                    Assert.Equal("NOPE"u8.ToArray(), File.ReadAllBytes(Path.Combine(input, "[bad]{0}.rle")));
                }
            }
        }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    /// <summary>Native publication keeps the captured catalog across suspension and restores the invoking host afterward.</summary>
    /// <param name="failAfterPublication">Whether the original renderer fails after reporting one output.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativePublicationRetainsCatalogAcrossRealAwait(bool failAfterPublication)
    {
        using var temp = new TempDirectory();
        var input = Path.Combine(temp.Path, "[original]{0}.psx");
        var published = Path.Combine(temp.Path, "[rendered]{0}.png");
        File.WriteAllBytes(input, []);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        var captured = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true);
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Command command;
        using (CliHelp.Use(captured))
        {
            command = MeshRenderCommand.Create(async (options, publish, token) =>
            {
                entered.SetResult();
                await resume.Task.WaitAsync(token);
                Assert.Same(captured, CliHelp.Catalog);
                Assert.Equal(input, options.Input);
                publish(published);
                if (failAfterPublication) { throw new IOException("Original [failure] {0}."); }
            }, output);
        }
        using var caller = CliHelp.Use(english);
        var parsed = command.Parse([input]);
        Assert.Empty(parsed.Errors);
        var invocation = parsed.InvokeAsync(new InvocationConfiguration { EnableDefaultExceptionHandler = false },
            TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(invocation.IsCompleted);
        Assert.Same(english, CliHelp.Catalog);
        resume.SetResult();
        Assert.Equal(failAfterPublication ? 1 : 0, await invocation);
        Assert.Same(english, CliHelp.Catalog);
        var text = output.ToString();
        Assert.Contains("Rendered: " + published, text, StringComparison.Ordinal);
        Assert.Contains(failAfterPublication
            ? "Native mesh render failed after 1 completed PNG image(s): Original [failure] {0}."
            : "Done: 1 PNG image(s) rendered.", text, StringComparison.Ordinal);
        Assert.All(text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries),
            line => Assert.Contains("~~~", line, StringComparison.Ordinal));
        Assert.DoesNotContain("CLI.Console.", text, StringComparison.Ordinal);
        Assert.Empty(File.ReadAllBytes(input));
        Assert.Equal(input, Assert.Single(Directory.EnumerateFiles(temp.Path)));
    }

    /// <summary>Direct calls still use the invoking catalog and retain cancellation-before-output behavior.</summary>
    [Fact]
    public void DirectInvocationPreservesCancellationAndCatalog()
    {
        using var temp = new TempDirectory();
        var captured = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true);
        using var scope = CliHelp.Use(captured);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var text = CliConsoleCapture.Run(() => Assert.ThrowsAny<OperationCanceledException>(() =>
            RleCommand.Execute(temp.Path, Path.Combine(temp.Path, "output"), 0, true, cancellation.Token)));
        Assert.Empty(text);
        Assert.Same(captured, CliHelp.Catalog);
        Assert.Empty(Directory.EnumerateFileSystemEntries(temp.Path));
        text = CliConsoleCapture.Run(() => Assert.Equal(0,
            RleCommand.Execute(temp.Path, Path.Combine(temp.Path, "output"), 0, true)));
        Assert.Contains("No supported bitmap files", text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
    }

    /// <summary>The combined authored message batch has valid format fields and valid authored Spectre markup.</summary>
    /// <param name="prefix">The integrated resource family; plain-text resources are not interpreted as markup.</param>
    [Theory]
    [InlineData("CLI.Console.")]
    [InlineData("CLI.Mobile.")]
    [InlineData("CLI.Inspection.")]
    public void IntegratedResourcesFormatAndRenderInEnglishAndPseudo(string prefix)
    {
        using var stream = typeof(ExploreStrings).Assembly.GetManifestResourceStream("NeversoftMultitool.Explore.en-US.json");
        Assert.NotNull(stream);
        using var document = JsonDocument.Parse(stream);
        var resources = document.RootElement.EnumerateObject()
            .Where(entry => entry.Name.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(resources);
        foreach (var pseudo in new[] { false, true })
        {
            var catalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo);
            foreach (var entry in resources)
            {
                var template = entry.Value.GetString()!;
                var format = CompositeFormat.Parse(template);
                var arguments = Enumerable.Repeat<object?>(42, format.MinimumArgumentCount).ToArray();
                foreach (Match field in Regex.Matches(template, @"(?<!\{)\{(?<index>\d+)(?:,\s*-?\d+)?:[Rr]\}(?!\})"))
                {
                    arguments[int.Parse(field.Groups["index"].Value, CultureInfo.InvariantCulture)] = 42d;
                }
                var text = CliHelp.Format(catalog, entry.Name, arguments);
                Assert.DoesNotContain(entry.Name, text, StringComparison.Ordinal);
                Assert.Equal(pseudo, text.Contains("~~~", StringComparison.Ordinal));
                // These are explicit presentation tags. A plain-text path or diagnostic containing brackets is data.
                if (Regex.IsMatch(template, @"\[(?:red|green|yellow|blue|grey|gray|dim|cyan|bold)(?: (?:red|green|yellow|blue|grey|gray|dim|cyan|bold))*\]"))
                {
                    var rendered = CliConsoleCapture.Run(() =>
                        AnsiConsole.MarkupLine(CliHelp.Markup(catalog, entry.Name, arguments)));
                    Assert.NotEmpty(rendered);
                }
            }
        }
    }

    private static Command Create(string family) => family switch
    {
        "chk-rename" => ChkRenameCommand.Create(), "cas" => CasCommand.Create(), "wgt" => WgtCommand.Create(),
        "col" => ColCommand.Create(), "ngccol" => NgcColCommand.Create(), "ddm" => DdmCommand.Create(),
        "fnt" => FntCommand.Create(), "psx" => PsxCommand.Create(), "psxmesh" => PsxMeshCommand.Create(),
        "ps2geom" => Ps2GeomCommand.Create(), "ps2scene" => Ps2SceneCommand.Create(),
        "xbxscene" => XbxSceneCommand.Create(), "rwbsp" => RwBspCommand.Create(), "rwdff" => RwDffCommand.Create(),
        "ska" => SkaCommand.Create(), "thps2x-anim" => Thps2XFrontendAnimCommand.Create(),
        "psxanim-export" => PsxAnimExportCommand.Create(), "n64tex" => N64TexCommand.Create(),
        "nds-mesh" => NdsMeshCommand.Create(), "nds-texture" => NdsTextureCommand.Create(),
        "ngctex" => NgcTexCommand.Create(), "ps2tex" => Ps2TexCommand.Create(), "pvr" => PvrCommand.Create(),
        "rle" => RleCommand.Create(), "xbxtex" => XbxTexCommand.Create(),
        "glb-render" => GlbRenderCommand.Create(), "glb-gif" => GlbGifCommand.Create(),
        _ => throw new ArgumentOutOfRangeException(nameof(family))
    };

    private static byte[] OnePixelTga()
    {
        var data = new byte[21];
        data[2] = 2;
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), 1);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), 1);
        data[16] = 24;
        data[17] = 0x20;
        data[18] = 0x33;
        data[19] = 0x22;
        data[20] = 0x11;
        return data;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(Directory.GetCurrentDirectory(), "TestOutput", $"nmt-console-locale-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, true);
    }
}
