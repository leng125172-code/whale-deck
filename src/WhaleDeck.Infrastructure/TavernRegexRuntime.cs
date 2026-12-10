using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

public sealed class TavernRegexRuntimeFactory : ITavernRegexRuntimeFactory
{
    public ITavernRegexRuntime Create(CancellationToken token) => new Runtime(token);

    private sealed class Runtime : ITavernRegexRuntime
    {
        private readonly Engine engine;
        private readonly JsValue matches;

        internal Runtime(CancellationToken token)
        {
            // Only fixed source is parsed; expressions and text are primitive arguments. No CLR,
            // host delegates, modules, filesystem, network, eval, or Function source from a rule.
            engine = new Engine(options =>
            {
                options.LimitMemory(64 * 1024 * 1024).MaxStatements(250000)
                    .TimeoutInterval(TimeSpan.FromMilliseconds(150)).CancellationToken(token);
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
            });
            matches = engine.Evaluate("""
                (expression, text) => {
                    let regex;
                    try {
                        const parts = expression.match(/(\/?)(.+)\1([a-z]*)/i);
                        regex = parts[3] && !/^(?!.*?(.).*?\1)[gmixXsuUAJ]+$/.test(parts[3])
                            ? new RegExp(expression) : new RegExp(parts[2], parts[3]);
                    } catch { return null; }
                    const result = []; let retained = 0;
                    let found;
                    while ((found = regex.exec(text)) !== null) {
                        const captures = Array.from(found);
                        const groups = found.groups ?? {};
                        for (const value of captures) retained += value?.length ?? 0;
                        for (const key of Object.keys(groups)) retained += key.length + (groups[key]?.length ?? 0);
                        if (result.length >= 4096 || retained > 4 * 1024 * 1024) throw new RangeError('TAVERN_REGEX_LIMIT');
                        result.push({ Index: found.index, Length: found[0].length,
                            Captures: captures.map(value => value ?? null), Named: groups });
                        if (!regex.global) break;
                        if (found[0].length === 0) {
                            const index = regex.lastIndex;
                            regex.lastIndex = index + (regex.unicode && text.codePointAt(index) > 0xffff ? 2 : 1);
                        }
                    }
                    return result;
                }
                """);
        }

        public TavernRegexMatch[]? Matches(string expression, string text)
        {
            if (expression.Length > TavernRegex.MaximumTextBytes || text.Length > TavernRegex.MaximumTextBytes ||
                Encoding.UTF8.GetByteCount(expression) > TavernRegex.MaximumTextBytes || Encoding.UTF8.GetByteCount(text) > TavernRegex.MaximumTextBytes)
                throw new ArgumentException("TAVERN_REGEX_LIMIT");
            try
            {
                var result = engine.Invoke(matches, expression, text);
                if (result.IsNull()) return null;
                var array = result.AsArray(); var length = (int)array.Get("length").AsNumber();
                var values = new TavernRegexMatch[length];
                for (var index = 0; index < length; index++)
                {
                    var item = array.Get(index.ToString(CultureInfo.InvariantCulture)).AsObject();
                    var source = item.Get("Captures").AsArray();
                    var captures = new string?[(int)source.Get("length").AsNumber()];
                    for (var capture = 0; capture < captures.Length; capture++)
                    {
                        var value = source.Get(capture.ToString(CultureInfo.InvariantCulture));
                        captures[capture] = value.IsNull() ? null : value.AsString();
                    }
                    // Direct primitive extraction preserves ECMAScript UTF-16 captures, including
                    // halves of an astral character matched by a non-u expression. JSON decoding would not.
                    var named = item.Get("Named").AsObject().GetOwnProperties().ToDictionary(
                        pair => pair.Key.AsString(), pair => pair.Value.Value.IsUndefined() ? null : pair.Value.Value.AsString(), StringComparer.Ordinal);
                    values[index] = new((int)item.Get("Index").AsNumber(), (int)item.Get("Length").AsNumber(), captures, named);
                }
                return values;
            }
            catch (RegexMatchTimeoutException) { throw new TimeoutException("TAVERN_REGEX_TIMEOUT"); }
            catch (Exception error) when (error is Jint.Runtime.MemoryLimitExceededException or Jint.Runtime.StatementsCountOverflowException)
            { throw new ArgumentException("TAVERN_REGEX_LIMIT", error); }
            catch (Jint.Runtime.JavaScriptException error) when (error.Message == "TAVERN_REGEX_LIMIT")
            { throw new ArgumentException("TAVERN_REGEX_LIMIT", error); }
        }

        public void Dispose() => engine.Dispose();
    }
}
