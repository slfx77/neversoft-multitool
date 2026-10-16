using System.Globalization;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Script;
using NeversoftMultitool.Core.Formats.Trg;
using NeversoftMultitool.Core.Settings;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Localization;

namespace NeversoftMultitool.Tests.Core.Formats.Script;

/// <summary>Verifies detail preservation and exact source-qualified script navigation without GUI dependencies.</summary>
public sealed class ScriptDocumentAdapterTests
{
    private static readonly IStringCatalog English = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
    private static readonly string[] ExpectedSectionNames = ["Position", "Angles", "Commands (2)", "Script (2 ops)"];
    private static readonly string[] ExpectedCommands = ["Set(\"lamp\", 7, 1.25)", "End"];
    private static readonly string[] ExpectedOperations = ["0x01  Move  2, -3.5, raw", "0xFF  End"];
    private static readonly string[] ExpectedUnknownNames = ["#-1", "#2", "#3", "#4"];
    private static readonly string[] ExpectedLinks = ["#42", "#99 (missing)", "#7 (ambiguous: 2 matches)", "#42"];
    private static readonly string[] ExpectedTrgSummary = ["2.1", "3", "POINT: 2\nLIGHT: 1"];
    private static readonly string[] ExpectedQbSummary = ["QB (compiled script)", "1", "1", "3", "1"];
    private static readonly string[] ExpectedQbItemFields = ["Script", "Name {raw}", "0x00001234"];

    /// <summary>Preserves every optional field shown by the former TRG detail presenter.</summary>
    [Fact]
    public void TrgNode_PreservesPropertiesSectionsAndRawHex()
    {
        var node = new TrgNode
        {
            Index = 7, Type = "LIGHT", Offset = 0xA0, Name = "Lamp {east}", Checksum = 0x1234,
            SubType = 12, SubTypeName = "POINT", PickupType = 3, PickupTypeName = "BONUS",
            CameraMode = 8, CameraModeName = "TRACK", CameraRadius = 99,
            TerrainType = 4, TerrainTypeName = "WOOD",
            Position = new TrgPosition { X = 1.25, Y = -2.5, Z = 3 },
            Angles = new TrgAngles { X = 90, Y = -45.5, Z = 0 },
            LightParams = new TrgLightParams
            {
                Color1R = 1, Color1G = 2, Color1B = 3, Color2R = 4, Color2G = 5, Color2B = 6,
                Range = 77, InnerAngle = 20, OuterAngle = 40, Falloff = 9
            },
            Commands =
            [
                new TrgCommand { Name = "Set", Args = ["lamp", 7, 1.25f] },
                new TrgCommand { Name = "End" }
            ],
            Script =
            [
                new TrgScriptOp { Opcode = "0x01", Name = "Move", Value = new object[] { 2, -3.5, "raw" } },
                new TrgScriptOp { Opcode = "0xFF", Name = "End" }
            ],
            RawHex = "0123456789ABCDEF0123456789ABCDEFabcd"
        };
        var adapter = Trg(node);
        var document = adapter.CreateItemDocument(0, TestContext.Current.CancellationToken);
        Assert.Equal("LIGHT", Resolve(document.Title));
        Assert.Equal("Node #7  |  Offset 0xA0", Resolve(document.Caption!));
        Assert.Equal(new[]
        {
            ("Name", "Lamp {east}"), ("Checksum", "0x00001234"), ("Sub-Type", "POINT (12)"),
            ("Pickup", "BONUS (3)"), ("Camera Mode", "TRACK (8)"), ("Camera Radius", "99"),
            ("Terrain", "WOOD (4)"), ("Color 1", "RGB(1, 2, 3)"), ("Color 2", "RGB(4, 5, 6)"),
            ("Range", "77"), ("Cone", "20° / 40°"), ("Falloff", "9")
        }, document.Properties.Select(property => (Resolve(property.Name), Resolve(property.Value))).ToArray());
        Assert.Equal(ExpectedSectionNames,
            document.Sections.Select(section => Resolve(section.Title)).ToArray());
        Assert.Equal("X: 1.25  Y: -2.50  Z: 3.00", Resolve(document.Sections[0].Lines[0]));
        Assert.Equal("X: 90.00°  Y: -45.50°  Z: 0.00°", Resolve(document.Sections[1].Lines[0]));
        Assert.Equal(ExpectedCommands,
            document.Sections[2].Properties.Select(property => Resolve(property.Value)).ToArray());
        Assert.Equal(ExpectedOperations,
            document.Sections[3].Properties.Select(property => Resolve(property.Value)).ToArray());
        Assert.Equal("0123456789ABCDEF0123456789ABCDEF" + Environment.NewLine + "abcd",
            Resolve(document.Text!));
        Assert.Equal("Raw Hex", Resolve(Assert.Single(document.Facts).Value));
    }

