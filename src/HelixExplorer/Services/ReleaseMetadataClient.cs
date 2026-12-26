using System.Net;

namespace HelixExplorer.Services;

/// <summary>
/// Shares release metadata across windows to preserve GitHub's unauthenticated API allowance.
/// </summary>
internal sealed class ReleaseMetadataClient(HttpClient client, Func<DateTimeOffset>? utcNow = null)
{
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<string, (DateTimeOffset Expires, HttpStatusCode Status, string Json)> _cache = new();
    private readonly Func<DateTimeOffset> _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);

    public async Task<(HttpStatusCode Status, string Json)> GetAsync(string url)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(url, out var cached) && cached.Expires > _utcNow())
                return (cached.Status, cached.Json);

            using var response = await client.GetAsync(url).ConfigureAwait(false);
            var json = response.IsSuccessStatusCode
                ? await response.Content.ReadAsStringAsync().ConfigureAwait(false) : string.Empty;
            var now = _utcNow();
            var expiry = now.AddMinutes(5);
            if (response.Headers.RetryAfter?.Date is { } retryDate && retryDate > expiry)
                expiry = retryDate;
            if (response.Headers.RetryAfter?.Delta is { } retryDelay && now.Add(retryDelay) > expiry)
                expiry = now.Add(retryDelay);

            if (response.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.TooManyRequests
                && response.Headers.TryGetValues("X-RateLimit-Reset", out var resetValues)
                && long.TryParse(resetValues.FirstOrDefault(), out var resetSeconds)
                && resetSeconds >= 0 && resetSeconds <= 253402300799)
            {
                var reset = DateTimeOffset.FromUnixTimeSeconds(resetSeconds);
                if (reset > expiry)
                    expiry = reset;
            }

            _cache[url] = (expiry, response.StatusCode, json);
            return (response.StatusCode, json);
        }
        finally
        {
            _gate.Release();
        }
    }
}
