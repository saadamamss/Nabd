namespace Nabd.ApiHost.Errors;

using System.Globalization;
using Nabd.ApiHost.Observability;

/// <summary>
/// P6 spec 12 S2 — a server-side dependency timeout is a predictable outcome, not an
/// internal error. The rooms keep throwing (plan/03 §8: exceptions only at boundaries);
/// the boundary is where the exception becomes a status.
///
/// The classifier walks the inner chain for a <see cref="TimeoutException"/> instead of
/// naming Npgsql's wrapper type, so the rule does not depend on the driver's exception
/// shape — Npgsql 10.0.3 wraps a command timeout, and a future driver version may not.
/// A caller who went away is not a timeout: <c>RequestAborted</c> wins before the walk.
/// </summary>
public static class UpstreamTimeouts
{
    /// <summary>The wire code; the web table maps it in S3 (excluded here).</summary>
    public const string Code = "server:timeout";

    public const int RetryAfterSeconds = 5;

    public static bool IsUpstreamTimeout(Exception? exception, CancellationToken requestAborted)
    {
        if (requestAborted.IsCancellationRequested) return false;

        for (var e = exception; e is not null; e = e.InnerException)
            if (e is TimeoutException) return true;

        return false;
    }
}

/// <summary>
/// The boundary rule: one 503 + a machine code + a retry hint for any dependency timeout,
/// and the untouched default for everything else (a real bug stays a 500 / the dev page).
/// </summary>
public sealed class TimeoutMiddleware(RequestDelegate next, HttpMetrics metrics)
{
    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await next(context);
        }
        catch (Exception ex) when (UpstreamTimeouts.IsUpstreamTimeout(ex, context.RequestAborted))
        {
            if (context.Response.HasStarted) throw;

            // P6 spec 09 S2: the only place that knows a timeout became a 503.
            metrics.RecordTimeout();

            context.Response.Clear();
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            context.Response.Headers.RetryAfter =
                UpstreamTimeouts.RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            await context.Response.WriteAsJsonAsync(new { code = UpstreamTimeouts.Code });
        }
    }
}
