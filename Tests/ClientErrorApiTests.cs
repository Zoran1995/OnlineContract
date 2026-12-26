using System.Net;
using System.Net.Http.Json;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// The browser scripts report errors to /api/log-client-error; the endpoint had been lost in the controller migration.
/// </summary>
public class ClientErrorApiTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public ClientErrorApiTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task ClientError_IsAccepted_ForAnonymousAndSignedInUsers()
    {
        var anon = _factory.CreateClientNoRedirect();
        var anonResp = await anon.PostAsJsonAsync("/api/log-client-error", new { description = "Failed to save store changes", stackTrace = "HTTP 500", userId = 124 });
        Assert.Equal(HttpStatusCode.OK, anonResp.StatusCode);

        var signedIn = await TestUsers.LoginAsync(_factory, "admin");
        var resp = await signedIn.PostAsJsonAsync("/api/log-client-error", new { description = "Export failed", stackTrace = new string('x', 20000), eventTypeOverride = "warning" });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task ClientError_WithoutDescription_Returns400()
    {
        var client = _factory.CreateClientNoRedirect();
        var resp = await client.PostAsJsonAsync("/api/log-client-error", new { description = "  ", stackTrace = "x" });
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }
}

/// <summary>
/// Separate fixture: the rate limit is kept in the app's memory cache, so exhausting it must not affect other tests.
/// </summary>
public class ClientErrorRateLimitTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public ClientErrorRateLimitTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task ClientError_IsRateLimitedPerClient()
    {
        var client = _factory.CreateClientNoRedirect();
        for (var i = 0; i < 30; i++)
        {
            var ok = await client.PostAsJsonAsync("/api/log-client-error", new { description = $"error {i}" });
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        var limited = await client.PostAsJsonAsync("/api/log-client-error", new { description = "one too many" });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
    }
}
