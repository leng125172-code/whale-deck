using System.Globalization;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Acornima.Ast;
using Jint;
using Jint.Native;
using Jint.Runtime;
using WhaleDeck.Application.Services;

namespace WhaleDeck.Infrastructure;

// Fixed, integrity-checked Moment is a date-formatting dependency. Macro pass
// order, context ownership and snapshots remain in the C# application layer.
public sealed class TavernTimeFormatterFactory : ITavernTimeFormatterFactory
{
    private static readonly SemaphoreSlim InitializationGate = new(1, 1);
    private static int libraryMaterialized;
    private static readonly Lazy<Prepared<Script>> Library = new(() =>
    {
        using var stream = typeof(TavernTimeFormatterFactory).Assembly.GetManifestResourceStream("WhaleDeck.Moment.2.30.1.js")
            ?? throw new InvalidOperationException("TAVERN_TIME_LIBRARY_MISSING");
        using var reader = new StreamReader(stream);
        return Engine.PrepareScript(reader.ReadToEnd(), "moment-2.30.1.js");
    });

    public ITavernTimeFormatter Create(TavernTimeEnvironment environment, CancellationToken token)
    {
        return new Runtime(environment, ValidateEnvironment(environment, token), token);
    }

    public void Validate(TavernTimeEnvironment environment, CancellationToken token) => ValidateEnvironment(environment, token);

    private static TimeZoneInfo ValidateEnvironment(TavernTimeEnvironment environment, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(environment.TimeZoneId) || environment.TimeZoneId.Length > 128 ||
            string.IsNullOrEmpty(environment.Locale) || environment.Locale.Length > 64 ||
            environment.Locale.Any(character => character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
            throw new ArgumentException("TAVERN_TIME_INVALID");
        var id = environment.TimeZoneId;
        if (id[0] == '/' || id[^1] == '/' || id.Contains("//", StringComparison.Ordinal) ||
            !id.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '_' or '+' or '-'))
            throw new ArgumentException("TAVERN_TIME_INVALID");
        TavernDateZone.Get(id);
        // All arithmetic uses the pinned TZDB, including aliases. Jint uses
        // DefaultTimeZone only for the descriptive parenthesis of Date.toString.
        return TimeZoneInfo.TryFindSystemTimeZoneById(id, out var zone) ? zone
            : TimeZoneInfo.CreateCustomTimeZone(id, TimeSpan.Zero, id, id);
    }

    private sealed class FrozenTimeSystem(TimeZoneInfo zone, DateTimeOffset now, CancellationToken token) : ITimeSystem
    {
        public DateTimeOffset GetUtcNow() => now;
        public TimeZoneInfo DefaultTimeZone => zone;
        // Moment's explicit ISO/RFC productions run first. Its native-Date
        // fallback uses the fixed V8 grammar, with no host-current-year defaults.
        public bool TryParse(string date, out long epochMilliseconds) =>
            TavernDateParser.TryParse(date, zone, token, out epochMilliseconds);
        public TimeSpan GetUtcOffset(long epochMilliseconds) => TavernDateZone.GetUtcOffset(epochMilliseconds, zone.Id);
    }

    private sealed class Runtime : ITavernTimeFormatter
    {
        private readonly Engine engine;
        private readonly JsValue format;
        private readonly JsValue offset;
        private readonly JsValue difference;
        private readonly JsValue since;
        private readonly JsValue strictIso;
        private readonly JsValue unixIso;
        private readonly JsValue month;
        private readonly JsValue sinceValue;
        private readonly JsValue stringify;
        private readonly CancellationToken token;
        public string Locale { get; }