    /// <summary>Retains unknown numeric fallbacks and omits absent optional sections.</summary>
    [Fact]
    public void TrgNode_AbsentFieldsAndUnknownNamesRemainExplicit()
    {
        var document = Trg(new TrgNode { SubType = -1, PickupType = 2, CameraMode = 3, TerrainType = 4 })
            .CreateItemDocument(0, TestContext.Current.CancellationToken);
        Assert.Equal(ExpectedUnknownNames, document.Properties.Select(row => Resolve(row.Value)).ToArray());
        Assert.Empty(document.Sections);
        Assert.Empty(document.Links);
    }

    /// <summary>Links use original node IDs and make missing and multiply defined IDs nonnavigable.</summary>
    [Fact]
    public void TrgLinks_ResolveUniqueOriginalIndicesAndExposeMissingOrAmbiguousReferences()
    {
        var adapter = Trg(new TrgNode { Index = 8, Links = [42, 99, 7, 42] },
            new TrgNode { Index = 7 }, new TrgNode { Index = 42 }, new TrgNode { Index = 7 });
        var links = adapter.CreateItemDocument(0, TestContext.Current.CancellationToken).Links;
        Assert.Equal(ExpectedLinks,
            links.Select(link => Resolve(link.Label)).ToArray());
        Assert.True(adapter.TryGetItemIndex(links[0].Target!, out var index));
        Assert.Equal(2, index);
        Assert.Null(links[1].Target);
        Assert.Null(links[2].Target);
        Assert.Equal(links[0].Target, links[3].Target);
        Assert.Equal(adapter.CreateItemDocument(2, TestContext.Current.CancellationToken).Target, links[0].Target);
    }

    /// <summary>Equal paths and repeated node IDs cannot navigate across archive occurrences or generations.</summary>
    [Fact]
    public void Navigation_RejectsOtherOccurrenceGenerationAndRebinding()
    {
        var source = new object();
        var reference = new AssetReference("archive", "same.trg", "entry:0");
        var file = new TrgFile { Nodes = [new TrgNode { Index = 7 }, new TrgNode { Index = 7 }] };
        var adapter = new ScriptDocumentAdapter(source, 4, reference, file, TestContext.Current.CancellationToken);
        var target = adapter.CreateItemDocument(1, TestContext.Current.CancellationToken).Target!;
        Assert.Same(source, adapter.Domain.SourceIdentity);
        Assert.Same(reference, adapter.Reference);
        Assert.Same(reference, adapter.Domain.CatalogIdentity);
        Assert.Equal(4, adapter.Domain.SourceGeneration);
        Assert.Equal(2, adapter.ItemCount);
        Assert.NotEqual(adapter.CreateItemDocument(0, TestContext.Current.CancellationToken).Target, target);
        var otherAdapters = new[]
        {
            new ScriptDocumentAdapter(source, 5, reference, file, TestContext.Current.CancellationToken),
            new ScriptDocumentAdapter(source, 4, new AssetReference("archive", "same.trg", "entry:1"), file, TestContext.Current.CancellationToken),
            new ScriptDocumentAdapter(source, 4, reference, file, TestContext.Current.CancellationToken)
        };
        foreach (var other in otherAdapters)
        {
            Assert.False(other.TryGetItemIndex(target, out var index));
            Assert.Equal(-1, index);
        }
    }

