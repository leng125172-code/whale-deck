using System.Globalization;
using System.Text.Json;

namespace WhaleDeck.Application.Services;

internal sealed partial class TavernStoryInterpreter
{
    private void Block(JsonElement node, Frame frame, ITavernStoryOutput output, int depth, int partialDepth)
    {
        budget.Check(depth);
        var path = Property(node, "path"); var name = HelperName(path);
        var args = Arguments(node, frame, depth); var hash = Hash(node, frame, depth);
        var program = Property(node, "program"); var inverse = Property(node, "inverse");
        if (Simple(path) && !Alias(path, frame))
        {
            switch (name)
            {
                case "if": case "unless":
                    if (args.Length != 1) throw TavernStoryTemplate.Invalid();
                    var includeZero = hash.TryGetValue("includeZero", out var zero) && Truthy(zero, false);
                    var yes = Truthy(args[0], includeZero); if (name == "unless") yes = !yes;
                    Program(yes ? program : inverse, frame, output, depth + 1, partialDepth); return;
                case "with":
                    if (args.Length != 1) throw TavernStoryTemplate.Invalid();
                    if (Empty(args[0])) Program(inverse, frame, output, depth + 1, partialDepth);
                    else Program(program, Child(frame, args[0], program, args[0], null), output, depth + 1, partialDepth);
                    return;
                case "each":
                    if (args.Length != 1) throw TavernStoryTemplate.Invalid();
                    Each(args[0], program, inverse, frame, output, depth + 1, partialDepth); return;
                case "trim": output.Write("{{trim}}"); return;
                case "log": return;
                case "lookup": output.Write(Text(Lookup(args))); return;
            }
        }
        var value = Evaluate(path, frame, depth);
        if (args.Length > 0 || hash.Count > 0)
        {
            if (value != Undefined && value is not null) throw TavernStoryTemplate.Invalid();
            output.Write(Expand("{{" + name + "}}")); return;
        }
        if (Simple(path) && !Alias(path, frame) && (value == Undefined || value is null)) value = Expand("{{" + name + "}}");
        if (value is true) Program(program, frame, output, depth + 1, partialDepth);
        else if (value == Undefined || value is null or false) Program(inverse, frame, output, depth + 1, partialDepth);
        else if (value is object?[]) Each(value, program, inverse, frame, output, depth + 1, partialDepth);
        else Program(program, Child(frame, value, program, value, null), output, depth + 1, partialDepth);
    }

