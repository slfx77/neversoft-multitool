// SPDX-License-Identifier: 0BSD
using System.Buffers.Binary;
using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.CLI;
using NeversoftMultitool.Core.Settings;

namespace NeversoftMultitool.Tests.CLI;

/// <summary>Checks retained handheld/mobile captions against unchanged export and failure contracts.</summary>
[Collection(nameof(AudioBatchCommandTests))]
public sealed class HandheldMobileCommandLocalizationTests
{
    /// <summary>Each family retains its construction catalog and restores the caller's catalog after failure.</summary>
    /// <param name="family">A handheld/mobile command family with its ordinary missing-input path.</param>
    [Theory]
    [InlineData("gba")]
    [InlineData("gbc")]
    [InlineData("dhj")]
    [InlineData("infospace")]
    [InlineData("mascot")]
    [InlineData("ngage")]
    [InlineData("p8")]
    [InlineData("pg")]
    [InlineData("thaw")]
    [InlineData("thps4")]
    [InlineData("thug")]
    [InlineData("zodiac")]
    public void MissingInputRetainsCapturedCatalog(string family)
    {
        using var fixture = new FixtureDirectory();
        var missing = Path.Combine(fixture.Path, "[missing]{0}.bin");
        var output = Path.Combine(fixture.Path, "[output]{1}");
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = family switch
            {
                "gba" => GbaImageCommand.Create(),
                "gbc" => GbcLevelsCommand.Create(),
                "dhj" => DhjSceneCommand.Create(),
                "infospace" => InfospaceImageCommand.Create(),
                "mascot" => MascotModelCommand.Create(),
                "ngage" => NgageSceneCommand.Create(),
                "p8" => P8BodyCommand.Create(),
                "pg" => PgBodyCommand.Create(),
                "thaw" => ThawGraphCommand.Create(),
                "thps4" => Thps4J2MeSpriteCommand.Create(),
                "thug" => ThugSpriteCommand.Create(),
                "zodiac" => ZodiacLvcCommand.Create(),
                _ => throw new ArgumentOutOfRangeException(nameof(family))
            };
        }

