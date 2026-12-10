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

    private static readonly Lazy<IReadOnlyDictionary<string, TimeZoneInfo>> Zones = new(() =>
    {
        var values = TimeZoneInfo.GetSystemTimeZones().ToDictionary(zone => zone.Id, StringComparer.Ordinal);
        values["UTC"] = TimeZoneInfo.Utc;
        return values;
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
        if (Zones.Value.TryGetValue(environment.TimeZoneId, out var zone)) return zone;
        // Browsers can report valid IANA aliases absent from zone.tab. Restrict
        // the identifier shape before asking the system timezone registry.
        var id = environment.TimeZoneId;
        if (id[0] != '/' && id[^1] != '/' && !id.Contains("//", StringComparison.Ordinal) &&
            id.All(character => char.IsAsciiLetterOrDigit(character) || character is '/' or '_' or '+' or '-') &&
            TimeZoneInfo.TryFindSystemTimeZoneById(id, out zone)) return zone;
        throw new ArgumentException("TAVERN_TIME_INVALID");
    }

    private sealed class FrozenTimeSystem(TimeZoneInfo zone, DateTimeOffset now) : ITimeSystem
    {
        private readonly DefaultTimeSystem original = new(zone, CultureInfo.InvariantCulture);
        public DateTimeOffset GetUtcNow() => now;
        public TimeZoneInfo DefaultTimeZone => zone;
        public bool TryParse(string date, out long epochMilliseconds)
        {
            // Moment's ISO/RFC paths run before this native-Date fallback.
            // Preserve the pinned evaluator's legacy short-number convention.
            var value = date.AsSpan().Trim();
            if (value.Length is > 0 and < 4 && !value.ContainsAnyExceptInRange('0', '9') &&
                int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number))
            {
                var year = number >= 100 ? number : number >= 50 ? 1900 + number : number >= 32 ? 2000 + number : number == 0 ? 2000 : 2001;
                var month = number is >= 1 and <= 12 ? number : 1;
                if (number is >= 13 and <= 31) { epochMilliseconds = long.MinValue; return false; }
                return original.TryParse(string.Create(CultureInfo.InvariantCulture, $"{month:00}/01/{year:0000} 00:00:00"), out epochMilliseconds);
            }
            // A padded/commented date falls through to the legacy local-date
            // parser, rather than the exact ISO date-only UTC production.
            var comment = value.IndexOf('(');
            var plain = (comment < 0 ? value : value[..comment]).Trim();
            if (plain.Length == 10 && plain[4] == '-' && plain[7] == '-' &&
                !plain[..4].ContainsAnyExceptInRange('0', '9') && !plain.Slice(5, 2).ContainsAnyExceptInRange('0', '9') &&
                !plain.Slice(8, 2).ContainsAnyExceptInRange('0', '9') &&
                (comment >= 0 || value.Length != date.Length))
                return original.TryParse($"{plain.Slice(5, 2)}/{plain.Slice(8, 2)}/{plain[..4]} 00:00:00", out epochMilliseconds);
            // Avoid the general MIME fallback dropping a time beside GMT+HHMM.
            var gmt = date.IndexOf(" GMT", StringComparison.OrdinalIgnoreCase);
            if (gmt >= 0 && gmt + 4 < date.Length && date[gmt + 4] is '+' or '-' &&
                DateTimeOffset.TryParse(date.Remove(gmt + 1, 3), CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces, out var offsetDate))
            {
                epochMilliseconds = offsetDate.ToUnixTimeMilliseconds();
                return true;
            }
            return original.TryParse(date, out epochMilliseconds);
        }
        public TimeSpan GetUtcOffset(long epochMilliseconds) => original.GetUtcOffset(epochMilliseconds);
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
            // No CLR exposure, host delegates, modules, file/network access or
            // evaluation of user code. Only the fixed library and expressions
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
                    options.TimeSystem = new FrozenTimeSystem(zone, environment.Now);
                    options.Culture = CultureInfo.InvariantCulture;
                    options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
                });
                try
                {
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
