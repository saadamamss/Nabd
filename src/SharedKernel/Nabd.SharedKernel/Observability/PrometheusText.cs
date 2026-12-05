namespace Nabd.SharedKernel;

using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

/// <summary>
/// P6 spec 09 S1 — the Prometheus text exposition format (version 0.0.4).
///
/// Pure on purpose: the host reads its own counters and hands over samples; this type only
/// decides bytes. A scraper is a parser on the other side, so a dot in a name, an unescaped
/// quote in a label or a duplicated series invalidates the WHOLE payload — every fact in
/// <c>MetricsTextTests</c> is one of those failure modes, not decoration.
/// </summary>
public static class PrometheusText
{
    /// <summary>What a scraper expects for format 0.0.4.</summary>
    public const string ContentType = "text/plain; version=0.0.4; charset=utf-8";

    private static readonly Regex MetricName =
        new("^[a-zA-Z_:][a-zA-Z0-9_:]*$", RegexOptions.CultureInvariant);

    private static readonly Regex LabelName =
        new("^[a-zA-Z_][a-zA-Z0-9_]*$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Render one snapshot. Families are sorted by name; series by their rendered label set;
    /// each family gets exactly one HELP and one TYPE. An empty snapshot is an empty payload
    /// (no dangling headers).
    /// </summary>
    public static string Render(IEnumerable<MetricSample> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        var families = new SortedDictionary<string, Family>(StringComparer.Ordinal);
        foreach (var sample in samples)
        {
            Validate(sample);

            if (!families.TryGetValue(sample.Name, out var family))
            {
                family = new Family(sample.Kind, sample.Help);
                families.Add(sample.Name, family);
            }
            else if (family.Kind != sample.Kind ||
                     !string.Equals(family.Help, sample.Help, StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"metric family '{sample.Name}' mixes kind or help values", nameof(samples));
            }

            var labels = RenderLabels(sample.Labels);
            var line = $"{sample.Name}{labels} {FormatValue(sample.Value)}";
            if (!family.Series.TryAdd(labels, line))
                throw new ArgumentException(
                    $"duplicate series for metric '{sample.Name}' (labels: '{labels}')", nameof(samples));
        }

        if (families.Count == 0) return string.Empty;

        var text = new StringBuilder();
        foreach (var (name, family) in families)
        {
            text.Append("# HELP ").Append(name).Append(' ').Append(EscapeHelp(family.Help)).Append('\n');
            text.Append("# TYPE ").Append(name).Append(' ').Append(KindName(family.Kind)).Append('\n');
            foreach (var series in family.Series.Values)
                text.Append(series).Append('\n');
        }

        return text.ToString();
    }

    private static void Validate(MetricSample sample)
    {
        ArgumentNullException.ThrowIfNull(sample);

        if (!MetricName.IsMatch(sample.Name))
            throw new ArgumentException(
                $"'{sample.Name}' is not a legal Prometheus metric name "
                + "(no dots; [a-zA-Z_:][a-zA-Z0-9_:]*)",
                nameof(sample));

        if (sample.Kind == MetricKind.Counter && !sample.Name.EndsWith("_total", StringComparison.Ordinal))
            throw new ArgumentException(
                $"counter '{sample.Name}' must end with '_total'", nameof(sample));

        if (double.IsNaN(sample.Value) || double.IsInfinity(sample.Value))
            throw new ArgumentException(
                $"metric '{sample.Name}' has a non-finite value", nameof(sample));

        if (sample.Help is null)
            throw new ArgumentException(
                $"metric '{sample.Name}' has no help text", nameof(sample));
    }

    private static string RenderLabels(IReadOnlyDictionary<string, string>? labels)
    {
        if (labels is null || labels.Count == 0) return string.Empty;

        var text = new StringBuilder("{");
        var first = true;
        foreach (var (key, value) in labels.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (!LabelName.IsMatch(key))
                throw new ArgumentException(
                    $"'{key}' is not a legal Prometheus label name", nameof(labels));

            if (!first) text.Append(',');
            first = false;
            text.Append(key).Append("=\"").Append(EscapeLabel(value)).Append('"');
        }

        return text.Append('}').ToString();
    }

    private static string EscapeLabel(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
             .Replace("\"", "\\\"", StringComparison.Ordinal)
             .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string EscapeHelp(string help) =>
        help.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);

    private static string KindName(MetricKind kind) => kind switch
    {
        MetricKind.Counter => "counter",
        MetricKind.Gauge => "gauge",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "unknown metric kind"),
    };

    private static string FormatValue(double value)
    {
        if (value == Math.Truncate(value) && Math.Abs(value) < 1e15)
            return ((long)value).ToString(CultureInfo.InvariantCulture);

        return value.ToString("R", CultureInfo.InvariantCulture);
    }

    private sealed class Family(MetricKind kind, string help)
    {
        public MetricKind Kind { get; } = kind;
        public string Help { get; } = help;
        public SortedDictionary<string, string> Series { get; } = new(StringComparer.Ordinal);
    }
}

/// <summary>Counter or gauge — the only two shapes this endpoint emits.</summary>
public enum MetricKind
{
    Counter,
    Gauge,
}

/// <summary>
/// One series in a snapshot. <paramref name="Name"/> is the WIRE name (underscores, no dots);
/// <paramref name="Help"/> is single-line prose; <paramref name="Labels"/> is optional and is
/// sorted by the renderer, so callers may pass a dictionary in any order.
/// </summary>
public sealed record MetricSample(
    string Name,
    MetricKind Kind,
    string Help,
    double Value,
    IReadOnlyDictionary<string, string>? Labels = null);
