using System.Text.Json.Nodes;
using NeversoftMultitool.Core.Formats.Trg;

namespace NeversoftMultitool.Tests.Core.Formats.Trg;

public sealed class TrgJsonMetadataTests
{
    [Fact]
    public void ToJson_PreservesBoxedScriptValuesAndOmitsUnusedFields()
    {
        var source = new TrgFile
        {
            FileName = "synthetic.trg", VersionMajor = 2, VersionMinor = 1, NodeCount = 1,
            Nodes =
            [
                new TrgNode
                {
                    Index = 0, TypeId = 6, Type = "SCRIPTPOINT", Offset = 128,
                    Commands =
                    [
                        new TrgCommand
                        {
                            Opcode = 133, Name = "Box",
                            Args = ["voice", (ushort)65535, (short)-32768, 1.25]
                        }
                    ],
                    Script =
                    [
                        new TrgScriptOp { Opcode = "0x20", Name = "Pair", Value = new object[] { (short)-2, (ushort)65535 } },
                        new TrgScriptOp { Opcode = "0x21", Name = "Empty" }
                    ]
                }
            ]
        };
        const string expected = """
            {
              "fileName": "synthetic.trg", "versionMajor": 2, "versionMinor": 1, "nodeCount": 1,
              "nodes": [{
                "index": 0, "typeId": 6, "type": "SCRIPTPOINT", "offset": 128,
                "commands": [{ "opcode": 133, "name": "Box", "args": ["voice", 65535, -32768, 1.25] }],
                "script": [{ "opcode": "0x20", "name": "Pair", "value": [-2, 65535] },
                           { "opcode": "0x21", "name": "Empty" }]
              }]
            }
            """;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(expected), JsonNode.Parse(source.ToJson())));
    }

    [Fact]
    public void ToJson_RejectsNonfiniteBoxedArguments()
    {
        var source = new TrgFile
        {
            NodeCount = 1,
            Nodes = [new TrgNode { Commands = [new TrgCommand { Args = [double.NaN] }] }]
        };
        Assert.Throws<ArgumentException>(() => source.ToJson());
    }
}
