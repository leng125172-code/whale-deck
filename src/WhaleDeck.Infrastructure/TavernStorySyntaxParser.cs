using System.Text;
using System.Text.Json;
using Acornima.Ast;
using Jint;
using Jint.Constraints;
using Jint.Runtime;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

// Only the fixed Handlebars parser executes: no template compilation, helpers,
// caller data, CLR, modules, filesystem, networking, eval or Function are exposed.
public sealed class TavernStorySyntaxParser : ITavernStorySyntaxParser
{
    private static readonly Lazy<Prepared<Script>> Library = new(() =>
    {
        using var source = typeof(TavernStorySyntaxParser).Assembly.GetManifestResourceStream("WhaleDeck.Handlebars.4.7.9.js")
            ?? throw new InvalidOperationException("TAVERN_STORY_LIBRARY_MISSING");
        using var reader = new StreamReader(source);
        return Engine.PrepareScript(reader.ReadToEnd(), "handlebars-4.7.9.js");
    });
    private sealed class ParseAllocationConstraint(CancellationToken token) : Constraint
    {
        private readonly long started = GC.GetAllocatedBytesForCurrentThread();
        public override void Check()
        {
            token.ThrowIfCancellationRequested();
            if (GC.GetAllocatedBytesForCurrentThread() - started > 128 * 1024 * 1024) throw new ArgumentException("TAVERN_STORY_LIMIT");
        }
        public override void Reset() { } // Execute/Evaluate/Invoke share this one allocation window.
    }
    public JsonDocument Parse(string sourceText, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (sourceText is null || sourceText.Length > TavernStoryTemplate.MaximumTemplateBytes ||
            Encoding.UTF8.GetByteCount(sourceText) > TavernStoryTemplate.MaximumTemplateBytes) throw new ArgumentException("TAVERN_STORY_LIMIT");
        var allocation = new ParseAllocationConstraint(token);
        var deadline = new OperationDeadlineConstraint(); deadline.Begin(TimeSpan.FromSeconds(2), token);
        try
        {
            var library = Library.Value; deadline.Check();
            using var engine = new Engine(options =>
            {
                options.LimitMemory(128 * 1024 * 1024).MaxStatements(2000000).LimitRecursion(128)
                    .Constraint(deadline).Constraint(allocation).CancellationToken(token).DisableStringCompilation();
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
            });
            engine.Execute("globalThis.self = globalThis;");
            engine.Execute(library);
            var parse = engine.Evaluate("""
                template => {
                    const tree = Handlebars.parse(template), stack = [[tree,0]];
                    let count = 0, characters = 0;
                    while(stack.length) {
                        const [value,depth] = stack.pop();
                        if(++count > 50000 || depth > 128) throw new RangeError('TAVERN_STORY_LIMIT');
                        if(value === null || typeof value !== 'object') continue;
                        for(const key of Object.keys(value)) {
                            if(['loc','strip','openStrip','inverseStrip','closeStrip'].includes(key)) {
                                delete value[key]; continue;
                            }
                            const child = value[key];
                            if(typeof child === 'string') characters += child.length;
                            else if(child !== null && typeof child === 'object') stack.push([child,depth+1]);
                            if(characters > 4*1024*1024) throw new RangeError('TAVERN_STORY_LIMIT');
                        }
                    }
                    return JSON.stringify(tree);
                }
                """);
            var result = engine.Invoke(parse, sourceText);
            deadline.Check();
            if (!result.IsString()) throw new ArgumentException("TAVERN_STORY_INVALID");
            var json = result.AsString();
            if (Encoding.UTF8.GetByteCount(json) > TavernStoryTemplate.MaximumAstBytes) throw new ArgumentException("TAVERN_STORY_LIMIT");
            var document = JsonDocument.Parse(json, new() { MaxDepth = 256 });
            try { allocation.Check(); deadline.Check(); return document; }
            catch { document.Dispose(); throw; }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) when (error is MemoryLimitExceededException or StatementsCountOverflowException or RecursionDepthOverflowException or TimeoutException or System.Text.RegularExpressions.RegexMatchTimeoutException)
        { throw new ArgumentException("TAVERN_STORY_LIMIT"); }
        catch (JavaScriptException error)
        { throw new ArgumentException(error.Message.Contains("TAVERN_STORY_LIMIT", StringComparison.Ordinal) ? "TAVERN_STORY_LIMIT" : "TAVERN_STORY_INVALID"); }
        finally { deadline.End(); }
    }
}
