using System.Globalization;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

internal sealed partial class TavernStoryInterpreter(TavernStoryBudget budget, Func<string, string> expand)
{
    private static readonly object Undefined = new();
    private static readonly object UnavailableAlias = new();
    private sealed record Number(string Text, double Value);
    private sealed record Partial(JsonElement Program, Partial? OuterBlock = null, Frame? Declaration = null);
    private sealed record Frame(object? Value, Frame? Parent, Frame? Lexical, Frame? DataParent,
        Dictionary<string, object?> Data, Dictionary<string, object?> Aliases, Dictionary<string, Partial> Partials,
        Partial? PartialBlock = null);

    internal string Render(JsonElement program, Dictionary<string, object?> fields)
    {
        var output = new TavernStoryOutput(budget);
        var frame = new Frame(fields, null, null, null, new(StringComparer.Ordinal) { ["root"] = fields },
            new(StringComparer.Ordinal), new(StringComparer.Ordinal));
        Program(program, frame, output, 0, 0);
        return output.Result();
    }
    internal string Expand(string text)
    {
        budget.Text(text); var result = expand(text); budget.Check();
        if (result is null) throw TavernStoryTemplate.Invalid();
        budget.Text(result); return result;
    }
    private void Program(JsonElement program, Frame frame, ITavernStoryOutput output, int depth, int partialDepth)
    {
        budget.Check(depth);
        if (program.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null) return;
        if (Type(program) != "Program" || !program.TryGetProperty("body", out var body) || body.ValueKind != JsonValueKind.Array)
            throw TavernStoryTemplate.Invalid();
        var partials = new Dictionary<string, Partial>(frame.Partials, StringComparer.Ordinal);
        frame = frame with { Partials = partials };
        // Handlebars decorators register inline partials before executing the program body.
        foreach (var node in body.EnumerateArray())
            if (Type(node) == "DecoratorBlock")
            {
                if (Name(Property(node, "path")) != "inline") throw TavernStoryTemplate.Invalid();
                var args = Arguments(node, frame, depth);
                if (args.Length != 1 || args[0] is not string name) throw TavernStoryTemplate.Invalid();
                partials[name] = new(Property(node, "program"), Declaration: frame);
            }
        foreach (var node in body.EnumerateArray())
        {
            budget.Check(depth);
            switch (Type(node))
            {
                case "ContentStatement": output.Write(String(node, "value")); break;
                case "CommentStatement": case "DecoratorBlock": break;
                case "MustacheStatement": output.Write(Text(Statement(node, frame, depth))); break;
                case "BlockStatement": Block(node, frame, output, depth + 1, partialDepth); break;
                case "PartialStatement": case "PartialBlockStatement": InvokePartial(node, frame, output, depth + 1, partialDepth + 1); break;
                default: throw TavernStoryTemplate.Invalid();
            }
        }
    }

    private object? Statement(JsonElement node, Frame frame, int depth)
    {
        budget.Check(depth);
        var path = Property(node, "path"); var args = Arguments(node, frame, depth);
        var hash = Hash(node, frame, depth); var name = HelperName(path);
        if (Simple(path) && !Alias(path, frame))
        {
            if (name == "trim") return "{{trim}}";
            if (name == "log") return Undefined; // Preserve output without logging private prompt text.
            if (name == "lookup") return Lookup(args);
            if (name is "if" or "unless" or "each" or "with") throw TavernStoryTemplate.Invalid();
        }
        var value = Evaluate(path, frame, depth);
        if (args.Length > 0 || hash.Count > 0)
        {
            if (value != Undefined && value is not null) throw TavernStoryTemplate.Invalid();
            return Expand("{{" + name + "}}");
        }
        if (Simple(path) && !Alias(path, frame) && (value == Undefined || value is null)) return Expand("{{" + name + "}}");
        return value;
    }

    private object? Evaluate(JsonElement node, Frame frame, int depth)
    {
        budget.Check(depth);
        return Type(node) switch
        {
            "PathExpression" => Resolve(node, frame),
            "StringLiteral" => String(node, "value"),
            "BooleanLiteral" => Property(node, "value").GetBoolean(),
            "NumberLiteral" => new Number(Property(node, "value").GetRawText(), Property(node, "value").GetDouble()),
            "NullLiteral" => null,
            "UndefinedLiteral" => Undefined,
            "SubExpression" => Statement(node, frame, depth + 1),
            _ => throw TavernStoryTemplate.Invalid()
        };
    }