    /// <summary>TRG file summaries preserve original version, ordered top-eight type distribution and leaf caption.</summary>
    [Fact]
    public void TrgFile_SummaryRetainsTopTypesAndOriginalCaption()
    {
        var file = new TrgFile
        {
            FileName = "original.trg.n64", VersionMajor = 2, VersionMinor = 1, NodeCount = 3,
            Nodes = [new TrgNode { Type = "POINT" }, new TrgNode { Type = "LIGHT" }, new TrgNode { Type = "POINT" }]
        };
        var adapter = new ScriptDocumentAdapter(new object(), 1, new AssetReference("source", "file.trg"), file, TestContext.Current.CancellationToken);
        var document = adapter.CreateFileDocument(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(document.Target);
        Assert.Equal("TRG FILE", Resolve(document.Title));
        Assert.Equal("original.trg.n64", Resolve(document.Caption!));
        Assert.Equal(ExpectedTrgSummary, document.Properties.Select(row => Resolve(row.Value)).ToArray());
        Assert.Equal("other.trg", Resolve(adapter.CreateFileDocument("other.trg", TestContext.Current.CancellationToken).Caption!));
    }

    /// <summary>Preserves declared header counts while making fewer parsed occurrences visible separately.</summary>
    [Fact]
    public void TrgFile_DeclaredAndParsedNodeCountsRemainDistinct()
    {
        var file = new TrgFile
        {
            NodeCount = 5,
            Nodes = [new TrgNode { Index = 0, Type = "POINT" }, new TrgNode { Index = 4, Type = "LIGHT" }]
        };
        var adapter = new ScriptDocumentAdapter(new object(), 1, new AssetReference("source", "sparse.trg"), file, TestContext.Current.CancellationToken);
        var document = adapter.CreateFileDocument(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("5", Resolve(document.Properties.Single(row => Resolve(row.Name) == "Nodes").Value));
        Assert.Equal("2", Resolve(document.Properties.Single(row => Resolve(row.Name) == "Parsed Nodes").Value));
        Assert.Equal(2, adapter.ItemCount);
        Assert.Equal(1, adapter.CreateItemDocument(1, TestContext.Current.CancellationToken).Target!.OccurrenceIndex);
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.CreateItemDocument(2, TestContext.Current.CancellationToken));
    }

    /// <summary>QB file and item documents retain decompiler whitespace, escapes, names and field counts exactly.</summary>
    [Fact]
    public void QbDocuments_PreserveDecompilerOutputAndOriginalFields()
    {
        var file = QbFixture();
        var adapter = new ScriptDocumentAdapter(new object(), 2, new AssetReference("source", "menu.qb"), file, TestContext.Current.CancellationToken);
        var summary = adapter.CreateFileDocument(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("QB FILE", Resolve(summary.Title));
        Assert.Equal("menu.qb.ps2", Resolve(summary.Caption!));
        Assert.Equal(ExpectedQbSummary,
            summary.Properties.Select(row => Resolve(row.Value)).ToArray());
        Assert.Equal("Decompiled Source", Resolve(Assert.Single(summary.Facts).Value));
        Assert.Equal(QbDecompiler.Decompile(file), Resolve(summary.Text!));
        var first = adapter.CreateItemDocument(0, TestContext.Current.CancellationToken);
        var second = adapter.CreateItemDocument(1, TestContext.Current.CancellationToken);
        Assert.Equal("SCRIPT", Resolve(first.Title));
        Assert.Equal("GLOBAL", Resolve(second.Title));
        Assert.Equal("Item #0  |  Name {raw}", Resolve(first.Caption!));
        Assert.Equal(ExpectedQbItemFields,
            first.Properties.Select(row => Resolve(row.Value)).ToArray());
        Assert.Equal("#\"0x00001234\"", Resolve(second.Properties[1].Value));
        Assert.NotEqual(first.Target, second.Target);
        Assert.Equal(QbDecompiler.DecompileItem(file, file.Items[0]), Resolve(first.Text!));
        Assert.Equal(QbDecompiler.DecompileItem(file, file.Items[1]), Resolve(second.Text!));
    }

    /// <summary>Changing display language transforms labels while retaining source code, data and target identity.</summary>
    [Fact]
    public void LanguageChange_PreservesSourceTextValuesAndNavigation()
    {
        var adapter = new ScriptDocumentAdapter(new object(), 3, new AssetReference("source", "menu.qb"), QbFixture(), TestContext.Current.CancellationToken);
        var document = adapter.CreateItemDocument(0, TestContext.Current.CancellationToken);
        var english = ExploreStrings.Create(CultureInfo.GetCultureInfo("en-US"));
        var pseudo = ExploreStrings.Create(CultureInfo.GetCultureInfo("fr-FR"), true);
        var property = document.Properties[0];
        Assert.NotEqual(property.Name.Resolve(english), property.Name.Resolve(pseudo));
        Assert.Equal(property.Value.Resolve(english), property.Value.Resolve(pseudo));
        Assert.Equal(document.Properties[1].Value.Resolve(english), document.Properties[1].Value.Resolve(pseudo));
        Assert.Equal(document.Text!.Resolve(english), document.Text.Resolve(pseudo));
        Assert.True(adapter.TryGetItemIndex(document.Target!, out var index));
        Assert.Equal(0, index);
    }

    /// <summary>Projecting under a non-English process culture keeps TRG numeric script syntax invariant.</summary>
    [Fact]
    public void TrgFormatting_DoesNotDependOnCurrentCulture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
            var document = Trg(new TrgNode
            {
                Position = new TrgPosition { X = 1.5 },
                Commands = [new TrgCommand { Name = "Set", Args = [1.5f] }],
                Script = [new TrgScriptOp { Opcode = "1", Name = "Number", Value = 2.5f }]
            }).CreateItemDocument(0, TestContext.Current.CancellationToken);
            Assert.Equal("X: 1.50  Y: 0.00  Z: 0.00", Resolve(document.Sections[0].Lines[0]));
            Assert.Equal("Set(1.5)", Resolve(document.Sections[1].Properties[0].Value));
            Assert.Equal("1  Number  2.5", Resolve(document.Sections[2].Lines[0]));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    /// <summary>Already published documents retain their copied values after a caller retires mutable parse data.</summary>
    [Fact]
    public void Document_RetainsCopiedValuesAfterParserDataChanges()
    {
        var node = new TrgNode { Name = "original", Links = [1], Commands = [new TrgCommand { Name = "original" }] };
        var adapter = Trg(node, new TrgNode { Index = 1 });
        var document = adapter.CreateItemDocument(0, TestContext.Current.CancellationToken);
        node.Name = "replaced";
        node.Links.Clear();
        node.Commands.Clear();
        Assert.Equal("original", Resolve(document.Properties[0].Value));
        Assert.Equal("original", Resolve(document.Sections[0].Lines[0]));
        Assert.Single(document.Links);
    }

    /// <summary>Invalid ordinals fail and canceled work cannot publish either a file or item document.</summary>
    [Fact]
    public void InvalidOrCanceledProjection_FailsExplicitly()
    {
        var adapter = Trg(new TrgNode());
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.CreateItemDocument(-1, TestContext.Current.CancellationToken));
        Assert.Throws<ArgumentOutOfRangeException>(() => adapter.CreateItemDocument(1, TestContext.Current.CancellationToken));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => adapter.CreateItemDocument(0, canceled.Token));
        Assert.Throws<OperationCanceledException>(() => adapter.CreateFileDocument(cancellationToken: canceled.Token));
        Assert.Throws<OperationCanceledException>(() => new ScriptDocumentAdapter(new object(), 0,
            new AssetReference("source", "file.qb"), QbFixture(), canceled.Token));
        Assert.Throws<OperationCanceledException>(() => new ScriptDocumentAdapter(new object(), 0,
            new AssetReference("source", "file.trg"), new TrgFile(), canceled.Token));
    }

