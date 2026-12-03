using System.Globalization;
using NeversoftMultitool.Core.Formats.Gbc;
using NeversoftMultitool.Core.Formats.Qb;
using NeversoftMultitool.Core.Formats.Trg;
using Slfx77.Multitool.Core.Assets;
using Slfx77.Multitool.Core.Documents;
using Slfx77.Multitool.Core.Inspection;

namespace NeversoftMultitool.Core.Formats.Script;

/// <summary>Projects parsed scripts into shared native document presentation.</summary>
/// <remarks>
/// The caller retains the source lease and parsed file. This adapter snapshots occurrence order,
/// owns no readers, and must be replaced when the parsed file changes. Returned documents copy
/// display values, so a language change does not reparse scripts or alter their source text.
/// </remarks>
public sealed class ScriptDocumentAdapter
{
    private readonly TrgFile? _trg;
    private readonly QbFile? _qb;
    private readonly GbcThps1SpriteProgramCatalog? _gbcThps1;
    private readonly GbcThps2FrameProgramCatalog? _gbcThps2;
    private readonly TrgNode[] _nodes = [];
    private readonly QbItem[] _items = [];
    private readonly Dictionary<int, List<int>> _nodeOccurrences = [];

    /// <summary>Captures the original TRG node order and source-qualified occurrence mapping.</summary>
    /// <param name="sourceIdentity">The caller's retained source snapshot or equivalent lifetime marker.</param>
    /// <param name="sourceGeneration">The source generation used to reject obsolete navigation.</param>
    /// <param name="reference">The exact loose or archived entry, including any occurrence token.</param>
    /// <param name="file">The parsed TRG, which the caller must not mutate while bound.</param>
    /// <param name="cancellationToken">Cancels construction before publishing a partial mapping.</param>
    /// <exception cref="ArgumentNullException">A required identity, reference, or file is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The source generation is negative.</exception>
    /// <exception cref="OperationCanceledException">Construction is canceled.</exception>
    public ScriptDocumentAdapter(object sourceIdentity, long sourceGeneration, AssetReference reference,
        TrgFile file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        _trg = file;
        _nodes = file.Nodes.ToArray();
        Reference = reference;
        Domain = new InspectionDomain(sourceIdentity, sourceGeneration, reference, this, new object(), _nodes.Length);
        for (var index = 0; index < _nodes.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!_nodeOccurrences.TryGetValue(_nodes[index].Index, out var occurrences))
            {
                occurrences = [];
                _nodeOccurrences.Add(_nodes[index].Index, occurrences);
            }
            occurrences.Add(index);
        }
    }

    /// <summary>Captures the original QB item order without conflating duplicate names or checksums.</summary>
    /// <param name="sourceIdentity">The caller's retained source snapshot or equivalent lifetime marker.</param>
    /// <param name="sourceGeneration">The source generation used to reject obsolete navigation.</param>
    /// <param name="reference">The exact loose or archived entry, including any occurrence token.</param>
    /// <param name="file">The parsed QB, which the caller must not mutate while bound.</param>
    /// <param name="cancellationToken">Cancels construction before publishing a partial mapping.</param>
    /// <exception cref="ArgumentNullException">A required identity, reference, or file is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The source generation is negative.</exception>
    /// <exception cref="OperationCanceledException">Construction is canceled.</exception>
    public ScriptDocumentAdapter(object sourceIdentity, long sourceGeneration, AssetReference reference,
        QbFile file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        _qb = file;
        _items = file.Items.ToArray();
        Reference = reference;
        Domain = new InspectionDomain(sourceIdentity, sourceGeneration, reference, this, new object(), _items.Length);
        cancellationToken.ThrowIfCancellationRequested();
    }

    internal ScriptDocumentAdapter(object sourceIdentity, long sourceGeneration, AssetReference reference,
        GbcThps1SpriteProgramCatalog catalog, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        _gbcThps1 = catalog;
        Reference = reference;
        Domain = new InspectionDomain(sourceIdentity, sourceGeneration, reference, this, new object(), catalog.Programs.Count);
    }

    internal ScriptDocumentAdapter(object sourceIdentity, long sourceGeneration, AssetReference reference,
        GbcThps2FrameProgramCatalog catalog, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(sourceIdentity);
        ArgumentOutOfRangeException.ThrowIfNegative(sourceGeneration);
        cancellationToken.ThrowIfCancellationRequested();
        _gbcThps2 = catalog;
        Reference = reference;
        Domain = new InspectionDomain(sourceIdentity, sourceGeneration, reference, this, new object(), catalog.Programs.Count);
    }

    /// <summary>Gets the exact source and occurrence mapping used by this binding.</summary>
    public InspectionDomain Domain { get; }

    /// <summary>Gets the original entry identity, including its archive occurrence.</summary>
    public AssetReference Reference { get; }

    /// <summary>Gets the number of nodes or items in the captured occurrence order.</summary>
    public int ItemCount => Domain.TargetCount;

    /// <summary>Builds the file summary, retaining QB's complete existing decompiled output.</summary>
    /// <param name="fileName">Optional original leaf caption; null uses the parser's file name.</param>
    /// <param name="cancellationToken">Cancels projection, including before and after QB decompilation.</param>
    /// <returns>An immutable file document with no selected node.</returns>
    /// <exception cref="OperationCanceledException">Projection is canceled.</exception>
    public StructuredDocument CreateFileDocument(string? fileName = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_gbcThps1 is not null)
        {
            return new StructuredDocument(Domain, Label("GbcObjectPrograms"),
                caption: fileName is null ? null : DocumentText.Raw(fileName),
                properties:
                [
                    Property("Selectors", Invariant(_gbcThps1.Programs.Count)),
                    Property("GbcCommands", Invariant(_gbcThps1.Commands.Count))
                ]);
        }
        if (_gbcThps2 is not null)
        {
            return new StructuredDocument(Domain, Label("GbcFramePrograms"),
                caption: fileName is null ? null : DocumentText.Raw(fileName),
                properties:
                [
                    Property("Selectors", Invariant(_gbcThps2.Programs.Count)),
                    Property("GbcRecords", Invariant(_gbcThps2.Programs.Sum(program => program.Records.Count)))
                ]);
        }
        if (_trg is not null)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var type in _nodes.Select(node => node.Type))
            {
                cancellationToken.ThrowIfCancellationRequested();
                counts[type] = counts.GetValueOrDefault(type) + 1;
            }

            var types = string.Join("\n", counts.OrderByDescending(pair => pair.Value).Take(8)
                .Select(pair => string.Create(CultureInfo.InvariantCulture, $"{pair.Key}: {pair.Value}")));
            List<DocumentProperty> properties =
            [
                Property("Version", string.Create(CultureInfo.InvariantCulture,
                    $"{_trg.VersionMajor}.{_trg.VersionMinor}")),
                Property("Nodes", Invariant(_trg.NodeCount))
            ];
            if (_trg.NodeCount != _nodes.Length)
            {
                properties.Add(Property("ParsedNodes", Invariant(_nodes.Length)));
            }

            properties.Add(Property("Types", types));
            return new StructuredDocument(Domain, Label("TrgFile"),
                caption: DocumentText.Raw(fileName ?? _trg.FileName),
                properties: properties);
        }

        var qb = _qb!;
        var text = QbDecompiler.Decompile(qb);
        cancellationToken.ThrowIfCancellationRequested();
        return new StructuredDocument(Domain, Label("QbFile"),
            caption: DocumentText.Raw(fileName ?? qb.FileName),
            properties:
            [
                new DocumentProperty(Label("Format"), Label("QbFormat")),
                Property("Scripts", Invariant(qb.ScriptCount)), Property("Globals", Invariant(qb.GlobalCount)),
                Property("Tokens", Invariant(qb.Tokens.Count)), Property("LocalNames", Invariant(qb.LocalNames.Count))
            ], facts: [new DocumentProperty(Label("TextContent"), Label("DecompiledSource"))],
            text: DocumentText.Raw(text));
    }

    /// <summary>Projects one original node or item, preserving all existing detailed presentation fields.</summary>
    /// <param name="occurrenceIndex">The original zero-based node or item ordinal, independent of its name.</param>
    /// <param name="cancellationToken">Cancels projection before publication.</param>
    /// <returns>A document whose target and references belong to this exact binding.</returns>
    /// <exception cref="ArgumentOutOfRangeException">The occurrence is outside this binding.</exception>
    /// <exception cref="OperationCanceledException">Projection is canceled.</exception>
    public StructuredDocument CreateItemDocument(int occurrenceIndex, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var target = new InspectionTarget(Domain, occurrenceIndex);
        if (_gbcThps1 is not null)
        {
            using var listing = new StringWriter(CultureInfo.InvariantCulture);
            GbcThps1ProgramListing.Write(listing, _gbcThps1, occurrenceIndex, cancellationToken);
            return new StructuredDocument(Domain, Label("GbcObjectProgram", occurrenceIndex),
                target: target, text: DocumentText.Raw(listing.ToString()));
        }
        if (_gbcThps2 is not null)
        {
            using var listing = new StringWriter(CultureInfo.InvariantCulture);
            GbcThps2FrameProgramListing.Write(listing, _gbcThps2, occurrenceIndex, cancellationToken);
            return new StructuredDocument(Domain, Label("GbcFrameProgram", occurrenceIndex),
                target: target, text: DocumentText.Raw(listing.ToString()));
        }
        return _trg is not null
            ? CreateTrgNode(_nodes[occurrenceIndex], target, cancellationToken)
            : CreateQbItem(_items[occurrenceIndex], target, cancellationToken);
    }

    /// <summary>Resolves navigation only for this exact source generation and parsed-entry binding.</summary>
    /// <param name="target">The proposed navigation target.</param>
    /// <param name="occurrenceIndex">The original node or item ordinal, or minus one when rejected.</param>
    /// <returns>True only when the target belongs to this adapter's retained domain.</returns>
    public bool TryGetItemIndex(InspectionTarget target, out int occurrenceIndex)
    {
        if (target is not null && ReferenceEquals(target.Domain, Domain))
        {
            occurrenceIndex = target.OccurrenceIndex;
            return true;
        }

        occurrenceIndex = -1;
        return false;
    }

    /// <summary>Copies a TRG node's optional properties, script lines, hex and exact outgoing links.</summary>
    /// <param name="node">The parsed original occurrence.</param>
    /// <param name="target">Its source-qualified target.</param>
    /// <param name="cancellationToken">Cancels command, operation and link projection.</param>
    /// <returns>The immutable native detail document.</returns>
    private StructuredDocument CreateTrgNode(TrgNode node, InspectionTarget target, CancellationToken cancellationToken)
    {
        var properties = CreateTrgProperties(node);
        var rawHex = node.RawHex is null ? null : ScriptDocumentFormatting.Hex(node.RawHex, cancellationToken);
        var links = CreateTrgLinks(node, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var sections = CreateTrgSections(node, true, cancellationToken);
            return new StructuredDocument(Domain, DocumentText.Raw(node.Type), target,
                Label("NodeCaption", Invariant(node.Index), node.Offset.ToString("X", CultureInfo.InvariantCulture)),
                facts: rawHex is null ? [] : [new DocumentProperty(Label("TextContent"), Label("RawHex"))],
                links: links, properties: properties, sections: sections,
                text: rawHex is null ? null : DocumentText.Raw(rawHex));
        }
        catch (ArgumentOutOfRangeException error) when (error.ParamName is "children" or "properties" or "sections")
        {
            // Preserve complete pre-tree summaries when added descendants cannot fit the common budget.
            // The unchanged legacy projection still throws if the original document itself is too large.
            cancellationToken.ThrowIfCancellationRequested();
            var sections = CreateTrgSections(node, false, cancellationToken);
            return new StructuredDocument(Domain, DocumentText.Raw(node.Type), target,
                Label("NodeCaption", Invariant(node.Index), node.Offset.ToString("X", CultureInfo.InvariantCulture)),
                facts: rawHex is null ? [] : [new DocumentProperty(Label("TextContent"), Label("RawHex"))],
                links: links, properties: properties, sections: sections,
                text: rawHex is null ? null : DocumentText.Raw(rawHex), note: Label("HierarchyLimit"));
        }
    }

    /// <summary>Copies optional name, checksum, subtype, camera, terrain and light details in their existing order.</summary>
    /// <param name="node">The original parsed node.</param>
    /// <returns>Only the properties present in this node.</returns>
    private static List<DocumentProperty> CreateTrgProperties(TrgNode node)
    {
        var properties = new List<DocumentProperty>();
        if (node.Name is not null)
        {
            properties.Add(Property("Name", node.Name));
        }

        if (node.Checksum is { } checksum)
        {
            properties.Add(Property("Checksum", $"0x{checksum:X8}"));
        }
        AddNamedNumber(properties, "SubType", node.SubType, node.SubTypeName);
        AddNamedNumber(properties, "Pickup", node.PickupType, node.PickupTypeName);
        AddNamedNumber(properties, "CameraMode", node.CameraMode, node.CameraModeName);
        if (node.CameraRadius is { } radius)
        {
            properties.Add(Property("CameraRadius", Invariant(radius)));
        }
        AddNamedNumber(properties, "Terrain", node.TerrainType, node.TerrainTypeName);
        if (node.LightParams is { } light)
        {
            properties.Add(Property("Color1", $"RGB({light.Color1R}, {light.Color1G}, {light.Color1B})"));
            properties.Add(Property("Color2", $"RGB({light.Color2R}, {light.Color2G}, {light.Color2B})"));
            properties.Add(Property("Range", Invariant(light.Range)));
            properties.Add(Property("Cone", string.Create(CultureInfo.InvariantCulture,
                $"{light.InnerAngle}° / {light.OuterAngle}°")));
            properties.Add(Property("Falloff", Invariant(light.Falloff)));
        }

        return properties;
    }

    /// <summary>Copies coordinate, command and operation sections without treating script text as a resource.</summary>
    /// <param name="node">The original parsed node.</param>
    /// <param name="includeChildren">Whether to expose existing parsed arguments and tuple components, rather than legacy summary lines.</param>
    /// <param name="cancellationToken">Cancels between script commands and operations.</param>
    /// <returns>The populated sections in their original presentation order.</returns>
    private static List<DocumentSection> CreateTrgSections(TrgNode node, bool includeChildren, CancellationToken cancellationToken)
    {
        var sections = new List<DocumentSection>();
        if (node.Position is { } position)
        {
            sections.Add(TextSection("Position", string.Create(CultureInfo.InvariantCulture,
                $"X: {position.X:F2}  Y: {position.Y:F2}  Z: {position.Z:F2}")));
        }

        if (node.Angles is { } angles)
        {
            sections.Add(TextSection("Angles", string.Create(CultureInfo.InvariantCulture,
                $"X: {angles.X:F2}°  Y: {angles.Y:F2}°  Z: {angles.Z:F2}°")));
        }

        if (node.Commands is { Count: > 0 } commands)
        {
            if (includeChildren && commands.Any(command => command.Args is { Count: > 0 }))
            {
                sections.Add(new DocumentSection(Label("Commands", commands.Count),
                    commands.Select((command, index) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return new DocumentProperty(Ordinal(index), DocumentText.Raw(ScriptDocumentFormatting.Command(command)),
                            command.Args?.Select((value, argument) => CreateChild(value, argument, cancellationToken)));
                    })));
            }
            else
            {
                sections.Add(new DocumentSection(Label("Commands", commands.Count), [],
                    commands.Select(command =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return DocumentText.Raw(ScriptDocumentFormatting.Command(command));
                    })));
            }
        }

        if (node.Script is { Count: > 0 } script)
        {
            if (includeChildren && script.Any(operation => operation.Value is object[] { Length: > 0 }))
            {
                sections.Add(new DocumentSection(Label("Script", script.Count),
                    script.Select((operation, index) =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return new DocumentProperty(Ordinal(index), DocumentText.Raw(ScriptDocumentFormatting.Operation(operation)),
                            operation.Value is object[] values
                                ? values.Select((value, component) => CreateChild(value, component, cancellationToken))
                                : null);
                    })));
            }
            else
            {
                sections.Add(new DocumentSection(Label("Script", script.Count), [],
                    script.Select(operation =>
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        return DocumentText.Raw(ScriptDocumentFormatting.Operation(operation));
                    })));
            }
        }

        return sections;
    }

    /// <summary>Snapshots one parsed child after checking the current detail request.</summary>
    /// <param name="value">The already parsed argument or tuple value.</param>
    /// <param name="index">Its exact source ordinal.</param>
    /// <param name="cancellationToken">Cancels bounded projection before another value is copied.</param>
    /// <returns>An immutable leaf retaining the unmodified invariant source value.</returns>
    private static DocumentProperty CreateChild(object? value, int index, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return new DocumentProperty(Ordinal(index), RawValue(value));
    }

    /// <summary>Copies a parsed scalar without interpreting commands, guessing types or localizing source values.</summary>
    /// <param name="value">An existing command argument or tuple component.</param>
    /// <returns>Invariant source text, retaining empty null values and raw strings separately from display labels.</returns>
    private static DocumentText RawValue(object? value) => DocumentText.Raw(value is IFormattable scalar
        ? scalar.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty
        : value?.ToString() ?? string.Empty);

    /// <summary>Labels a child by its original zero-based source position, independent of duplicate display names.</summary>
    /// <param name="index">The original command, argument, operation or tuple ordinal.</param>
    /// <returns>An invariant bracketed ordinal; the native inspector supplies its structural context.</returns>
    private static DocumentText Ordinal(int index) => DocumentText.Raw("[" + index.ToString(CultureInfo.InvariantCulture) + "]");

    /// <summary>Resolves declared TRG indices without guessing among repeated or absent node identities.</summary>
    /// <param name="node">The source node containing outgoing indices.</param>
    /// <param name="cancellationToken">Cancels between reference rows.</param>
    /// <returns>Ordered references, retaining repeated links and nonnavigable diagnostics.</returns>
    /// <exception cref="ArgumentOutOfRangeException">References alone exceed the shared document row budget.</exception>
    private List<DocumentReference> CreateTrgLinks(TrgNode node, CancellationToken cancellationToken)
    {
        var links = new List<DocumentReference>();
        if (node.Links is not null)
        {
            if (node.Links.Count > StructuredDocument.MaximumRows)
            {
                throw new ArgumentOutOfRangeException(nameof(node), "Script links exceed the document row limit.");
            }

            foreach (var link in node.Links)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var identity = $"#{Invariant(link)}";
                if (!_nodeOccurrences.TryGetValue(link, out var occurrences))
                {
                    links.Add(new DocumentReference(Label("MissingLink", identity)));
                }
                else if (occurrences.Count != 1)
                {
                    links.Add(new DocumentReference(Label("AmbiguousLink", identity, occurrences.Count)));
                }
                else
                {
                    links.Add(new DocumentReference(DocumentText.Raw(identity),
                        new InspectionTarget(Domain, occurrences[0])));
                }
            }
        }

        return links;
    }

    /// <summary>Copies a QB item's legacy fields and exact decompiled text without interpreting it as a resource.</summary>
    /// <param name="item">The original parsed item.</param>
    /// <param name="target">Its source-qualified occurrence.</param>
    /// <param name="cancellationToken">Cancels before publication after the existing decompiler returns.</param>
    /// <returns>The immutable item document.</returns>
    private StructuredDocument CreateQbItem(QbItem item, InspectionTarget target, CancellationToken cancellationToken)
    {
        var name = item.Name ?? $"#\"0x{item.NameChecksum:X8}\"";
        var text = QbDecompiler.DecompileItem(_qb!, item);
        cancellationToken.ThrowIfCancellationRequested();
        return new StructuredDocument(Domain, DocumentText.Raw(item.Kind == QbItemKind.Script ? "SCRIPT" : "GLOBAL"),
            target, Label("ItemCaption", Invariant(target.OccurrenceIndex), name),
            properties:
            [
                Property("Kind", item.Kind.ToString()), Property("Name", name),
                Property("Checksum", $"0x{item.NameChecksum:X8}")
            ], facts: [new DocumentProperty(Label("TextContent"), Label("DecompiledSource"))],
            text: DocumentText.Raw(text));
    }

    /// <summary>Adds an optional named numeric field while retaining the original unknown-value fallback.</summary>
    /// <param name="properties">The output rows.</param>
    /// <param name="key">The localizable field key suffix.</param>
    /// <param name="value">The parsed number, or null when absent.</param>
    /// <param name="name">The parser's name, or null when unresolved.</param>
    private static void AddNamedNumber(List<DocumentProperty> properties, string key, int? value, string? name)
    {
        if (value is not { } number)
        {
            return;
        }

        properties.Add(Property(key, name is null ? $"#{Invariant(number)}" : $"{name} ({Invariant(number)})"));
    }

    /// <summary>Creates a localized field name with invariant source content.</summary>
    /// <param name="key">The application resource suffix.</param>
    /// <param name="value">Already formatted source data.</param>
    /// <returns>An immutable property row.</returns>
    private static DocumentProperty Property(string key, string value) => new(Label(key), DocumentText.Raw(value));

    /// <summary>Creates a titled text section without modifying line endings or code whitespace.</summary>
    /// <param name="key">The localizable section title suffix.</param>
    /// <param name="text">The exact body content.</param>
    /// <returns>A section containing one raw expression.</returns>
    private static DocumentSection TextSection(string key, string text) => new(Label(key), [], [DocumentText.Raw(text)]);

    /// <summary>Defers display labels to the application's current language catalog.</summary>
    /// <param name="key">The application resource suffix.</param>
    /// <param name="arguments">Immutable display substitutions.</param>
    /// <returns>A localizable expression without changing the process culture.</returns>
    private static DocumentText Label(string key, params object?[] arguments) =>
        DocumentText.Resource("Script.Detail." + key, arguments);

    /// <summary>Formats parsed integers independently of the process and display languages.</summary>
    /// <param name="value">The original number.</param>
    /// <returns>The invariant decimal text.</returns>
    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
