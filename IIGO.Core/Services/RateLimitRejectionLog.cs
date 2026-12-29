using System.Collections.Concurrent;

namespace IIGO.Services
{
    /// <summary>
    /// Decides which requests turned away by the rate limiter get logged: the first from each address in a minute.
    /// Without it a flood of rejected requests would write a log line and an audit entry each, which is the
    /// load the limiter is there to prevent, and would bury everything else in the audit log.
    /// </summary>
    internal sealed class RateLimitRejectionLog
    {
        // The same length as the limiter's own windows
        static readonly long WindowMilliseconds = (long)TimeSpan.FromMinutes(1).TotalMilliseconds;

        // Addresses remembered at once. A flood from more addresses than this logs this many a minute and no more.
        const int MaxEntries = 1000;

        readonly ConcurrentDictionary<string, long> lastLogged = new();

        /// <summary>
        /// True when a rejection for <paramref name="key"/> (the limit and the address) hasn't been logged in the last minute
        /// </summary>
        public bool ShouldLog(string key) => ShouldLog(key, Environment.TickCount64);

        internal bool ShouldLog(string key, long now)
        {
            while (true)
            {
                if (lastLogged.TryGetValue(key, out var last))
                {
                    if (now - last < WindowMilliseconds)
                        return false;
                    if (lastLogged.TryUpdate(key, now, last))
                        return true;
                }
                else
                {
                    if (lastLogged.Count >= MaxEntries)
                    {
                        foreach (var entry in lastLogged)
                        {
                            if (now - entry.Value >= WindowMilliseconds)
                                lastLogged.TryRemove(entry);
                        }
                        if (lastLogged.Count >= MaxEntries)
                            return false;
                    }
                    if (lastLogged.TryAdd(key, now))
                        return true;
                }
            }
        }
    }
}
