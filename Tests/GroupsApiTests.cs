using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace OnlineContract.Tests;

public class GroupsApiTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public GroupsApiTests(WebAppFactory factory) { _factory = factory; }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(0, -5)]
    public async Task InvalidPaging_ReturnsFirstPage_InsteadOfBrokenTotals(int page, int pageSize)
    {
        await TestUsers.CreateAsync(_factory, 6, isGroup: true);
        var client = await TestUsers.LoginAsync(_factory, "admin");

        var resp = await client.GetAsync($"/api/groups?page={page}&pageSize={pageSize}");
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.InRange(body!["items"]!.AsArray().Count, 1, 10);
        Assert.True((int)body["totalPages"]! >= 1);
    }

    [Fact]
    public async Task LargePageSize_UsedByUsersPage_StillReturnsAllGroups()
    {
        await TestUsers.CreateAsync(_factory, 6, isGroup: true);
        var client = await TestUsers.LoginAsync(_factory, "admin");

        var body = await client.GetFromJsonAsync<JsonObject>("/api/groups?page=1&pageSize=1000");

        Assert.Equal((int)body!["totalCount"]!, body["items"]!.AsArray().Count);
        Assert.Equal(1, (int)body["totalPages"]!);
    }
}
