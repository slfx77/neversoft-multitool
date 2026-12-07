// SPDX-License-Identifier: 0BSD

using System.IO.Compression;
using System.Numerics;
using System.Text.Json;
using NeversoftMultitool.Core.Formats.Mesh.Conversion;
using NeversoftMultitool.Tests.Core.Rendering;

namespace NeversoftMultitool.Tests.Core.Formats.Mesh.Conversion;

/// <summary>
///     Checks that a v6 channel's display-domain interpolation reaches every reader of the portable keys: the GLB
///     scene extras and the viewer that draws them, and the Blender package. Spider-Man PC lerps a pulse's key bytes
///     before its gamma table (SpideyPC.exe 0x00476790), so a reader lerps the display colours the linear keys were
///     made from. A PS1 channel keeps the linear lerp.
/// </summary>
public sealed class PsxV6ColourPulseInterpolationTests
{
    private static readonly Vector4 Red = new(1f, 0f, 0f, 1f);
    private static readonly Vector4 Blue = new(0f, 0f, 1f, 1f);

    private static readonly ModelColourPulseChannel Ps1Channel = new([Red, Blue], [Red, Blue], [3, 3], 0, 1);

    private static readonly ModelColourPulseChannel V6Channel =
        Ps1Channel with { PortableDisplayInterpolation = true };

    /// <summary>Red to blue over three frames, one frame in: the key bytes lerp to (170, 0, 85).</summary>
    private const string ViewerHarness = """
        import assert from 'node:assert/strict';
        import fs from 'node:fs';
        const html = fs.readFileSync(process.argv[2], 'utf8');
        const group = process.argv[4];
        let checks = 0;
        function source(name) {
          const start = html.indexOf('function ' + name + '(');
          assert.ok(start >= 0, 'function ' + name + ' was not found');
          let depth = 0;
          for (let index = html.indexOf('{', start); index < html.length; index++) {
            if (html[index] === '{') {
              depth++;
            } else if (html[index] === '}' && --depth === 0) {
              return html.slice(start, index + 1);
            }
          }
          throw new Error('function ' + name + ' is not closed');
        }
        const names = ['psxColourPulseSample', 'psxPulseToDisplay', 'psxPulseToLinear', 'psxPortableKey'];
        const viewer = new Function('PSX_PULSE_WEIGHT_ONE',
          names.map(source).join('\n') + '\nreturn { ' + names.join(', ') + ' };')(4096);
        function near(actual, expected) {
          for (let c = 0; c < 4; c++) {
            assert.ok(Math.abs(actual[c] - expected[c]) < 1e-6, `${actual} is not ${expected}`);
          }
          checks++;
        }
        const linear = value => value <= 0.04045 ? value / 12.92 : Math.pow((value + 0.055) / 1.055, 2.4);
        const channel = {
          keys: [[1, 0, 0, 1], [0, 0, 1, 1]],
          portableKeys: [[1, 0, 0, 1], [0, 0, 1, 1]],
          intervals: [3, 3],
          keyIndex: 0,
          accumulator: 1
        };
        const sample = viewer.psxColourPulseSample(channel, 0);
        if (group === 'display') {
          near(viewer.psxPortableKey(channel.portableKeys, sample, true, [0, 0, 0, 0]),
            [linear(170 / 255), 0, linear(85 / 255), 1]);
          const dim = [[200, 160, 120], [190, 170, 110]].map(key => [...key.map(byte => linear(byte / 255)), 1]);
          near(viewer.psxPortableKey(dim, sample, true, [0, 0, 0, 0]),
            [linear(590 / 3 / 255), linear(490 / 3 / 255), linear(350 / 3 / 255), 1]);
        } else {
          // The engine's integer weight IR0 = floor(4096 / 3) = 1365, applied to the linear keys as before.
          near(viewer.psxPortableKey(channel.portableKeys, sample, false, [0, 0, 0, 0]),
            [1 - 1365 / 4096, 0, 1365 / 4096, 1]);
        }
        console.log(JSON.stringify({ group, checks }));
        """;

    /// <summary>The GLB scene extras say which channel is lerped in the display domain.</summary>
    [Fact]
    public void GlbSceneExtras_MarkOnlyTheV6Channel()
    {
        var (glb, _) = new GltfModelExporter().BuildGlbBytes(Document());
        Assert.NotNull(glb);
        using var json = ReadGlbJson(glb);
        var channels = json.RootElement.GetProperty("scenes")[0].GetProperty("extras")
            .GetProperty("neversoftColourPulseChannels");

        Assert.Equal(2, channels.GetArrayLength());
        Assert.False(channels[0].GetProperty("portableDisplayInterpolation").GetBoolean());
        Assert.True(channels[1].GetProperty("portableDisplayInterpolation").GetBoolean());
    }

