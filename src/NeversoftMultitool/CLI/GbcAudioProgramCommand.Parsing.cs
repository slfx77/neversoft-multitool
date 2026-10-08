using System.Text.Json;
using AudioProgram = NeversoftMultitool.Core.Formats.Gbc.GbcThps3AudioProgram;

namespace NeversoftMultitool.CLI;

public static partial class GbcAudioProgramCommand
{
    internal static IReadOnlyList<OperationInput> ParseOperations(ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 1 or > InputByteLimit)
        {
            throw new InvalidDataException("Audio operations input must be 1 byte through 1 MiB");
        }
        using var document = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 8 });
        var root = Fields(document.RootElement, "schemaVersion", "operations");
        RequireKeys(root, "schemaVersion", "operations");
        if (Number(root["schemaVersion"], 1, 1) != 1 || root["operations"].ValueKind != JsonValueKind.Array)
        {
            throw new InvalidDataException("Expected version1 audio operations array");
        }
        var array = root["operations"];
        if (array.GetArrayLength() is < 1 or > OperationLimit)
        {
            throw new InvalidDataException("Audio program must declare 1..3600 operations");
        }
        var result = new List<OperationInput>(array.GetArrayLength());
        foreach (var row in array.EnumerateArray())
        {
            var fields = Fields(row, "operation", "hardware", "command", "value", "selector", "mode",
                "bankShadow", "statReadValues");
            RequireKeys(fields, "operation", "hardware");
            if (fields["operation"].ValueKind != JsonValueKind.String)
            {
                throw new InvalidDataException("An operation requires its case-sensitive string name");
            }
            var operation = fields["operation"].GetString()!;
            var hw = Fields(fields["hardware"], "nr51", "interruptEnable", "interruptFlags");
            RequireKeys(hw, "nr51", "interruptEnable", "interruptFlags");
            var hardware = new AudioProgram.HardwareInputs((byte)Number(hw["nr51"], 0, 255),
                (byte)Number(hw["interruptEnable"], 0, 255), (byte)Number(hw["interruptFlags"], 0, 255));
            OperationInput request;
            switch (operation)
            {
                case "initialize":
                case "resetQueue":
                case "stop":
                case "pause":
                case "resume":
                case "drain":
                    ExactKeys(fields, "operation", "hardware");
                    request = new OperationInput(operation, hardware);
                    break;
                case "append":
                    ExactKeys(fields, "operation", "hardware", "command", "value");
                    request = new OperationInput(operation, hardware, (byte)Number(fields["command"], 0, 255),
                        (byte)Number(fields["value"], 0, 255));
                    break;
                case "select":
                    ExactKeys(fields, "operation", "hardware", "selector");
                    request = new OperationInput(operation, hardware, Selector: Number(fields["selector"], 0, 42));
                    break;
                case "switch":
                    ExactKeys(fields, "operation", "hardware", "mode");
                    var mode = fields["mode"].ValueKind == JsonValueKind.String ? fields["mode"].GetString() : null;
                    request = new OperationInput(operation, hardware, Mode: mode switch
                    {
                        "3f" => AudioProgram.DriverMode.Bank3F,
                        "3d" => AudioProgram.DriverMode.Bank3D,
                        _ => throw new InvalidDataException("Switch mode must be 3f or 3d")
                    });
                    break;
                case "timer":
                    ExactKeys(fields, "operation", "hardware", "bankShadow", "statReadValues");
                    var stat = fields["statReadValues"];
                    if (stat.ValueKind != JsonValueKind.Array || stat.GetArrayLength() < 2
                        || stat.GetArrayLength() > AudioProgram.MaximumTimerStatReads)
                    {
                        throw new InvalidDataException("Timer requires 2..256 explicit STAT byte observations");
                    }
                    request = new OperationInput(operation, hardware,
                        BankShadow: (byte)Number(fields["bankShadow"], 0, 255),
                        StatReadValues: Array.AsReadOnly(stat.EnumerateArray().Select(value => (byte)Number(value, 0, 255)).ToArray()));
                    break;
                default:
                    throw new InvalidDataException($"Unknown audio operation {operation}");
            }
            result.Add(request);
        }
        return result.AsReadOnly();
    }

    private static Dictionary<string, JsonElement> Fields(JsonElement value, params string[] allowed)
    {
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException("Expected an audio operation JSON object");
        }
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var property in value.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal) || !result.TryAdd(property.Name, property.Value))
            {
                throw new InvalidDataException($"Unknown or duplicate JSON property {property.Name}");
            }
        }
        return result;
    }

    private static void RequireKeys(Dictionary<string, JsonElement> fields, params string[] names)
    {
        if (names.Any(name => !fields.ContainsKey(name)))
        {
            throw new InvalidDataException("Missing required audio operation property");
        }
    }

    private static void ExactKeys(Dictionary<string, JsonElement> fields, params string[] names)
    {
        RequireKeys(fields, names);
        if (fields.Count != names.Length)
        {
            throw new InvalidDataException("Audio operation contains irrelevant operands");
        }
    }

    private static int Number(JsonElement value, int minimum, int maximum)
    {
        if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var number) || number < minimum || number > maximum)
        {
            throw new InvalidDataException($"Audio operation integer must be {minimum}..{maximum}");
        }
        return number;
    }
}