    /// <summary>Excessive reference lists fail the shared row contract instead of silently truncating links.</summary>
    [Fact]
    public void ExcessiveRows_AreRejectedWithoutTruncation()
    {
        var node = new TrgNode { Links = Enumerable.Repeat(0, StructuredDocument.MaximumRows + 1).ToList() };
        Assert.Throws<ArgumentOutOfRangeException>(() => Trg(node).CreateItemDocument(0, TestContext.Current.CancellationToken));
    }

    /// <summary>Exposes already parsed arguments and tuple components in original order without changing collapsed source summaries.</summary>
    [Fact]
    public void TrgChildren_KeepDuplicateNamesIndependentAndCopyParsedValues()
    {
        var arguments = new List<object> { "raw {text}", 7, -1.25f };
        object[] tuple = [2, -3.5, "opaque"];
        var node = new TrgNode
        {
            Commands = [new TrgCommand { Name = "Set", Args = arguments }, new TrgCommand { Name = "Set", Args = [9] }],
            Script = [new TrgScriptOp { Opcode = "0x01", Name = "Move", Value = tuple }]
        };
        var document = Trg(node).CreateItemDocument(0, TestContext.Current.CancellationToken);
        arguments.Clear();
        tuple[0] = 99;
        node.Commands.Clear();
        var first = document.Sections[0].Properties[0];
        Assert.Equal("Set(\"raw {text}\", 7, -1.25)", Resolve(first.Value));
        Assert.Equal("[0]", Resolve(first.Name));
        Assert.Equal("raw {text}", Resolve(first.Children[0].Value));
        Assert.Equal("7", Resolve(first.Children[1].Value));
        Assert.Equal("-1.25", Resolve(first.Children[2].Value));
        Assert.Equal("[1]", Resolve(document.Sections[0].Properties[1].Name));
        Assert.Equal("9", Resolve(Assert.Single(document.Sections[0].Properties[1].Children).Value));
        Assert.Equal("2", Resolve(document.Sections[1].Properties[0].Children[0].Value));
        var tree = new DocumentPropertyTree();
        tree.SetDocument(document);
        Assert.True(tree.SetExpanded("sections.0.0", true));
        Assert.False(tree.IsExpanded("sections.0.1"));
    }

