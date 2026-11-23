// SPDX-License-Identifier: 0BSD
using System.Globalization;
using System.Text.Json;
using NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

namespace NeversoftMultitool.Tests.CLI;

[Collection(nameof(AudioBatchCommandTests))]
public sealed class MeshDumpCommandTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OriginalDdmDumpsTypedGeometryAndOnlyRetainsBytesWhenRequested(bool native)
    {
        var directory = Directory.CreateTempSubdirectory("nmt-mesh-dump-");
        try
        {
            var source = Path.Combine(directory.FullName, "original bank.ddm");
            var bytes = DdmObservedParserFixtureSource.CreateDdm("triangle");
            File.WriteAllBytes(source, bytes);

            var (code, output, error) = Invoke(native ? ["mesh", "dump", source, "--native"] : ["mesh", "dump", source]);
            Assert.Equal(0, code);
            Assert.Empty(error);
            using var json = JsonDocument.Parse(output);
            Assert.Equal(1, json.RootElement.GetProperty("schemaVersion").GetInt32());
            var document = json.RootElement.GetProperty("document");
            Assert.Equal("original bank", document.GetProperty("name").GetString());
            var mesh = Assert.Single(document.GetProperty("meshes").EnumerateArray());
            Assert.Equal("triangle", mesh.GetProperty("name").GetString());
            var draw = Assert.Single(mesh.GetProperty("primitives").EnumerateArray());
            Assert.Equal(3, draw.GetProperty("vertices").GetArrayLength());
            Assert.Equal(new[] { 0, 1, 2 }, draw.GetProperty("indices").EnumerateArray().Select(i => i.GetInt32()));

            var layout = Assert.Single(document.GetProperty("nativeStates").EnumerateArray());
            Assert.Equal("nmt.ddm.file", layout.GetProperty("kind").GetString());
            using var header = JsonDocument.Parse(layout.GetProperty("payloadJson").GetString()!);
            Assert.Equal(bytes.Length, header.RootElement.GetProperty("declaredDataSize").GetInt32());
            Assert.Equal(native, layout.GetProperty("hasRawContent").GetBoolean());
            Assert.Equal(native ? bytes.Length : 0, layout.GetProperty("rawByteLength").GetInt32());
            var raw = layout.GetProperty("rawContent");
            if (native) Assert.Equal(bytes, raw.GetBytesFromBase64());
            else Assert.Equal(JsonValueKind.Null, raw.ValueKind);
            Assert.Equal([source], Directory.GetFileSystemEntries(directory.FullName));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void UnsupportedPsxRevisionExplainsFailureOnStderrWithoutWritingADocument()
    {
        var directory = Directory.CreateTempSubdirectory("nmt-unsupported-dump-");
        try
        {
            var source = Path.Combine(directory.FullName, "revision six.psx");
            File.WriteAllBytes(source, DdmObservedParserFixtureSource.CreatePsx("triangle", 0, 0, 0));

            var (code, output, error) = Invoke(["mesh", "dump", source]);
            Assert.Equal(1, code);
            Assert.Empty(output);
            Assert.False(string.IsNullOrWhiteSpace(error));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static (int Code, string Output, string Error) Invoke(string[] args)
    {
        Assert.True(Program.IsCliMode(args));
        var previousEncoding = Console.OutputEncoding;
        var previousOutput = Console.Out;
        var previousError = Console.Error;
        using var stdout = new StringWriter(CultureInfo.InvariantCulture);
        using var stderr = new StringWriter(CultureInfo.InvariantCulture);
        try
        {
            Console.SetOut(stdout);
            Console.SetError(stderr);
            var code = -1;
            var decoration = CliConsoleCapture.Run(() => code = Program.Main(args));
            Assert.Empty(decoration);
            return (code, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.OutputEncoding = previousEncoding;
            Console.SetOut(previousOutput);
            Console.SetError(previousError);
        }
    }
}
