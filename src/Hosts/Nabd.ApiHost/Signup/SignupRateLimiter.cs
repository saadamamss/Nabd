namespace Nabd.ApiHost.Signup;

using System.Collections.Concurrent;

/// <summary>
/// P7 spec 01 S2 — the per-address window in front of the one anonymous door that
/// hashes a password and writes three rows. A sliding window, not a bucket that
/// resets on the hour: a refused caller is told to wait exactly until its oldest
/// attempt ages out, and a caller who waited cannot spend a fresh quota twice in
/// one instant.
///
/// Honest limitations, named rather than hidden: this lives in the process, so a
/// restart forgets it and a second instance would keep its own count. The real
/// answer at scale is a shared store or the reverse proxy, and both are
/// infrastructure work the 2026-12-05 ruling blocks. A limit of zero disables it.
///
/// Bounded memory: one small bucket per address seen inside the window; an idle
/// address's bucket empties on its next attempt but is otherwise only reclaimed
/// with the process. That is acceptable for a founder-led pilot and would not be
/// for an internet-scale door.
/// </summary>
public sealed class SignupRateLimiter(int limitPerHour = 10, TimeProvider? clock = null)
{
    private static readonly TimeSpan Window = TimeSpan.FromHours(1);

    private readonly int _limit = limitPerHour;
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Bucket> _buckets = new(StringComparer.Ordinal);

    /// <summary>
    /// Counts one attempt for <paramref name="key"/>. On refusal, <paramref name="retryAfterSeconds"/>
    /// is the whole seconds until the oldest attempt leaves the window (at least 1).
    /// </summary>
    public bool TryConsume(string key, out int retryAfterSeconds)
    {
        retryAfterSeconds = 0;
        if (_limit <= 0) return true;

        var now = _clock.GetUtcNow();
        var bucket = _buckets.GetOrAdd(key, static _ => new Bucket());

        lock (bucket)
        {
            while (bucket.Attempts.Count > 0 && now - bucket.Attempts.Peek() >= Window)
            {
                bucket.Attempts.Dequeue();
            }

            if (bucket.Attempts.Count >= _limit)
            {
                var remaining = Window - (now - bucket.Attempts.Peek());
                retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(remaining.TotalSeconds));
                return false;
            }

            bucket.Attempts.Enqueue(now);
            return true;
        }
    }

    private sealed class Bucket
    {
        public Queue<DateTimeOffset> Attempts { get; } = new();
    }
}
