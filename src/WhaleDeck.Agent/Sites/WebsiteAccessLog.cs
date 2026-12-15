using System.Globalization;
using System.Text.RegularExpressions;
using WhaleDeck.Application.Sites;

namespace WhaleDeck.Agent.Sites;

// Only accept the fixed site_json format emitted by StaticSiteNginxConfiguration.
// Never forward Docker log lines, stderr, unmatched traffic, or another site's records.
internal static partial class WebsiteAccessLog
{
    [GeneratedRegex("""^(?<utc>[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{7})[0-9]{2}Z \{"site":"(?<id>[0-9a-f]{32})","status":(?<status>[1-5][0-9]{2}),"bytes":(?<bytes>0|[1-9][0-9]{0,13}),"seconds":(?<seconds>0|[1-9][0-9]{0,6})\.(?<ms>[0-9]{3})\}\z""", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();

    internal static IReadOnlyList<WebsiteVisit> Parse(Guid siteId, string output)
    {
        if (siteId == Guid.Empty || output.Length >= 64 * 1024 || output.Length > 0 && output[^1] != '\n')
            throw new InvalidOperationException("WEBSITE_TRAFFIC_INCOMPLETE");
        var expected = siteId.ToString("N");
        var visits = new List<WebsiteVisit>();
        using var lines = new StringReader(output);
        var count = 0;
        while (lines.ReadLine() is { } line)
        {
            if (++count > WebsiteTraffic.LineLimit) throw new InvalidOperationException("WEBSITE_TRAFFIC_INCOMPLETE");
            if (line.Length > 200) continue;
            var match = Pattern().Match(line);
            if (!match.Success || match.Groups["id"].Value != expected) continue;
            if (!DateTimeOffset.TryParseExact(match.Groups["utc"].Value, "yyyy-MM-dd'T'HH:mm:ss.fffffff",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var time)) continue;
            long Field(string name) => long.Parse(match.Groups[name].Value, CultureInfo.InvariantCulture);
            var duration = Field("seconds") * 1000 + Field("ms");
            var bytes = Field("bytes");
            if (duration > int.MaxValue || bytes > WebsiteTraffic.MaximumBodyBytes) continue;
            visits.Add(new(time, (int)Field("status"), bytes, (int)duration));
        }
        return visits;
    }
}
