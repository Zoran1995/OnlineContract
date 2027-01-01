using System.Linq;
using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests
{
    public class ProductsActivationTests : IClassFixture<WebAppFactory>
    {
        private readonly WebAppFactory _factory;
        public ProductsActivationTests(WebAppFactory factory) { _factory = factory; }

        [Fact]
        public async System.Threading.Tasks.Task Toggle_Product_Active_State_Via_Query_Stamp()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

            var list1 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/products?page=1&pageSize=50");
            var p = list1!["items"]!.AsArray().First()!.AsObject();
            int id = (int)p["id"]!;
            int stamp = (int)p["stamp"]!;
            bool isActive = (bool)p["isActive"]!;

            var kind = isActive ? "deactivate" : "activate";
            var resp = await client.PostAsync($"/api/products/{id}/{kind}?stamp={stamp}", new System.Net.Http.StringContent(""));
            resp.EnsureSuccessStatusCode();

            var list2 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/products?page=1&pageSize=50");
            var updated = list2!["items"]!.AsArray().First(x => (int)x!.AsObject()["id"]! == id)!.AsObject();
            Assert.NotEqual(isActive, (bool)updated["isActive"]!);

            // Now toggle back using the new stamp, to verify both directions
            int newStamp = (int)updated["stamp"]!;
            var resp2 = await client.PostAsync($"/api/products/{id}/{(isActive ? "activate" : "deactivate")}?stamp={newStamp}", new System.Net.Http.StringContent(""));
            resp2.EnsureSuccessStatusCode();
            var list3 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/products?page=1&pageSize=50");
            var roundTrip = list3!["items"]!.AsArray().First(x => (int)x!.AsObject()["id"]! == id)!.AsObject();
            Assert.Equal(isActive, (bool)roundTrip["isActive"]!);
        }

        [Fact]
        public async System.Threading.Tasks.Task Wrong_Stamp_Returns_Conflict_Message()
        {
            var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
            if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

            var list1 = await client.GetFromJsonAsync<System.Text.Json.Nodes.JsonObject>("/api/products?page=1&pageSize=50");
            var p = list1!["items"]!.AsArray().First()!.AsObject();
            int id = (int)p["id"]!;

            var resp = await client.PostAsync($"/api/products/{id}/activate?stamp=999999", new System.Net.Http.StringContent(""));
            var body = await resp.Content.ReadFromJsonAsync<System.Text.Json.Nodes.JsonObject>();
            Assert.True(body!["success"]!.GetValue<bool>() == false);
        }

        [Fact]
        public async System.Threading.Tasks.Task InventoryMenuActions_WithoutAStaffRole_AreRefused_AndChangeNothing()
        {
            // The Inventory three-dot menu only offers Activate, Deactivate and Delete; the server decides who may run them
            int variantId;
            using (var scope = _factory.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var product = new Product { Name = "Inventory " + Guid.NewGuid().ToString("N")[..8], IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 };
                db.Products.Add(product);
                await db.SaveChangesAsync();
                var variant = new ProductVariant { ProductId = product.Id, Size = "M", Color = "Red", Amount = 100m, IsActive = true, IsDeleted = false };
                db.ProductVariants.Add(variant);
                await db.SaveChangesAsync();
                variantId = variant.Id;
            }
            var refused = new[]
            {
                await TestUsers.CreateAndLoginAsync(_factory, (int)UserRole.Customer),
                await TestUsers.CreateAndLoginAsync(_factory, 1),
                await TestUsers.CreateAndLoginAsync(_factory, 3),
                _factory.CreateClientNoRedirect()
            };

            foreach (var client in refused)
                foreach (var action in new[] { "deactivate", "activate", "delete" })
                    Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/product-variants/{variantId}/{action}", null)).StatusCode);

            Assert.Equal((true, false), await VariantStateAsync(variantId));
            var worker = await TestUsers.CreateAndLoginAsync(_factory, (int)UserRole.Worker);
            Assert.Equal(HttpStatusCode.OK, (await worker.PostAsync($"/api/product-variants/{variantId}/deactivate", null)).StatusCode);
            Assert.Equal((false, false), await VariantStateAsync(variantId));
        }

        private async System.Threading.Tasks.Task<(bool IsActive, bool IsDeleted)> VariantStateAsync(int variantId)
        {
            using var scope = _factory.Services.CreateScope();
            var v = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ProductVariants.AsNoTracking().SingleAsync(x => x.Id == variantId);
            return (v.IsActive, v.IsDeleted);
        }

        private static string ExtractCookie(string setCookieHeader, string cookieName)
        {
            var parts = setCookieHeader.Split(';');
            var nv = parts[0];
            if (nv.StartsWith(cookieName + "=")) return nv;
            return nv;
        }
    }
}