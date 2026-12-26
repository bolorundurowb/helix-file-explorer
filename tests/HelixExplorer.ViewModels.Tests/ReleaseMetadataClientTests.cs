using System.Net;
using System.Net.Http.Headers;
using HelixExplorer.Services;

namespace HelixExplorer.ViewModels.Tests;

public sealed class ReleaseMetadataClientTests
{
    private const string ReleaseUrl = "https://example.test/releases/latest";

    [Fact]
    public async Task GetAsync_shouldShareCachedMetadataUntilItExpires()
    {
        var now = DateTimeOffset.UtcNow;
        using var handler = new CountingHandler(() => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("release")
        });
        using var http = new HttpClient(handler);
        var client = new ReleaseMetadataClient(http, () => now);

        var first = await client.GetAsync(ReleaseUrl);
        var cached = await client.GetAsync(ReleaseUrl);
        now = now.AddMinutes(6);
        var refreshed = await client.GetAsync(ReleaseUrl);

        first.Json.Must().Be("release");
        cached.Must().Be(first);
        refreshed.Must().Be(first);
        handler.Requests.Must().Be(2);
    }

    [Theory]
    [InlineData("date")]
    [InlineData("delta")]
    [InlineData("reset")]
    public async Task GetAsync_shouldRespectGitHubRetryHeaders(string header)
    {
        var now = DateTimeOffset.FromUnixTimeSeconds(2_000_000_000);
        var retryAt = now.AddMinutes(15);
        using var handler = new CountingHandler(() =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            switch (header)
            {
                case "date":
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt);
                    break;
                case "delta":
                    response.Headers.RetryAfter = new RetryConditionHeaderValue(retryAt - now);
                    break;
                case "reset":
                    response.Headers.Add("X-RateLimit-Reset", retryAt.ToUnixTimeSeconds().ToString());
                    break;
            }

            return response;
        });
        using var http = new HttpClient(handler);
        var client = new ReleaseMetadataClient(http, () => now);

        var first = await client.GetAsync(ReleaseUrl);
        now = now.AddMinutes(10);
        var cached = await client.GetAsync(ReleaseUrl);

        first.Status.Must().Be(HttpStatusCode.TooManyRequests);
        cached.Must().Be(first);
        handler.Requests.Must().Be(1);
    }

    private sealed class CountingHandler(Func<HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(response());
        }
    }
}
