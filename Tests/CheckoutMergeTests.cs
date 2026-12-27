using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using Xunit;

namespace OnlineContract.Tests;

public class CheckoutMergeTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public CheckoutMergeTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task AnonymousCart_Merges_OnCheckout_AfterLogin()
    {
        // Anonymous add
        var clientAnon = _factory.CreateClientNoRedirect();
        var addReq = JsonContent.Create(new { ProductVariantId = 101, Quantity = 2 });
        var addResp = await clientAnon.PostAsync("/api/anon-cart/items", addReq);
        Assert.True(addResp.IsSuccessStatusCode);
        var setCookie = addResp.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.FirstOrDefault() : null;
        if (!string.IsNullOrEmpty(setCookie)) clientAnon.DefaultRequestHeaders.Add("Cookie", ExtractCookie(setCookie, "anon_cart_id"));

        // Unauthenticated checkout -> redirect
        var ch1 = await clientAnon.GetAsync("/checkout");
        Assert.Equal(HttpStatusCode.Redirect, ch1.StatusCode);
        Assert.Contains("/login?returnUrl=%2Fcheckout", ch1.Headers.Location!.ToString());

        // Authenticate and checkout (reuse anon cookie)
        var (clientAuth, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie, ".OnlineContract.Auth"));
        if (!string.IsNullOrEmpty(setCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(setCookie!, "anon_cart_id"));
        var ch2 = await clientAuth.GetAsync("/checkout");
        Assert.Equal(HttpStatusCode.Redirect, ch2.StatusCode);
        Assert.Equal("/contracts", ch2.Headers.Location!.ToString());

        // Validate DB
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var draft = await db.Contracts.FirstOrDefaultAsync(c => (c.InputUserId ?? 0) == 123 && c.ContractState == OnlineContract.Helpers.ContractState.Draft && c.IsActive && !c.IsDeleted);
        Assert.NotNull(draft);
        Assert.True(draft!.Amount > 0m);
        // created new or updated existing draft
        Assert.True(draft.Stamp >= 0);
        var dets = await db.ContractDets.Where(d => d.ContractId == draft.Id).ToListAsync();
        Assert.NotEmpty(dets);
        Assert.Equal(2, dets.Sum(d => d.Quantity));
    }

    /// <summary>
    /// Test: anon cart has same variant that already exists in user's draft.
    /// Expected: quantities should be consolidated (summed) into single ContractDet row.
    /// </summary>
    [Fact]
    public async Task Merge_ConsolidatesQuantity_WhenSameVariantInBothCarts()
    {
        // Create user with existing draft containing variant 101
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.AxUsers.FirstOrDefaultAsync(u => u.Code == "testuser2");
        Assert.NotNull(user);
        var userId = user!.Id;

        // Ensure no existing draft
        var existingDraft = await db.Contracts.FirstOrDefaultAsync(c => (c.InputUserId ?? 0) == userId && c.ContractState == OnlineContract.Helpers.ContractState.Draft && c.IsActive && !c.IsDeleted);
        if (existingDraft != null)
        {
            existingDraft.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        // Create draft with variant 101, qty=1
        var draft = new OnlineContract.Models.Contract
        {
            InputUserId = userId,
            LastModifiedById = userId,
            LastUpdatedDt = DateTime.Now,
            EntryDate = DateTime.Now,
            ContractState = OnlineContract.Helpers.ContractState.Draft,
            IsActive = true,
            IsDeleted = false,
            Amount = 1500m,
            Stamp = 0
        };
        db.Contracts.Add(draft);
        await db.SaveChangesAsync();
        var det = new OnlineContract.Models.ContractDet
        {
            ContractId = draft.Id,
            ProductVariantId = 101,
            Quantity = 1,
            Amount = 1500m,
            ProductName = "Test",
            Size = "M",
            Color = "Red",
            ItemStateId = OnlineContract.Helpers.ProductStateInOrder.Draft,
            InputUserId = userId,
            InputDt = DateTime.Now,
            LastModifiedById = userId,
            LastUpdatedDt = DateTime.Now,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.ContractDets.Add(det);
        await db.SaveChangesAsync();
        var detId = det.Id;

        // Anonymous add: variant 101, qty=2
        var clientAnon = _factory.CreateClientNoRedirect();
        var addReq = JsonContent.Create(new { ProductVariantId = 101, Quantity = 2 });
        var addResp = await clientAnon.PostAsync("/api/anon-cart/items", addReq);
        Assert.True(addResp.IsSuccessStatusCode);
        var setCookie = addResp.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.FirstOrDefault() : null;

        // Authenticate as testuser2 and checkout
        var (clientAuth, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser2", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie, ".OnlineContract.Auth"));
        if (!string.IsNullOrEmpty(setCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(setCookie!, "anon_cart_id"));
        var ch = await clientAuth.GetAsync("/checkout");
        Assert.Equal(HttpStatusCode.Redirect, ch.StatusCode);
        Assert.Equal("/contracts", ch.Headers.Location!.ToString());

        // Validate: should have single ContractDet row with qty=3
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        var updatedDraft = await db2.Contracts.FirstOrDefaultAsync(c => c.Id == draft.Id);
        Assert.NotNull(updatedDraft);
        Assert.Equal(1500m * 3, updatedDraft!.Amount);

        var dets = await db2.ContractDets.Where(d => d.ContractId == draft.Id && d.IsActive && !d.IsDeleted).ToListAsync();
        Assert.Single(dets); // Only one row, not two
        Assert.Equal(3, dets[0].Quantity); // 1 + 2 = 3
        Assert.Equal(101, dets[0].ProductVariantId);
    }

    /// <summary>
    /// Test: anon cart has multiple items (variant 101 and 102).
    /// Expected: both should be merged into the draft contract.
    /// </summary>
    [Fact]
    public async Task Merge_HandlesMultipleItems_InAnonCart()
    {
        // Create user with no existing draft
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.AxUsers.FirstOrDefaultAsync(u => u.Code == "testuser3");
        Assert.NotNull(user);
        var userId = user!.Id;

        // Ensure no existing draft
        var existingDraft = await db.Contracts.FirstOrDefaultAsync(c => (c.InputUserId ?? 0) == userId && c.ContractState == OnlineContract.Helpers.ContractState.Draft && c.IsActive && !c.IsDeleted);
        if (existingDraft != null)
        {
            existingDraft.IsDeleted = true;
            await db.SaveChangesAsync();
        }

        // Anonymous add: variant 101, qty=1 and variant 102, qty=1
        var clientAnon = _factory.CreateClientNoRedirect();
        var addReq1 = JsonContent.Create(new { ProductVariantId = 101, Quantity = 1 });
        var addResp1 = await clientAnon.PostAsync("/api/anon-cart/items", addReq1);
        Assert.True(addResp1.IsSuccessStatusCode);
        var setCookie = addResp1.Headers.TryGetValues("Set-Cookie", out var cookies) ? cookies.FirstOrDefault() : null;
        if (!string.IsNullOrEmpty(setCookie)) clientAnon.DefaultRequestHeaders.Add("Cookie", ExtractCookie(setCookie, "anon_cart_id"));

        var addReq2 = JsonContent.Create(new { ProductVariantId = 102, Quantity = 1 });
        var addResp2 = await clientAnon.PostAsync("/api/anon-cart/items", addReq2);
        Assert.True(addResp2.IsSuccessStatusCode);

        // Authenticate as testuser3 and checkout
        var (clientAuth, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser3", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie, ".OnlineContract.Auth"));
        if (!string.IsNullOrEmpty(setCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(setCookie!, "anon_cart_id"));
        var ch = await clientAuth.GetAsync("/checkout");
        Assert.Equal(HttpStatusCode.Redirect, ch.StatusCode);
        Assert.Equal("/contracts", ch.Headers.Location!.ToString());

        // Validate: should have two ContractDet rows
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        var draft = await db2.Contracts.FirstOrDefaultAsync(c => (c.InputUserId ?? 0) == userId && c.ContractState == OnlineContract.Helpers.ContractState.Draft && c.IsActive && !c.IsDeleted);
        Assert.NotNull(draft);
        // 1500 * 1 + 1700 * 1 = 3200
        Assert.Equal(3200m, draft!.Amount);

        var dets = await db2.ContractDets.Where(d => d.ContractId == draft.Id && d.IsActive && !d.IsDeleted).ToListAsync();
        Assert.Equal(2, dets.Count);
        Assert.Contains(dets, d => d.ProductVariantId == 101);
        Assert.Contains(dets, d => d.ProductVariantId == 102);
    }

    /// <summary>
    /// Test: checkout with empty/no anon cart should not fail.
    /// Expected: redirect to /contracts without error.
    /// </summary>
    [Fact]
    public async Task Checkout_WithNoAnonCart_DoesNotFail()
    {
        // Authenticate without anon cookie
        var (clientAuth, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) clientAuth.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie, ".OnlineContract.Auth"));

        var ch = await clientAuth.GetAsync("/checkout");
        Assert.Equal(HttpStatusCode.Redirect, ch.StatusCode);
        Assert.Equal("/contracts", ch.Headers.Location!.ToString());
    }

    private static string ExtractCookie(string setCookieHeader, string cookieName)
    {
        var parts = setCookieHeader.Split(';');
        var nv = parts[0];
        if (nv.StartsWith(cookieName + "=")) return nv;
        return nv;
    }
}
