using System.Globalization;
using System.Text;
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
        token.ThrowIfCancellationRequested();
        if (environment.TimeZoneId is null || environment.TimeZoneId.Length > 128 ||
            !Zones.Value.TryGetValue(environment.TimeZoneId, out var zone) ||
            string.IsNullOrEmpty(environment.Locale) || environment.Locale.Length > 64 ||
            environment.Locale.Any(character => character is not (>= 'a' and <= 'z' or >= 'A' and <= 'Z' or >= '0' and <= '9' or '-' or '_')))
            throw new ArgumentException("TAVERN_TIME_INVALID");
        return new Runtime(environment, zone, token);
    }

    private sealed class FrozenTimeSystem(TimeZoneInfo zone, DateTimeOffset now) : ITimeSystem
    {
        private readonly DefaultTimeSystem original = new(zone, CultureInfo.InvariantCulture);
        public DateTimeOffset GetUtcNow() => now;
        public TimeZoneInfo DefaultTimeZone => zone;
        public bool TryParse(string date, out long epochMilliseconds) => original.TryParse(date, out epochMilliseconds);
        public TimeSpan GetUtcOffset(long epochMilliseconds) => original.GetUtcOffset(epochMilliseconds);
    }

    private sealed class Runtime : ITavernTimeFormatter
    {
        private readonly Engine engine;
        private readonly JsValue format;
        private readonly JsValue offset;
        private readonly JsValue difference;
        private readonly JsValue since;
        private readonly CancellationToken token;
        public string Locale { get; }

        internal Runtime(TavernTimeEnvironment environment, TimeZoneInfo zone, CancellationToken token)
        {
            this.token = token;
            // No CLR exposure, host delegates, modules, file/network access or
            // evaluation of user code. Only the fixed library and expressions
            // below are parsed; every input is a primitive argument.
            engine = new Engine(options =>
            {
                options.LimitMemory(128 * 1024 * 1024).MaxStatements(2000000)
                    .TimeoutInterval(TimeSpan.FromSeconds(2)).CancellationToken(token);
                options.TimeSystem = new FrozenTimeSystem(zone, environment.Now);
                options.Culture = CultureInfo.InvariantCulture;
                options.Constraints.RegexTimeout = TimeSpan.FromMilliseconds(25);
            });
            try
            {
                engine.Execute(Library.Value);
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
            }
            catch
            {
                engine.Dispose();
                throw;
            }
        }

        public string Format(string pattern) => Invoke(format, pattern);
        public string Difference(string first, string second) => Invoke(difference, first, second);
        public string HumanizeSinceIso(string timestamp) => Invoke(since, timestamp);

        public string FormatUtcOffset(string value)
        {
            Check(value);
            if (value.Length < 2 || value[0] is not ('+' or '-') || value.AsSpan(1).ContainsAnyExceptInRange('0', '9'))
                throw new ArgumentException("TAVERN_TIME_INVALID");
            return Invoke(offset, value);
        }

        private string Invoke(JsValue function, params string[] values)
        {
            token.ThrowIfCancellationRequested();
            foreach (var value in values) Check(value);
            try
            {
                var result = engine.Invoke(function, values.Cast<object>().ToArray()).AsString();
                Check(result);
                return result;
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