        var callerCatalog = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        using var caller = CliHelp.Use(callerCatalog);
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, missing, output));
        Assert.Equal(1, exitCode);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Mobile.", text, StringComparison.Ordinal);
        Assert.Same(callerCatalog, CliHelp.Catalog);
        if (family == "thps4")
        {
            // Sprite export retains invalid members in its ordinary partial-failure report.
            Assert.Equal(output, Assert.Single(Directory.EnumerateFileSystemEntries(fixture.Path)));
            var manifestPath = Path.Combine(output, "export.json");
            Assert.Equal(manifestPath, Assert.Single(Directory.EnumerateFileSystemEntries(output)));
            var manifestText = File.ReadAllText(manifestPath);
            using var manifest = JsonDocument.Parse(manifestText);
            var member = Assert.Single(manifest.RootElement.EnumerateArray());
            Assert.Equal("[missing]{0}", member.GetProperty("stem").GetString());
            Assert.Equal("invalid", member.GetProperty("status").GetString());
            Assert.Equal(0, member.GetProperty("sprites").GetInt32());
            Assert.Equal(0, member.GetProperty("animations").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(member.GetProperty("error").GetString()));
            Assert.DoesNotContain("~~~", manifestText, StringComparison.Ordinal);
        }
        else
        {
            Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Path));
        }
    }

    /// <summary>Translated completion output preserves source bytes, decoded bytes, manifest and numeric culture.</summary>
    /// <param name="cultureName">The process numeric culture, independent of the message catalog.</param>
    [Theory]
    [InlineData("en-US")]
    [InlineData("fr-FR")]
    public void ZodiacExportKeepsBytesAndManifestIndependentOfPresentation(string cultureName)
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "[source]{0}.lvc");
        var source = RepeatedLvc(1024, 0xAB);
        File.WriteAllBytes(input, source);
        var previousCulture = CultureInfo.CurrentCulture;
        byte[]? originalManifest = null;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(cultureName);
            foreach (var pseudo in new[] { false, true })
            {
                var output = Path.Combine(fixture.Path, pseudo ? "[pseudo]{1}" : "[english]{1}");
                Command command;
                using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudo)))
                {
                    command = ZodiacLvcCommand.Create();
                }

                using var caller = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US")));
                var exitCode = -1;
                var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, input, output));
                Assert.Equal(0, exitCode);
                Assert.Equal(pseudo, text.Contains("~~~", StringComparison.Ordinal));
                Assert.Contains("Decoded 1 Zodiac LVC resources (" + 1024.ToString("N0", CultureInfo.CurrentCulture)
                    + " bytes) to " + output, text, StringComparison.Ordinal);
                Assert.DoesNotContain("CLI.Mobile.", text, StringComparison.Ordinal);
                Assert.Equal(Enumerable.Repeat((byte)0xAB, 1024),
                    File.ReadAllBytes(Path.Combine(output, "[source]{0}.bin")));
                Assert.Equal(source, File.ReadAllBytes(input));
                var manifest = File.ReadAllBytes(Path.Combine(output, "lvc-manifest.json"));
                if (originalManifest is null) { originalManifest = manifest; }
                else { Assert.Equal(originalManifest, manifest); }
                Assert.DoesNotContain("~~~", System.Text.Encoding.UTF8.GetString(manifest), StringComparison.Ordinal);
            }
        }
        finally { CultureInfo.CurrentCulture = previousCulture; }
    }

    /// <summary>Direct callers keep cancellation ownership and refuse output paths that alias their input.</summary>
    [Fact]
    public void DirectCallsPreserveCancellationAndSourceOwnership()
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "[owned]{0}.bin");
        var source = RepeatedLvc(1024, 0xAB);
        File.WriteAllBytes(input, source);
        using var scope = CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true));
        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = ZodiacLvcCommand.Execute(input, fixture.Path,
            TestContext.Current.CancellationToken));
        Assert.Equal(1, exitCode);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Mobile.", text, StringComparison.Ordinal);
        Assert.Equal(source, File.ReadAllBytes(input));
        Assert.Single(Directory.EnumerateFileSystemEntries(fixture.Path));

        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        var output = Path.Combine(fixture.Path, "cancelled");
        var error = Assert.Throws<OperationCanceledException>(() =>
            ZodiacLvcCommand.Execute(input, output, cancelled.Token));
        Assert.Equal(cancelled.Token, error.CancellationToken);
        // The P8 command's established contract handles cancellation as exit code 1 instead.
        Assert.Equal(1, P8BodyCommand.Execute(input, output, cancelled.Token));
        Assert.False(Directory.Exists(output));
        Assert.Equal(source, File.ReadAllBytes(input));
    }

    /// <summary>The empty-cartridge path still succeeds without producing empty output directories.</summary>
    [Fact]
    public void EmptyGbaCartridgeHasLocalizedStatusWithoutOutput()
    {
        using var fixture = new FixtureDirectory();
        var input = Path.Combine(fixture.Path, "[empty]{0}.gba");
        File.WriteAllBytes(input, new byte[256]);
        var output = Path.Combine(fixture.Path, "output");
        Command command;
        using (CliHelp.Use(ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"), pseudoLocalize: true)))
        {
            command = GbaDhjLevelCommand.Create();
        }

        var exitCode = -1;
        var text = CliConsoleCapture.Run(() => exitCode = Invoke(command, input, output));
        Assert.Equal(0, exitCode);
        Assert.Contains("No Downhill Jam course containers found", text, StringComparison.Ordinal);
        Assert.Contains("~~~", text, StringComparison.Ordinal);
        Assert.DoesNotContain("CLI.Mobile.", text, StringComparison.Ordinal);
        Assert.False(Directory.Exists(output));
        Assert.Equal(new byte[256], File.ReadAllBytes(input));
    }

    private static int Invoke(Command command, string input, string output) =>
        command.Parse([input, "--output", output]).Invoke(
            new InvocationConfiguration { EnableDefaultExceptionHandler = false });

    private static byte[] RepeatedLvc(int count, byte value)
    {
        var data = new byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(data, checked((uint)count << 8) | 0x70u);
        data[4] = 0x80;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(5), checked((ushort)count));
        data[7] = value;
        return data;
    }

    private sealed class FixtureDirectory : IDisposable
    {
        public FixtureDirectory()
        {
            Path = System.IO.Path.Combine(Environment.CurrentDirectory, "TestOutput",
                "handheld-mobile-localization-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }
        public string Path { get; }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }
}
