using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

public sealed class TavernWorldKeywordRuntimeFactory : ITavernWorldKeywordRuntimeFactory
{
    public ITavernWorldKeywordRuntime Create(CancellationToken token) => new Runtime(token);

    private sealed class Runtime : ITavernWorldKeywordRuntime
    {
        private readonly Engine engine;
        private readonly JsValue lower;
        private readonly JsValue match;

        internal Runtime(CancellationToken token)
        {
            // No CLR exposure, modules, host callbacks, eval of user source, or persistent engine state.
            // Only these fixed expressions are parsed. Keywords and haystacks enter as primitive values.
            engine = new Engine(options =>
            {
                options.LimitMemory(64 * 1024 * 1024).MaxStatements(128)
                    .TimeoutInterval(TimeSpan.FromMilliseconds(150)).CancellationToken(token);
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
            });
            lower = engine.Evaluate("(text) => text.toLowerCase()");
            match = engine.Evaluate("""
                (pattern, flags, text) => {
                    let expression;
                    try { expression = new RegExp(pattern, flags); }
                    catch (error) { if (error instanceof SyntaxError) return null; throw error; }
                    return expression.test(text);
                }
                """);
        }

        public string Lower(string text) => engine.Invoke(lower, text).AsString();

        public bool? Regex(string pattern, string flags, string text)
        {
            try
            {
                var result = engine.Invoke(match, pattern, flags, text);
                return result.IsNull() ? null : result.AsBoolean();
            }
            catch (RegexMatchTimeoutException) { throw new TimeoutException("TAVERN_WORLD_REGEX_TIMEOUT"); }
        }

        public void Dispose() => engine.Dispose();
    }
}
