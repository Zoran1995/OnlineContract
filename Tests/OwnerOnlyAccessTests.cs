using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OnlineContract.Controllers;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using OnlineContract.Services;
using Xunit;

namespace OnlineContract.Tests;

public class OwnerOnlyAccessTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public OwnerOnlyAccessTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task NonOwner_Cannot_Access_Contract_Header_And_Items_Or_Mutate()
    {
        // Arrange: create a Draft contract owned by another user (999)
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var contract = new Contract { Id = 710, InputUserId = 999, ContractState = OnlineContract.Helpers.ContractState.Draft, EntryDate = DateTime.Now, Amount = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
            db.Contracts.Add(contract);
            var det = new ContractDet { Id = 711, ContractId = 710, ProductVariantId = 101, Quantity = 1, Amount = 1500m, ProductName = "T-Shirt", Size = "M", Color = "Red", ItemStateId = OnlineContract.Helpers.ProductStateInOrder.Draft, InputDt = DateTime.Now, InputUserId = 999, Stamp = 0, IsActive = true, IsDeleted = false };
            db.ContractDets.Add(det);
            contract.Amount = det.Quantity * det.Amount;
            await db.SaveChangesAsync();
        }

        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", ExtractCookie(authCookie!, ".OnlineContract.Auth"));

        // Header
        var h = await client.GetAsync("/api/contracts/710");
        Assert.Equal(HttpStatusCode.Forbidden, h.StatusCode);
        // Items list
        var list = await client.GetAsync("/api/contracts/710/items?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        // Delete
        var del = await client.PostAsync("/api/contracts/710/items/711/delete", null);
        Assert.Equal(HttpStatusCode.Forbidden, del.StatusCode);
        // Edit
        var edit = await client.PostAsJsonAsync("/api/contracts/710/items/711/edit", new { itemId = 711, quantity = 2, size = "M", color = "Red", itemStamp = 0, contractStamp = 0 });
        Assert.Equal(HttpStatusCode.Forbidden, edit.StatusCode);
        // Save
        var save = await client.PostAsJsonAsync("/api/contracts/710/save", new { contractStamp = 0 });
        Assert.Equal(HttpStatusCode.Forbidden, save.StatusCode);
        // Submit
        var submit = await client.PostAsync("/api/contracts/710/submit?method=cod", null);
        Assert.Equal(HttpStatusCode.Forbidden, submit.StatusCode);
    }

    #region Contract details, items and state popup data: who may read a contract

    [Theory]
    [InlineData(5, false)]    // Customer
    [InlineData(6, true)]     // Worker
    [InlineData(7, true)]     // Manager
    [InlineData(8, true)]     // Administrator
    [InlineData(1, false)]    // "None", allowed for ax_user.role_id
    [InlineData(3, false)]    // a role the application does not know
    public async Task ContractReads_ShowStaffEveryContract_AndEveryoneElseOnlyTheirOwn(int roleId, bool isStaff)
    {
        // Same rule as the Contracts grid (CanAccessContract). Only role 5 used to be limited to its own contracts, so a
        // signed-in user with any other role that is not a staff role could read every contract, its items and its state data.
        var (userId, code) = await TestUsers.CreateAsync(_factory, roleId);
        var (otherCustomer, otherCode) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var own = await AddContractAsync(userId);
        var foreign = await AddContractAsync(otherCustomer);
        var client = await TestUsers.LoginAsync(_factory, code);

        foreach (var (contract, allowed) in new[] { (own, true), (foreign, isStaff) })
        {
            foreach (var url in ReadUrls(contract))
            {
                var response = await client.GetAsync(url);
                Assert.True((allowed ? HttpStatusCode.OK : HttpStatusCode.Forbidden) == response.StatusCode, $"role {roleId}: GET {url} returned {(int)response.StatusCode}");
                if (!allowed) Assert.DoesNotContain(otherCode, await response.Content.ReadAsStringAsync());
            }
        }
    }

    public static TheoryData<string, string?, string?, bool> UnusualClaims() => new()
    {
        // case, NameIdentifier ("own" = the user's ID), role, may read the own contract
        { "no role claim", "own", null, true },
        { "a role claim that is not a number", "own", "manager", true },
        { "no NameIdentifier", null, "5", false },
        { "a NameIdentifier that is not a number", "abc", "5", false },
        { "NameIdentifier 0", "0", "5", false },
        { "no claims at all", null, null, false }
    };

    [Theory]
    [MemberData(nameof(UnusualClaims))]
    public async Task ContractReads_UnusualClaims_NeverReachAnotherUsersOrAnOwnerlessContract(string claims, string? nameIdentifier, string? role, bool readsOwn)
    {
        // A sign-in through /api/login always sets the user ID and the role, so these principals are built directly. Without a
        // staff role only the own contract, and without a usable user ID none: not the contracts without an owner (NULL or 0).
        var (userId, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var (otherCustomer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var own = await AddContractAsync(userId);
        var foreign = await AddContractAsync(otherCustomer);
        var withoutOwner = await AddContractAsync(null);
        var ownerZero = await AddContractAsync(0);
        var user = Principal(nameIdentifier == "own" ? userId.ToString(CultureInfo.InvariantCulture) : nameIdentifier, role);

        foreach (var (contract, allowed) in new[] { (own, readsOwn), (foreign, false), (withoutOwner, false), (ownerZero, false) })
        {
            using var scope = _factory.Services.CreateScope();
            var controller = Controller(scope, user);
            var results = new[]
            {
                ("details", await controller.GetContract(contract)),
                ("items", await controller.GetContractItems(contract, 1, 10)),
                ("state data", await controller.GetStateModalData(contract))
            };
            foreach (var (endpoint, result) in results)
                Assert.True((allowed ? 200 : 403) == StatusOf(result), $"{claims}: {endpoint} of contract {contract} returned {StatusOf(result)}");
        }
    }

    #endregion

    #region Changing a contract: only the owning customer, and a refusal changes nothing

    [Fact]
    public async Task ContractEndpoints_WithoutASignIn_AreRefused_AndChangeNothing()
    {
        var (customer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var (contract, item) = await AddDraftWithItemAsync(customer);
        var before = await SnapshotAsync(contract);
        var client = _factory.CreateClientNoRedirect();

        foreach (var url in ReadUrls(contract))
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(url)).StatusCode);
        foreach (var (url, body) in CustomerChanges(contract, item).Append(SetStateRequest(contract)))
            Assert.True(HttpStatusCode.Unauthorized == (await client.PostAsync(url, body)).StatusCode, $"POST {url}");

        Assert.Equal(before, await SnapshotAsync(contract));
    }

    [Theory]
    [InlineData(5, false)]    // another customer
    [InlineData(6, true)]     // Worker
    [InlineData(7, true)]     // Manager
    [InlineData(8, true)]     // Administrator
    [InlineData(1, false)]    // "None"
    [InlineData(3, false)]    // a role the application does not know
    public async Task CustomerOrderChanges_ByAnyoneButTheOwningCustomer_AreRefused_AndChangeNothing(int roleId, bool isStaff)
    {
        // Deleting or editing an item, saving, submitting and cancelling are the customer's own actions on the own order;
        // the contract state is changed by staff only
        var (owner, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var (_, code) = await TestUsers.CreateAsync(_factory, roleId);
        var (contract, item) = await AddDraftWithItemAsync(owner);
        var before = await SnapshotAsync(contract);
        var client = await TestUsers.LoginAsync(_factory, code);

        var requests = CustomerChanges(contract, item);
        if (!isStaff) requests = requests.Append(SetStateRequest(contract));
        foreach (var (url, body) in requests)
            Assert.True(HttpStatusCode.Forbidden == (await client.PostAsync(url, body)).StatusCode, $"role {roleId}: POST {url}");

        Assert.Equal(before, await SnapshotAsync(contract));
    }

    [Fact]
    public async Task OwningCustomer_CanStillReadAndCancelTheirOrder()
    {
        var (owner, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var (contract, _) = await AddDraftWithItemAsync(owner);
        var client = await TestUsers.LoginAsync(_factory, code);

        foreach (var url in ReadUrls(contract))
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(url)).StatusCode);
        var cancel = await client.PostAsJsonAsync($"/api/contracts/{contract}/cancel", new { reason = "changed my mind" });

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.True((await cancel.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(ContractState.Cancelled, (await db.Contracts.AsNoTracking().SingleAsync(c => c.Id == contract)).ContractState);
    }

    public static TheoryData<string, string?, int?> CustomerWithoutAUsableUserId() => new()
    {
        // case, NameIdentifier, owner of the Draft (null = no owner; 0 = the default owner in SQL Server)
        { "no NameIdentifier", null, null },
        { "no NameIdentifier", null, 0 },
        { "a NameIdentifier that is not a number", "abc", null },
        { "a NameIdentifier that is not a number", "abc", 0 },
        { "NameIdentifier 0", "0", null },
        { "NameIdentifier 0", "0", 0 }
    };

    [Theory]
    [MemberData(nameof(CustomerWithoutAUsableUserId))]
    public async Task CustomerOrderChanges_WithoutAUsableUserId_DoNotMatchAContractWithoutOwner(string claims, string? nameIdentifier, int? owner)
    {
        // A missing or unreadable user ID is read as 0, which used to match a contract whose owner is NULL (read as 0) or 0
        var (contract, item) = await AddDraftWithItemAsync(owner);
        var before = await SnapshotAsync(contract);
        var user = Principal(nameIdentifier, ((int)UserRole.Customer).ToString(CultureInfo.InvariantCulture));
        string size, color;
        using (var scope = _factory.Services.CreateScope())
        {
            var det = await scope.ServiceProvider.GetRequiredService<AppDbContext>().ContractDets.AsNoTracking().SingleAsync(d => d.Id == item);
            (size, color) = (det.Size ?? "", det.Color ?? "");
        }

        var results = new List<(string Action, IActionResult Result)>();
        using (var scope = _factory.Services.CreateScope())
            results.Add(("delete item", await Controller(scope, user).DeleteItem(contract, item)));
        using (var scope = _factory.Services.CreateScope())
            results.Add(("edit item", await Controller(scope, user, new { itemId = item, quantity = 2, size, color, itemStamp = 0, contractStamp = 0 })
                .EditItem(contract, item, scope.ServiceProvider.GetRequiredService<VariantAvailabilityService>())));
        using (var scope = _factory.Services.CreateScope())
            results.Add(("save", await Controller(scope, user, new { contractStamp = 0 }).SaveContract(contract)));
        using (var scope = _factory.Services.CreateScope())
            results.Add(("submit", await Controller(scope, user).Submit(contract, "cod", scope.ServiceProvider.GetRequiredService<VariantAvailabilityService>(),
                scope.ServiceProvider.GetRequiredService<IPaymentService>(), scope.ServiceProvider.GetRequiredService<IConfiguration>())));
        using (var scope = _factory.Services.CreateScope())
            results.Add(("cancel", await Controller(scope, user, new { reason = "not mine" }).CancelContract(contract)));

        foreach (var (action, result) in results)
            Assert.True(StatusOf(result) == 403, $"{claims}, owner {owner?.ToString(CultureInfo.InvariantCulture) ?? "NULL"}: {action} returned {StatusOf(result)}");
        Assert.Equal(before, await SnapshotAsync(contract));
    }

    #endregion

    #region Helpers

    private static string[] ReadUrls(int contract) => new[]
    {
        $"/api/contracts/{contract}",
        $"/api/contracts/{contract}/items?page=1&pageSize=10",
        $"/api/contracts/{contract}/state/modal-data"
    };

    private static IEnumerable<(string Url, HttpContent? Body)> CustomerChanges(int contract, int item) => new (string, HttpContent?)[]
    {
        ($"/api/contracts/{contract}/items/{item}/delete", null),
        ($"/api/contracts/{contract}/items/{item}/edit", JsonContent.Create(new { itemId = item, quantity = 2, size = "M", color = "Red", itemStamp = 0, contractStamp = 0 })),
        ($"/api/contracts/{contract}/save", JsonContent.Create(new { contractStamp = 0 })),
        ($"/api/contracts/{contract}/submit?method=cod", null),
        ($"/api/contracts/{contract}/cancel", JsonContent.Create(new { reason = "not mine" }))
    };

    private static (string Url, HttpContent? Body) SetStateRequest(int contract) =>
        ($"/api/contracts/{contract}/state", JsonContent.Create(new { nextStateId = (int)ContractState.Cancelled }));

    private async Task<int> AddContractAsync(int? ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract { InputUserId = ownerId, ContractState = ContractState.Submitted, EntryDate = DateTime.Now, Amount = 100m, AmtMatched = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    // A Draft with one item of its own variant (stocked in store 1), so no other test changes what it depends on
    private async Task<(int Contract, int Item)> AddDraftWithItemAsync(int? ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var variant = new ProductVariant { ProductId = 100, Size = "S" + Guid.NewGuid().ToString("N")[..8], Color = "Red", Amount = 100m, IsActive = true, IsDeleted = false };
        db.ProductVariants.Add(variant);
        var contract = new Contract { InputUserId = ownerId, ContractState = ContractState.Draft, EntryDate = DateTime.Now, Amount = 100m, AmtMatched = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        db.ProductInventories.Add(new ProductInventory { ProductVariantId = variant.Id, StoreId = 1, QtyOnHand = 10, IsActive = true, IsDeleted = false, InputDt = DateTime.Now, Stamp = 0 });
        var det = new ContractDet
        {
            ContractId = contract.Id, ProductVariantId = variant.Id, Quantity = 1, Amount = 100m, ProductName = "T-Shirt", Size = variant.Size, Color = variant.Color,
            ItemStateId = ProductStateInOrder.Draft, InputDt = DateTime.Now, InputUserId = ownerId, IsActive = true, IsDeleted = false, Stamp = 0
        };
        db.ContractDets.Add(det);
        await db.SaveChangesAsync();
        return (contract.Id, det.Id);
    }

    // Everything a contract change touches: the contract, its items, its notes (cancel adds one) and its payments (submit)
    private async Task<string> SnapshotAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = await db.Contracts.AsNoTracking().SingleAsync(x => x.Id == contractId);
        var items = await db.ContractDets.AsNoTracking().Where(d => d.ContractId == contractId).OrderBy(d => d.Id)
            .Select(d => $"{d.Id}:{d.ProductVariantId}:{d.Quantity}:{d.Stamp}:{d.IsActive}:{d.IsDeleted}:{d.LastModifiedById}").ToListAsync();
        var notes = await db.Notes.AsNoTracking().CountAsync(n => n.ContractId == contractId);
        var payments = await db.Payments.AsNoTracking().CountAsync(p => p.ContractId == contractId);
        return $"{c.ContractState}|{c.Amount}|{c.Stamp}|{c.IsActive}|{c.IsDeleted}|{c.LastModifiedById}|{c.CancelledDt:o}|items={string.Join(",", items)}|notes={notes}|payments={payments}";
    }

    private static ClaimsPrincipal Principal(string? nameIdentifier, string? role)
    {
        var identity = new ClaimsIdentity("Test");
        if (nameIdentifier != null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, nameIdentifier));
        if (role != null) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        return new ClaimsPrincipal(identity);
    }

    // The contracts controller called directly with the given user (and JSON body), for claims a real sign-in cannot produce
    private static ContractsController Controller(IServiceScope scope, ClaimsPrincipal user, object? jsonBody = null)
    {
        var http = new DefaultHttpContext { User = user, RequestServices = scope.ServiceProvider };
        if (jsonBody != null)
        {
            var bytes = JsonSerializer.SerializeToUtf8Bytes(jsonBody);
            http.Request.ContentType = "application/json";
            http.Request.ContentLength = bytes.Length;
            http.Request.Body = new MemoryStream(bytes);
        }
        return new ContractsController(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<IHostEnvironment>())
        {
            ControllerContext = new ControllerContext { HttpContext = http }
        };
    }

    private static int StatusOf(IActionResult result) => (result as IStatusCodeActionResult)?.StatusCode ?? StatusCodes.Status200OK;

    #endregion

    private static string ExtractCookie(string setCookieHeader, string cookieName)
    {
        var parts = setCookieHeader.Split(';');
        var nv = parts[0];
        if (nv.StartsWith(cookieName + "=")) return nv;
        return nv;
    }
}
