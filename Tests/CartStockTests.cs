using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Stock checks when adding to the signed-in user's cart (draft contract) and during checkout merge.
/// Each test uses its own product/variant and customer, because the test database is shared.
/// </summary>
public class CartStockTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public CartStockTests(WebAppFactory factory) { _factory = factory; }

    private async Task<int> SeedVariantAsync(int stock)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var product = new Product { Name = "Stock test " + Guid.NewGuid().ToString("N")[..6], IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 };
        db.Products.Add(product);
        await db.SaveChangesAsync();
        var variant = new ProductVariant { ProductId = product.Id, Size = "S", Color = "Green", Amount = 1000m, IsActive = true, IsDeleted = false };
        db.ProductVariants.Add(variant);
        await db.SaveChangesAsync();
        db.ProductInventories.Add(new ProductInventory { ProductVariantId = variant.Id, StoreId = 1, QtyOnHand = stock, IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 });
        await db.SaveChangesAsync();
        return variant.Id;
    }

    private async Task<int> CartQuantityAsync(int userId, int variantId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await (from d in db.ContractDets
                      join c in db.Contracts on d.ContractId equals c.Id
                      where c.InputUserId == userId && c.ContractState == ContractState.Draft && c.IsActive && !c.IsDeleted
                            && d.ProductVariantId == variantId && d.IsActive && !d.IsDeleted
                      select (int?)d.Quantity).SumAsync() ?? 0;
    }

    [Fact]
    public async Task RepeatedAdds_CannotExceedAvailableStock()
    {
        var variantId = await SeedVariantAsync(stock: 3);
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);

        var first = await client.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 2 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await client.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 2 });
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        var error = await second.Content.ReadFromJsonAsync<JsonObject>();
        Assert.Contains("Insufficient stock: requested 4 (2 already in your cart), available 3", (string?)error!["message"]);
        Assert.Equal(2, await CartQuantityAsync(customer.Id, variantId));

        var third = await client.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 1 });
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.Equal(3, await CartQuantityAsync(customer.Id, variantId));
    }

    [Fact]
    public async Task SingleAddAboveStock_IsRejected()
    {
        var variantId = await SeedVariantAsync(stock: 3);
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);

        var resp = await client.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 4 });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        Assert.Equal(0, await CartQuantityAsync(customer.Id, variantId));
    }

    [Fact]
    public async Task OutOfStockItem_CanStillBeAdded_WithWarning()
    {
        // Intended behavior (also for the anonymous cart): the item is kept in the cart with a warning,
        // and save/submit reject the order until stock is available.
        var variantId = await SeedVariantAsync(stock: 0);
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);

        var resp = await client.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 1 });
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("Product is currently unavailable.", (string?)body!["warning"]);
        Assert.Equal(1, await CartQuantityAsync(customer.Id, variantId));
    }

    [Fact]
    public async Task Checkout_WhenMergedQuantityWouldExceedStock_RedirectsWithoutError_AndKeepsAnonymousCart()
    {
        var variantId = await SeedVariantAsync(stock: 3);
        var customer = await TestUsers.CreateAsync(_factory, 5);

        // The signed-in cart already holds 2 of the variant.
        var userClient = await TestUsers.LoginAsync(_factory, customer.Code);
        Assert.Equal(HttpStatusCode.OK, (await userClient.PostAsJsonAsync("/api/cart/items", new { ProductVariantId = variantId, Quantity = 2 })).StatusCode);

        // A guest cart with 2 more of the same variant (2 + 2 > 3).
        var anon = _factory.CreateClientNoRedirect();
        var add = await anon.PostAsJsonAsync("/api/anon-cart/items", new { ProductVariantId = variantId, Quantity = 2 });
        Assert.True(add.IsSuccessStatusCode);
        var anonCookie = add.Headers.GetValues("Set-Cookie").First(c => c.StartsWith("anon_cart_id=")).Split(';')[0];

        var checkoutClient = await TestUsers.LoginAsync(_factory, customer.Code);
        checkoutClient.DefaultRequestHeaders.Add("Cookie", anonCookie);
        var checkout = await checkoutClient.GetAsync("/checkout");

        Assert.Equal(HttpStatusCode.Redirect, checkout.StatusCode);
        Assert.Equal("/contracts", checkout.Headers.Location!.ToString());
        Assert.Equal(2, await CartQuantityAsync(customer.Id, variantId));

        var summary = await checkoutClient.GetFromJsonAsync<JsonObject>("/api/anon-cart/summary");
        Assert.Equal(2, (int)summary!["itemCount"]!);
    }
}