        internal Runtime(TavernTimeEnvironment environment, TimeZoneInfo zone, CancellationToken token)
        {
            this.token = token;
            // No CLR exposure, modules, file/network access or evaluation of
            // user code. One primitive-only delegate resolves local wall time.
            // Only the fixed library and expressions
            // below are parsed; every input is a primitive argument.
            engine = Initialize(environment, zone, token);
            try
            {
                var configure = engine.Evaluate("""
                    (requested) => {
                        moment.suppressDeprecationWarnings = true;
                        const names = new Set(moment.locales());
                        let name = requested.toLowerCase().replaceAll('_', '-');
                        while (!names.has(name) && name.includes('-')) name = name.slice(0, name.lastIndexOf('-'));
                        // Preserve Moment's English fallback without loading a
                        // module or looking up arbitrary object properties.
                        if (!names.has(name)) name = 'en';
                        return moment.locale(name);
                    }
                    """);
                Locale = engine.Invoke(configure, environment.Locale).AsString();
                format = engine.Evaluate("(pattern) => moment().format(pattern)");
                offset = engine.Evaluate("(value) => moment().utc().utcOffset(parseInt(value, 10)).format('LT')");
                difference = engine.Evaluate("(first, second) => moment.duration(moment(first).diff(moment(second))).humanize(true)");
                since = engine.Evaluate("(timestamp) => moment.duration(moment().diff(moment(timestamp))).humanize()");
                strictIso = engine.Evaluate("(json) => moment(JSON.parse(json), moment.ISO_8601, true).isValid()");
                unixIso = engine.Evaluate("(milliseconds) => new Date(milliseconds).toISOString()");
                month = engine.Evaluate("(name) => moment().month(name).format('MM')");
                sinceValue = engine.Evaluate("(json) => moment.duration(moment().diff(moment(JSON.parse(json)))).humanize()");
                stringify = engine.Evaluate("(json) => String(JSON.parse(json))");
            }
            catch (Exception error) when (error is MemoryLimitExceededException or StatementsCountOverflowException or TimeoutException)
            {
                engine.Dispose();
                throw new ArgumentException("TAVERN_TIME_LIMIT", error);
            }
            catch
            {
                engine.Dispose();
                throw;
            }
        }

        private static Engine Initialize(TavernTimeEnvironment environment, TimeZoneInfo zone, CancellationToken token)
        {
            // Static parsing is shared once, as before; no caller data enters
            // it. The execution budget starts after this immutable preparation.
            var library = Library.Value;
            token.ThrowIfCancellationRequested();
            if (Volatile.Read(ref libraryMaterialized) == 0)
            {
                if (!InitializationGate.Wait(TimeSpan.FromSeconds(2), token)) throw new ArgumentException("TAVERN_TIME_LIMIT");
                try
                {
                    if (Volatile.Read(ref libraryMaterialized) == 0)
                    {
                        var first = InitializeCore(environment, zone, library, token);
                        Volatile.Write(ref libraryMaterialized, 1);
                        return first;
                    }
                }
                finally { InitializationGate.Release(); }
            }
            return InitializeCore(environment, zone, library, token);
        }