    private object? Resolve(JsonElement path, Frame frame)
    {
        budget.Check();
        var depth = Property(path, "depth").ValueKind == JsonValueKind.Number ? Property(path, "depth").GetInt32() : 0;
        if (depth is < 0 or > TavernStoryTemplate.MaximumDepth) throw TavernStoryTemplate.Limit();
        var isData = Property(path, "data").ValueKind == JsonValueKind.True;
        Frame? scope = frame;
        for (var i = 0; i < depth && scope is not null; i++) scope = isData ? scope.DataParent : scope.Parent;
        if (scope is null) return Undefined;
        var parts = Property(path, "parts").EnumerateArray().Select(item => item.GetString()!).ToArray();
        if (parts.Length == 0) return isData ? scope.Data : scope.Value;
        object? value;
        if (isData) value = Member(scope.Data, parts[0]);
        else
        {
            value = Undefined; var found = false;
            if (depth == 0 && !Scoped(path))
                for (Frame? lexical = scope; lexical is not null; lexical = lexical.Lexical)
                    if (lexical.Aliases.TryGetValue(parts[0], out value)) { found = true; break; }
            if (!found) value = Member(scope.Value, parts[0]);
        }
        if (ReferenceEquals(value, UnavailableAlias)) throw TavernStoryTemplate.Invalid();
        for (var i = 1; i < parts.Length && value != Undefined && value is not null; i++) value = Member(value, parts[i]);
        return value;
    }
    private static bool Alias(JsonElement path, Frame frame) => Type(path) == "PathExpression" &&
        Property(path, "depth").GetInt32() == 0 && Property(path, "data").ValueKind != JsonValueKind.True &&
        Property(path, "parts").GetArrayLength() > 0 && !Scoped(path) && HasAlias(frame, Property(path, "parts")[0].GetString()!);
    private static bool HasAlias(Frame frame, string name)
    {
        for (Frame? current = frame; current is not null; current = current.Lexical)
            if (current.Aliases.ContainsKey(name)) return true;
        return false;
    }
    private static object? Member(object? value, string key)
    {
        if (value is Dictionary<string, object?> map) return map.TryGetValue(key, out var found) ? found : Undefined;
        if (value is string text)
        {
            if (key == "length") return text.Length;
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 &&
                index < text.Length && key == index.ToString(CultureInfo.InvariantCulture)) return text[index].ToString();
        }
        if (value is object?[] array)
        {
            if (key == "length") return array.Length;
            if (int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) && index >= 0 &&
                index < array.Length && key == index.ToString(CultureInfo.InvariantCulture)) return array[index];
        }
        return Undefined;
    }
    private static object? Lookup(object?[] args)
    {
        if (args.Length == 0) return Undefined;
        if (!Truthy(args[0], includeZero: false)) return args[0];
        if (args.Length != 2) throw TavernStoryTemplate.Invalid();
        return Member(args[0], Text(args[1]));
    }
    private object?[] Arguments(JsonElement node, Frame frame, int depth) =>
        Property(node, "params").EnumerateArray().Select(item => Evaluate(item, frame, depth + 1)).ToArray();
    private Dictionary<string, object?> Hash(JsonElement node, Frame frame, int depth)
    {
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        var hash = Property(node, "hash");
        if (hash.ValueKind == JsonValueKind.Object)
            foreach (var pair in Property(hash, "pairs").EnumerateArray()) result[String(pair, "key")] = Evaluate(Property(pair, "value"), frame, depth + 1);
        return result;
    }
    private static bool Truthy(object? value, bool includeZero) => value switch
    {
        null => false,
        bool boolean => boolean,
        string text => text.Length > 0,
        Number number => !double.IsNaN(number.Value) && (includeZero || number.Value != 0),
        int number => includeZero || number != 0,
        object?[] array => array.Length > 0,
        _ => value != Undefined
    };
    private static bool Empty(object? value) => value is Number { Value: 0 } or 0 ? false : !Truthy(value, false);
    private static string Text(object? value) => value switch
    {
        null => "", string text => text, bool boolean => boolean ? "true" : "false",
        Number number => number.Text, int number => number.ToString(CultureInfo.InvariantCulture),
        object?[] array => string.Join(",", array.Select(item => item == Undefined || item is null ? "" : Text(item))),
        Dictionary<string, object?> => "[object Object]",
        _ => value == Undefined ? "" : throw TavernStoryTemplate.Invalid()
    };
    private static string Type(JsonElement node) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty("type", out var type) ? type.GetString()! : "";
    private static JsonElement Property(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object && node.TryGetProperty(name, out var value) ? value : default;
    private static string String(JsonElement node, string name) => Property(node, name).GetString() ?? "";
    private static string Name(JsonElement path) => Type(path) == "PathExpression" ? String(path, "original") : Type(path) == "StringLiteral" ? String(path, "value") : "";
    private static string HelperName(JsonElement path) => Property(path, "data").ValueKind == JsonValueKind.True ? Name(path).TrimStart('@') : Name(path);
    private static bool Scoped(JsonElement path) => Name(path).StartsWith("this.", StringComparison.Ordinal) || Name(path).StartsWith("./", StringComparison.Ordinal);
    private static bool Simple(JsonElement path) => Type(path) == "PathExpression" && Property(path, "depth").GetInt32() == 0 &&
        Property(path, "parts").GetArrayLength() == 1 && !Scoped(path);
}
