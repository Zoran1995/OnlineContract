using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Text longer than the database column is rejected with a clear message
/// (on SQL Server it used to fail with a truncation error / generic failure).
/// </summary>
public class FieldLengthValidationTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public FieldLengthValidationTests(WebAppFactory factory) { _factory = factory; }

    private static object ProfilePayload(string code, string firstName, string city = "Belgrade") => new
    {
        Code = code,
        FirstName = firstName,
        LastName = "User",
        Email = $"{code}@example.com",
        PhoneNumber = "+381611111111",
        City = city,
        StreetAddress = "Test street 1",
        PostalCode = "11000",
        Stamp = 0
    };

    [Fact]
    public async Task ProfileUpdate_WithTooLongFirstName_IsRejected_AndProfileUnchanged()
    {
        var (userId, code) = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, code);

        var resp = await client.PutAsJsonAsync("/api/profile", ProfilePayload(code, new string('f', 51)));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)body!["success"]!);
        Assert.Contains("First name must be at most 50 characters", (string?)body["message"]);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("Test", await db.AxUsers.AsNoTracking().Where(u => u.Id == userId).Select(u => u.FirstName).SingleAsync());
    }

    [Fact]
    public async Task ProfileUpdate_AtTheLimit_Succeeds()
    {
        var (_, code) = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, code);

        var resp = await client.PutAsJsonAsync("/api/profile", ProfilePayload(code, new string('f', 50), city: new string('c', 100)));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!, body.ToJsonString());
    }

    [Fact]
    public async Task ProductDetails_VariantSizeTooLong_IsRejected()
    {
        int productId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var p = new Product { Name = "Length test", IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 };
            db.Products.Add(p);
            await db.SaveChangesAsync();
            productId = p.Id;
        }
        var client = await TestUsers.LoginAsync(_factory, "admin");

        var resp = await client.PutAsJsonAsync($"/api/products/{productId}/details", new
        {
            Stamp = 0,
            Variants = new[] { new { Size = new string('x', 21), Color = "Red", Amount = 100m, IsActive = true, QtyStore1 = 1, QtyStore2 = 0 } }
        });
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)body!["success"]!);
        Assert.Contains("Size must be at most 20 characters", (string?)body["message"]);
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db2.ProductVariants.AnyAsync(v => v.ProductId == productId));
    }
}