    /// <summary>A formerly readable large argument summary remains complete when added descendants exceed the shared row limit.</summary>
    [Fact]
    public void TrgHierarchyLimitFallsBackToCompleteOriginalSummary()
    {
        var arguments = Enumerable.Repeat<object>(7, StructuredDocument.MaximumRows).ToList();
        var command = new TrgCommand { Name = "Many", Args = arguments };
        var document = Trg(new TrgNode { Commands = [command] }).CreateItemDocument(0, TestContext.Current.CancellationToken);
        var line = Resolve(Assert.Single(Assert.Single(document.Sections).Lines));
        Assert.Equal("Many(" + string.Join(", ", arguments) + ")", line);
        Assert.Empty(document.Sections[0].Properties);
        Assert.NotNull(document.Note);
    }

    /// <summary>Null and scalar operations remain leaves and no hierarchy is invented for QB token ranges.</summary>
    [Fact]
    public void TrgChildren_OmitsUnavailableStructureAndKeepsQbText()
    {
        var node = new TrgNode
        {
            Commands = [new TrgCommand { Name = "End" }],
            Script = [new TrgScriptOp { Name = "Number", Opcode = "1", Value = 2.5f }]
        };
        var document = Trg(node).CreateItemDocument(0, TestContext.Current.CancellationToken);
        Assert.Equal("End", Resolve(Assert.Single(document.Sections[0].Lines)));
        Assert.Equal("1  Number  2.5", Resolve(Assert.Single(document.Sections[1].Lines)));
        Assert.Empty(document.Sections[0].Properties);
        Assert.Empty(document.Sections[1].Properties);
        var qb = new ScriptDocumentAdapter(new object(), 1, new AssetReference("source", "original.qb"), QbFixture(), TestContext.Current.CancellationToken)
            .CreateFileDocument(cancellationToken: TestContext.Current.CancellationToken);
        var tree = new DocumentPropertyTree();
        tree.SetDocument(qb);
        Assert.False(tree.HasHierarchy);
        Assert.NotNull(qb.Text);
    }

    /// <summary>Creates a source-qualified adapter for a bounded synthetic trigger file.</summary>
    /// <param name="nodes">Original ordered occurrences, including intentional duplicate identities.</param>
    /// <returns>A binding independent of filesystem and GUI state.</returns>
    private static ScriptDocumentAdapter Trg(params TrgNode[] nodes) => new(new object(), 1,
        new AssetReference("source", "script.trg"), new TrgFile { NodeCount = nodes.Length, Nodes = nodes.ToList() }, TestContext.Current.CancellationToken);

    /// <summary>Builds two duplicate-checksum items with source punctuation and invariant numeric token text.</summary>
    /// <returns>A small parsed QB suitable for exact full-file and item decompilation checks.</returns>
    private static QbFile QbFixture() => new()
    {
        FileName = "menu.qb.ps2",
        Tokens =
        [
            new QbToken { Type = QbTokenType.LocalString, StringValue = "{raw}\\'quote" },
            new QbToken { Type = QbTokenType.EndOfLine },
            new QbToken { Type = QbTokenType.Float, FloatValue = 1.25f }
        ],
        LocalNames = new Dictionary<uint, string> { [0x1234] = "Name {raw}" },
        Items =
        [
            new QbItem { Kind = QbItemKind.Script, NameChecksum = 0x1234, Name = "Name {raw}", StartTokenIndex = 0, EndTokenIndex = 2 },
            new QbItem { Kind = QbItemKind.Global, NameChecksum = 0x1234, StartTokenIndex = 2, EndTokenIndex = 3 }
        ]
    };

    /// <summary>Resolves one display expression through the production English application catalog.</summary>
    /// <param name="text">The raw or localizable document expression.</param>
    /// <returns>The English presentation without modifying process culture.</returns>
    private static string Resolve(DocumentText text) => text.Resolve(English);
}
