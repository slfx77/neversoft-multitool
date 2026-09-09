namespace NeversoftMultitool.Core.Formats.Mobile;

internal sealed class ThawAssetGraph(IReadOnlyList<ThawGraphFile> graphs)
{
    private readonly Dictionary<ThawGraphNodeBinding, IReadOnlyDictionary<string, ThawGraphNativeField>> _fields = [];

    public ThawGraphNode Node(ThawGraphNodeBinding binding)
    {
        if ((uint)binding.MemberIndex >= graphs.Count || !graphs[binding.MemberIndex].Complete ||
            (uint)binding.NodeIndex >= graphs[binding.MemberIndex].Nodes.Count)
        {
            throw new InvalidDataException("THAW asset binding is outside a complete graph.");
        }

        var node = graphs[binding.MemberIndex].Nodes[binding.NodeIndex];
        if (node.Index != binding.NodeIndex || !node.Parsed)
        {
            throw new InvalidDataException("THAW asset binding names an incomplete allocation slot.");
        }

        return node;
    }

    public ThawGraphNode Image(ThawGraphNodeBinding binding)
    {
        var node = Node(binding);
        if (node.Type is not (2 or 7) || node.Width <= 0 || node.Height <= 0 || node.Pixels == null ||
            (long)node.Width * node.Height * 4 != node.Pixels.Length)
        {
            throw new InvalidDataException("THAW asset binding requires a decoded PNG image.");
        }

        return node;
    }

    public ThawGraphNativeField Field(ThawGraphNodeBinding binding, string name)
    {
        if (!_fields.TryGetValue(binding, out var fields))
        {
            fields = Node(binding).NativeFields.ToDictionary(nativeField => nativeField.Name);
            _fields.Add(binding, fields);
        }

        return fields.TryGetValue(name, out var field)
            ? field
            : throw new InvalidDataException($"THAW asset field {name} is absent.");
    }

    public int Value(ThawGraphNodeBinding binding, string name)
    {
        return Field(binding, name).Value
               ?? throw new InvalidDataException($"THAW asset field {name} is not a scalar.");
    }

    public ThawGraphNodeBinding? Reference(ThawGraphNodeBinding binding, string name)
    {
        var field = Field(binding, name);
        if (field.Storage != "object reference")
        {
            throw new InvalidDataException($"THAW asset field {name} is not an object reference.");
        }

        return field.NodeIndex is { } index
            ? new ThawGraphNodeBinding(field.MemberIndex ?? binding.MemberIndex, index)
            : null;
    }
}
