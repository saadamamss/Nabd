using Nabd.SharedKernel;
using Xunit;

namespace Nabd.ArchTests;

/// <summary>
/// P6 spec 09 S1 — the Prometheus text exposition format, pinned before any host exposes it.
///
/// A scrape is a parser on the other side: a dot in a name, an unescaped quote in a label or a
/// duplicated series turns the whole payload into a 400 and every metric on the host disappears.
/// These facts are the wire contract, not the counters (the counters have their own facts in the
/// isolation suite). Pure: no DI, no DB, no sockets, no clock.
/// </summary>
public sealed class MetricsTextTests
{
    [Fact]
    public void a_family_renders_one_help_and_one_type_for_all_its_series()
    {
        var text = PrometheusText.Render(
        [
            new MetricSample("rules_evaluated_total", MetricKind.Counter, "Readings evaluated.", 7,
                new Dictionary<string, string> { ["tenant"] = "t1" }),
            new MetricSample("rules_evaluated_total", MetricKind.Counter, "Readings evaluated.", 9,
                new Dictionary<string, string> { ["tenant"] = "t2" }),
        ]);

        Assert.Equal(
            "# HELP rules_evaluated_total Readings evaluated.\n"
            + "# TYPE rules_evaluated_total counter\n"
            + "rules_evaluated_total{tenant=\"t1\"} 7\n"
            + "rules_evaluated_total{tenant=\"t2\"} 9\n",
            text);
    }

    [Fact]
    public void families_are_emitted_in_name_order_so_the_payload_is_deterministic()
    {
        var text = PrometheusText.Render(
        [
            new MetricSample("z_total", MetricKind.Counter, "Z.", 1),
            new MetricSample("a_total", MetricKind.Counter, "A.", 2),
        ]);

        Assert.True(
            text.IndexOf("# HELP a_total", StringComparison.Ordinal)
            < text.IndexOf("# HELP z_total", StringComparison.Ordinal),
            "a_total must precede z_total:\n" + text);
    }

    [Fact]
    public void label_values_escape_backslash_quote_and_newline()
    {
        var text = PrometheusText.Render(
        [
            new MetricSample("ingestion_rejected_total", MetricKind.Counter, "Rejections.", 1,
                new Dictionary<string, string> { ["code"] = "a\\b\"c\nd" }),
        ]);

        Assert.Contains(
            "ingestion_rejected_total{code=\"a\\\\b\\\"c\\nd\"} 1",
            text,
            StringComparison.Ordinal);
    }

    [Fact]
    public void labels_are_sorted_by_name()
    {
        var text = PrometheusText.Render(
        [
            new MetricSample("x_total", MetricKind.Counter, "X.", 1,
                new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" }),
        ]);

        Assert.Contains("x_total{a=\"1\",b=\"2\"} 1", text, StringComparison.Ordinal);
    }

    [Fact]
    public void a_dot_in_a_metric_name_is_rejected()
    {
        // plan/06 §11 writes rules.evaluated_total — legal in prose, illegal on the wire.
        var ex = Assert.Throws<ArgumentException>(() => PrometheusText.Render(
        [
            new MetricSample("rules.evaluated_total", MetricKind.Counter, "Dotted.", 1),
        ]));

        Assert.Contains("rules.evaluated_total", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void a_counter_must_end_with_total()
    {
        var ex = Assert.Throws<ArgumentException>(() => PrometheusText.Render(
        [
            new MetricSample("rules_evaluated", MetricKind.Counter, "No suffix.", 1),
        ]));

        Assert.Contains("_total", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void one_family_cannot_mix_counter_and_gauge()
    {
        Assert.Throws<ArgumentException>(() => PrometheusText.Render(
        [
            new MetricSample("thing_total", MetricKind.Counter, "Same help.", 1),
            new MetricSample("thing_total", MetricKind.Gauge, "Same help.", 2),
        ]));
    }

    [Fact]
    public void a_duplicate_series_is_rejected_rather_than_emitted_twice()
    {
        Assert.Throws<ArgumentException>(() => PrometheusText.Render(
        [
            new MetricSample("x_total", MetricKind.Counter, "X.", 1),
            new MetricSample("x_total", MetricKind.Counter, "X.", 2),
        ]));
    }

    [Fact]
    public void an_empty_snapshot_renders_an_empty_payload()
    {
        Assert.Equal(string.Empty, PrometheusText.Render([]));
    }

    [Fact]
    public void values_are_formatted_invariant_without_a_trailing_zero()
    {
        Assert.Contains("a_total 42\n", PrometheusText.Render(
            [new MetricSample("a_total", MetricKind.Counter, "A.", 42)]), StringComparison.Ordinal);
        Assert.Contains("b_ratio 1.5\n", PrometheusText.Render(
            [new MetricSample("b_ratio", MetricKind.Gauge, "B.", 1.5)]), StringComparison.Ordinal);
    }

    [Fact]
    public void help_is_a_single_line_and_escaped()
    {
        var text = PrometheusText.Render(
        [
            new MetricSample("a_total", MetricKind.Counter, "line one\nline two", 1),
        ]);

        Assert.Contains("# HELP a_total line one\\nline two\n", text, StringComparison.Ordinal);
    }

    [Fact]
    public void non_finite_values_are_rejected()
    {
        Assert.Throws<ArgumentException>(() => PrometheusText.Render(
            [new MetricSample("a_total", MetricKind.Counter, "A.", double.NaN)]));
        Assert.Throws<ArgumentException>(() => PrometheusText.Render(
            [new MetricSample("b_ratio", MetricKind.Gauge, "B.", double.PositiveInfinity)]));
    }

    [Fact]
    public void the_content_type_is_the_0_0_4_text_format()
    {
        Assert.Equal("text/plain; version=0.0.4; charset=utf-8", PrometheusText.ContentType);
    }
}