    /// <summary>The Blender package says the same, independently of the GLB.</summary>
    [Fact]
    public void BlendPackage_MarksOnlyTheV6Channel()
    {
        using var payload = new MemoryStream();
        BlendPackageWriter.Write(Document(), payload, "pulses.blend");
        payload.Position = 0;
        using var archive = new ZipArchive(payload, ZipArchiveMode.Read);
        using var stream = archive.GetEntry("manifest.json")!.Open();
        using var manifest = JsonDocument.Parse(stream);
        var channels = manifest.RootElement.GetProperty("ColourPulseChannels");

        Assert.Equal(2, channels.GetArrayLength());
        Assert.False(channels[0].GetProperty("PortableDisplayInterpolation").GetBoolean());
        Assert.True(channels[1].GetProperty("PortableDisplayInterpolation").GetBoolean());
    }

    /// <summary>The in-memory evaluator every C# consumer shares gives the byte lerp for v6 only.</summary>
    [Fact]
    public void InterpolatePortable_LerpsV6KeysAsDisplayColours()
    {
        var expected = PsxGeometryHelpers.DisplayRgbToLinear(new Vector4(170f / 255f, 0f, 85f / 255f, 1f));

        Assert.True(Vector4.Distance(expected, V6Channel.InterpolatePortable(0, 1, 1f / 3f)) < 2e-6f);
        Assert.Equal(Vector4.Lerp(Red, Blue, 1f / 3f), Ps1Channel.InterpolatePortable(0, 1, 1f / 3f));
    }

    /// <summary>The viewer's own functions, run in Node: v6 keys are lerped as display colours, PS1 keys as before.</summary>
    [Theory]
    [InlineData("display")]
    [InlineData("linear")]
    public Task Viewer_LerpsOnlyV6PortableKeysInTheDisplayDomain(string group) =>
        ViewerNodeHarness.RunAsync(ViewerHarness, "mesh-viewer.html", group);

    /// <summary>The viewer reads the GLB field when it draws COLOR_0.</summary>
    [Fact]
    public void Viewer_PassesTheGlbFieldToThePortableLerp()
    {
        var viewer = File.ReadAllText(
            Path.Combine(ViewerNodeHarness.FindRoot(), "src", "NeversoftMultitool", "Assets", "mesh-viewer.html"));

        Assert.Contains(
            "psxPortableKey(channel.portableKeys, sample, channel.portableDisplayInterpolation === true, portable)",
            viewer,
            StringComparison.Ordinal);
    }

    /// <summary>One triangle whose corners use both channels, so both writers keep both.</summary>
    private static ModelDocument Document()
    {
        var document = new ModelDocument { Name = "pulses", SourceKind = ModelSourceKind.Psx };
        document.Materials.Add(new RenderMaterial { Name = "pulse", BaseColor = Vector4.One });
        Vector3[] positions = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        int[] codes = [1, 2, 1];
        var vertices = new ModelVertex[positions.Length];
        for (var index = 0; index < vertices.Length; index++)
        {
            vertices[index] = new ModelVertex(positions[index], Vector3.UnitZ, Vector4.One, Vector2.Zero)
            {
                ColourPulseChannel = codes[index]
            };
        }

        var mesh = new ModelMesh { Name = "triangle" };
        mesh.Primitives.Add(new ModelPrimitive
        {
            Name = "triangle",
            MaterialIndex = 0,
            Vertices = vertices,
            Indices = [0, 1, 2]
        });
        document.Meshes.Add(mesh);
        document.Nodes.Add(new ModelNode { Name = "triangle", MeshIndex = 0 });
        document.NativeMetadata.Add(new PsxColourPulseTableMetadata([Ps1Channel, V6Channel]));
        return document;
    }

    private static JsonDocument ReadGlbJson(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes, false);
        using var reader = new BinaryReader(stream);
        Assert.Equal(0x46546C67u, reader.ReadUInt32());
        Assert.Equal(2u, reader.ReadUInt32());
        Assert.Equal(checked((uint)bytes.Length), reader.ReadUInt32());
        var count = reader.ReadUInt32();
        Assert.Equal(0x4E4F534Au, reader.ReadUInt32());
        return JsonDocument.Parse(reader.ReadBytes(checked((int)count)));
    }
}