    private void Each(object? value, JsonElement program, JsonElement inverse, Frame frame, ITavernStoryOutput output,
        int depth, int partialDepth)
    {
        budget.Check(depth);
        var entries = value is Dictionary<string, object?> map ? Entries(map).ToArray() : value is object?[] array
            ? array.Select((item, index) => new KeyValuePair<string, object?>(index.ToString(CultureInfo.InvariantCulture), item)).ToArray()
            : [];
        if (entries.Length == 0) { Program(inverse, frame, output, depth + 1, partialDepth); return; }
        for (var i = 0; i < entries.Length; i++)
        {
            budget.Check(depth);
            var entry = entries[i];
            var child = Child(frame, entry.Value, program, entry.Value, value is object?[] ? i : entry.Key, newData: true);
            child.Data["index"] = i; child.Data["key"] = value is object?[] ? i : entry.Key;
            child.Data["first"] = i == 0; child.Data["last"] = i + 1 == entries.Length;
            Program(program, child, output, depth + 1, partialDepth);
        }
    }
    private static IEnumerable<KeyValuePair<string, object?>> Entries(Dictionary<string, object?> map)
    {
        static bool IsIndex(string key) => uint.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
            index != uint.MaxValue && key == index.ToString(CultureInfo.InvariantCulture);
        return map.Where(item => IsIndex(item.Key)).OrderBy(item => uint.Parse(item.Key, CultureInfo.InvariantCulture))
            .Concat(map.Where(item => !IsIndex(item.Key)));
    }
    private Frame Child(Frame frame, object? value, JsonElement program, object? first, object? second, bool newData = false)
    {
        var aliases = new Dictionary<string, object?>(StringComparer.Ordinal);
        var names = Property(program, "blockParams");
        if (names.ValueKind == JsonValueKind.Array)
        {
            for (var index = 0; index < names.GetArrayLength(); index++)
            {
                budget.Check(); aliases[names[index].GetString()!] = index == 0 ? first : index == 1 ? second : Undefined;
            }
        }
        var same = ReferenceEquals(value, frame.Value) || value is string text && frame.Value is string old && text == old;
        return new(value, same ? frame.Parent : frame, frame, newData ? frame : frame.DataParent,
            new(frame.Data, StringComparer.Ordinal), aliases, frame.Partials, frame.PartialBlock);
    }
    private void InvokePartial(JsonElement node, Frame frame, ITavernStoryOutput output, int depth, int partialDepth)
    {
        budget.Check(depth);
        if (partialDepth > 32) throw TavernStoryTemplate.Limit();
        var path = Property(node, "name"); var name = Type(path) == "SubExpression" ? Text(Evaluate(path, frame, depth)) : Name(path);
        var args = Arguments(node, frame, depth);
        if (args.Length > 1) throw TavernStoryTemplate.Invalid();
        var value = args.Length == 1 ? args[0] : frame.Value;
        var hash = Hash(node, frame, depth);
        if (hash.Count > 0)
        {
            var map = value is Dictionary<string, object?> data ? new(data, StringComparer.Ordinal) : new Dictionary<string, object?>(StringComparer.Ordinal);
            if (value is string text)
                for (var i = 0; i < text.Length; i++)
                {
                    budget.Check(depth); map[i.ToString(CultureInfo.InvariantCulture)] = text[i].ToString();
                }
            foreach (var item in hash) map[item.Key] = item.Value;
            value = map;
        }
        var body = Property(node, "program");
        var child = Child(frame, value, default, null, null);
        if (Type(node) == "PartialBlockStatement")
        {
            // Inline definitions in a partial-block scope must be visible to its layout.
            var partials = new Dictionary<string, Partial>(frame.Partials, StringComparer.Ordinal);
            if (Property(body, "body").ValueKind == JsonValueKind.Array)
                foreach (var item in Property(body, "body").EnumerateArray())
                    if (Type(item) == "DecoratorBlock" && Name(Property(item, "path")) == "inline")
                    {
                        var names = Arguments(item, frame, depth);
                        if (names.Length != 1 || names[0] is not string partialName) throw TavernStoryTemplate.Invalid();
                        partials[partialName] = new(Property(item, "program"), Declaration: frame);
                    }
            child = child with { PartialBlock = new(body, frame.PartialBlock), Partials = partials, DataParent = frame };
        }
        Partial? selected;
        if (name == "@partial-block")
        {
            selected = frame.PartialBlock;
            child = child with { PartialBlock = selected?.OuterBlock, DataParent = frame };
        }
        else child.Partials.TryGetValue(name, out selected);
        if (selected is null)
        {
            if (Type(node) == "PartialBlockStatement")
            {
                selected = new(body, frame.PartialBlock);
                child = child with { PartialBlock = frame.PartialBlock };
            }
            else throw TavernStoryTemplate.Invalid();
        }
        if (selected.Declaration is { } declaration)
        {
            // Inline partials retain their declaration's depth chain, not the caller's.
            // The canonical runtime does not supply captured block-parameter slots.
            var aliases = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (Frame? current = declaration; current is not null; current = current.Lexical)
                foreach (var alias in current.Aliases.Keys)
                {
                    budget.Check(depth); aliases.TryAdd(alias, UnavailableAlias);
                }
            child = child with { Parent = declaration.Parent, Lexical = null, Aliases = aliases };
        }
        var indent = Property(node, "indent");
        if (indent.ValueKind == JsonValueKind.String && indent.GetString()!.Length > 0)
            output = new TavernStoryIndentedOutput(output, indent.GetString()!);
        Program(selected.Program, child, output, depth + 1, partialDepth);
    }
}
