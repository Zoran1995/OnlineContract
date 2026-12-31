using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Store details can only be changed by managers/administrators; the audit user comes from the session.
/// </summary>
public class StoresApiTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public StoresApiTests(WebAppFactory factory) { _factory = factory; }

    private async Task<int> SeedStoreAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var id = (await db.Stores.MaxAsync(s => (int?)s.StoreId) ?? 0) + 100 + Random.Shared.Next(1, 100000);
        db.Stores.Add(new Store { StoreId = id, Name = "Original", CreatedDt = DateTime.Now, UpdatedDt = DateTime.Now, LastModifiedUserId = 2 });
        await db.SaveChangesAsync();
        return id;
    }

    private async Task<Store> ReadStoreAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Stores.AsNoTracking().SingleAsync(s => s.StoreId == id);
    }

    [Fact]
    public async Task Anonymous_CannotUpdateStore()
    {
        var storeId = await SeedStoreAsync();
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PutAsJsonAsync($"/api/stores/{storeId}?userId=124", new { Name = "Hacked" });

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal("Original", (await ReadStoreAsync(storeId)).Name);
    }

    [Theory]
    [InlineData("testuser")]
    [InlineData("worker")]
    public async Task CustomerAndWorker_CannotUpdateStore(string user)
    {
        var storeId = await SeedStoreAsync();
        var client = await TestUsers.LoginAsync(_factory, user);

        var resp = await client.PutAsJsonAsync($"/api/stores/{storeId}", new { Name = "Changed" });

        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Equal("Original", (await ReadStoreAsync(storeId)).Name);
    }

    [Fact]
    public async Task Admin_UpdatesAllFields_AndAuditUserIsTakenFromSession()
    {
        var storeId = await SeedStoreAsync();
        var client = await TestUsers.LoginAsync(_factory, "admin");

        // The same property names the Store Details modal sends (shared.js).
        var resp = await client.PutAsJsonAsync($"/api/stores/{storeId}?userId=999", new
        {
            Name = "Main store",
            Address = "Knez Mihailova 10",
            PhoneNumber = "+381111234567",
            Email = "store@example.com",
            WorkingHours = "Mon-Fri 09:00-20:00"
        });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var store = await ReadStoreAsync(storeId);
        Assert.Equal("Main store", store.Name);
        Assert.Equal("+381111234567", store.PhoneNumber);
        Assert.Equal("Mon-Fri 09:00-20:00", store.WorkingHours);
        Assert.Equal(124, store.LastModifiedUserId);
    }

    [Fact]
    public async Task StoreList_StaysPublic()
    {
        var client = _factory.CreateClientNoRedirect();
        var resp = await client.GetAsync("/api/stores");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }
}
