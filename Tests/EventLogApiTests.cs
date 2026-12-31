using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Event log access (managers/admins only), paging validation and export filtering.
/// </summary>
public class EventLogApiTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public EventLogApiTests(WebAppFactory factory) { _factory = factory; }

    private async Task SeedEventsAsync(params (int UserId, string Description)[] events)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        foreach (var (userId, description) in events)
            db.EventLogs.Add(new EventLog { EventTypeId = 2, InputDt = DateTime.Now, Description = description, UserId = userId, Stamp = 0 });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("testuser")]
    [InlineData("worker")]
    public async Task CustomerAndWorker_CannotReadOrExportEventLog(string user)
    {
        var client = await TestUsers.LoginAsync(_factory, user);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/event-log?userId=0&type=0&page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/event-log/export?userId=0&type=0")).StatusCode);
    }

    [Fact]
    public async Task Anonymous_GetsUnauthorized()
    {
        var client = _factory.CreateClientNoRedirect();
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/event-log?page=1&pageSize=10")).StatusCode);
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(-3, -5)]
    public async Task InvalidPaging_IsNormalized_InsteadOfBreakingTheGrid(int page, int pageSize)
    {
        await SeedEventsAsync((124, "paging-check"));
        var client = await TestUsers.LoginAsync(_factory, "admin");

        var resp = await client.GetAsync($"/api/event-log?userId=0&type=0&page={page}&pageSize={pageSize}");
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var items = body!["items"]!.AsArray();
        Assert.InRange(items.Count, 1, 10);
        Assert.True((int)body["totalPages"]! >= 1);
    }

    [Fact]
    public async Task Export_AppliesUserFilter()
    {
        var marker = Guid.NewGuid().ToString("N");
        await SeedEventsAsync((123, $"export-{marker}-customer"), (124, $"export-{marker}-admin"));
        var client = await TestUsers.LoginAsync(_factory, "admin");

        var csv = await client.GetStringAsync("/api/event-log/export?userId=123&type=0");

        Assert.Contains($"export-{marker}-customer", csv);
        Assert.DoesNotContain($"export-{marker}-admin", csv);
    }
}