        private static Engine InitializeCore(TavernTimeEnvironment environment, TimeZoneInfo zone, Prepared<Script> library,
            CancellationToken token)
        {
            var started = Stopwatch.StartNew();
            var allocated = GC.GetAllocatedBytesForCurrentThread();
            var budget = TimeSpan.FromSeconds(2);
            for (var attempt = 1; ; attempt++)
            {
                token.ThrowIfCancellationRequested();
                var remaining = budget - started.Elapsed;
                if (remaining <= TimeSpan.Zero || GC.GetAllocatedBytesForCurrentThread() - allocated > 128 * 1024 * 1024)
                    throw new ArgumentException("TAVERN_TIME_LIMIT");
                var candidate = new Engine(options =>
                {
                    options.LimitMemory(128 * 1024 * 1024).MaxStatements(2000000)
                        .TimeoutInterval(remaining).CancellationToken(token);
                    options.TimeSystem = new FrozenTimeSystem(zone, environment.Now, token);
                    options.Culture = CultureInfo.InvariantCulture;
                    options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
                });
                try
                {
                    candidate.SetValue("__whaleDeckWallTime", new Func<double, double>(wall =>
                    {
                        token.ThrowIfCancellationRequested();
                        return double.IsFinite(wall) && Math.Abs(wall) <= 8640000000000000d
                            ? TavernDateZone.ToUtc(wall, zone.Id) : double.NaN;
                    }));
                    // Jint's numeric Date constructor uses a two-pass UTC
                    // estimate, which selects the wrong side of skipped local
                    // times. Resolve numeric local construction with TZDB's
                    // compatible disambiguation before fixed Moment executes.
                    candidate.Execute("""
                        (() => {
                            const NativeDate = globalThis.Date, toUtc = __whaleDeckWallTime;
                            delete globalThis.__whaleDeckWallTime;
                            function Date(...args) {
                                if (!new.target) return NativeDate();
                                return Reflect.construct(NativeDate,
                                    args.length < 2 ? args : [toUtc(NativeDate.UTC(...args))], new.target);
                            }
                            Object.setPrototypeOf(Date, NativeDate);
                            Date.prototype = NativeDate.prototype;
                            Object.defineProperty(Date, 'length', { value: 7 });
                            Object.defineProperty(Date.prototype, 'constructor', { value: Date, writable: true, configurable: true });
                            globalThis.Date = Date;
                        })();
                        """);
                    // Only the fixed embedded library runs here, before any
                    // caller input. Only first AST materialization is serialized.
                    candidate.Execute(library);
                    if (started.Elapsed >= budget || GC.GetAllocatedBytesForCurrentThread() - allocated > 128 * 1024 * 1024)
                        throw new ArgumentException("TAVERN_TIME_LIMIT");
                    return candidate;
                }
                catch (RegexMatchTimeoutException error)
                {
                    candidate.Dispose();
                    // Compilation of a fixed custom-regex literal also uses
                    // Jint's 25ms match budget. Retry only this input-free
                    // initialization, within one shared 2s/128MiB budget.
                    if (attempt >= 3 || started.Elapsed >= budget)
                        throw new ArgumentException("TAVERN_TIME_LIMIT", error);
                }
                catch (Exception error) when (error is MemoryLimitExceededException or StatementsCountOverflowException or TimeoutException)
                {
                    candidate.Dispose();
                    throw new ArgumentException("TAVERN_TIME_LIMIT", error);
                }
                catch { candidate.Dispose(); throw; }
            }
        }

        public string Format(string pattern) => Invoke(format, pattern);
        public string Difference(string first, string second) => Invoke(difference, first, second);
        public string HumanizeSinceIso(string timestamp) => Invoke(since, timestamp);
        public bool? IsStrictIsoValue(string json)
        {
            try { return InvokeValue(strictIso, json).AsBoolean(); }
            catch (JavaScriptException) { return null; }
        }
        public string? TryStringifyValue(string json)
        {
            try { return Invoke(stringify, json); }
            catch (JavaScriptException) { return null; }
        }
        public string CurrentMonthForName(string name) => Invoke(month, name);
        public string? HumanizeSinceValue(string json)
        {
            try { return Invoke(sinceValue, json); }
            catch (JavaScriptException) { return null; }
        }

        public string UnixMillisecondsIso(double milliseconds)
        {
            token.ThrowIfCancellationRequested();
            if (!double.IsFinite(milliseconds) || Math.Abs(milliseconds) > 8640000000000000d)
                throw new ArgumentException("TAVERN_TIME_INVALID");
            return engine.Invoke(unixIso, milliseconds).AsString();
        }

        public string FormatUtcOffset(string value)
        {
            Check(value);
            if (value.Length < 2 || value[0] is not ('+' or '-') || value.AsSpan(1).ContainsAnyExceptInRange('0', '9'))
                throw new ArgumentException("TAVERN_TIME_INVALID");
            return Invoke(offset, value);
        }

        private string Invoke(JsValue function, params string[] values)
        {
            var result = InvokeValue(function, values).AsString();
            Check(result);
            return result;
        }

        private JsValue InvokeValue(JsValue function, params string[] values)
        {
            token.ThrowIfCancellationRequested();
            foreach (var value in values) Check(value);
            try
            {
                return engine.Invoke(function, values.Cast<object>().ToArray());
            }
            catch (Exception error) when (error is MemoryLimitExceededException or StatementsCountOverflowException or TimeoutException)
            {
                throw new ArgumentException("TAVERN_TIME_LIMIT");
            }
        }

        private static void Check(string value)
        {
            if (value is null || value.Length > TavernContext.MaximumBytes || Encoding.UTF8.GetByteCount(value) > TavernContext.MaximumBytes)
                throw new ArgumentException("TAVERN_TIME_LIMIT");
        }

        public void Dispose() => engine.Dispose();
    }
}
