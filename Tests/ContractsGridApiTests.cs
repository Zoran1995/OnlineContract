using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OnlineContract.Controllers;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Contracts grid API: the Contract ID filter (bug 9), who sees which contracts and the State and date filters in the grid and
/// its export, sorting by the date columns (bug 10) and the Refunded Date column (bug 11). Each test uses its own users and
/// filters by a customer code or a contract ID, so other contracts never interfere.
/// The complete sorting matrix runs against SQL Server in SqlServer/ContractsGridSqlServerTests.
/// </summary>
public class ContractsGridApiTests : IClassFixture<WebAppFactory>
{
    private static readonly DateTime NoDate = new(1900, 1, 1);
    private readonly WebAppFactory _factory;

    public ContractsGridApiTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    #region Contract ID filter (bug 9)

    [Fact]
    public async Task ContractIdFilter_ReturnsExactlyThatContract_NotOthersWithTheSameDigits()
    {
        var (customer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var target = await AddContractAsync(customer, id: 48301);
        await AddContractAsync(customer, id: 483010);
        await AddContractAsync(customer, id: 148301);
        var client = await AdminAsync();

        var (items, total, _) = await GetAsync(client, "contractId=48301&page=1&pageSize=50");

        Assert.Equal(1, total);
        Assert.Equal(target, Id(Assert.Single(items)));
    }

    [Fact]
    public async Task ContractIdFilter_NonexistentId_ReturnsNoContracts()
    {
        var client = await AdminAsync();

        var (items, total, _) = await GetAsync(client, "contractId=2147483000&page=1&pageSize=50");

        Assert.Empty(items);
        Assert.Equal(0, total);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("-3")]
    [InlineData("0")]
    [InlineData("1e3")]
    [InlineData("2147483648")]
    [InlineData("1%20OR%201%3D1")]
    [InlineData("48302%3B%20DROP%20TABLE%20contract")]
    public async Task ContractIdFilter_InvalidValue_IsRejected_InsteadOfSearchingAllContracts(string contractId)
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        await AddContractAsync(customer);
        var client = await AdminAsync();

        var response = await client.GetAsync($"/api/contracts?contractId={contractId}&page=1&pageSize=50");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(ContractIdFilter.InvalidMessage, body.GetProperty("message").GetString());
        Assert.False(body.TryGetProperty("items", out _));
        // The contracts are untouched
        Assert.Single((await GetAsync(client, $"name={code}&page=1&pageSize=50")).Items);
    }

    [Fact]
    public async Task ContractIdFilter_Empty_DoesNotRestrictTheResults()
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var first = await AddContractAsync(customer);
        var second = await AddContractAsync(customer);
        var client = await AdminAsync();

        var (withEmptyId, _, _) = await GetAsync(client, $"contractId=&name={code}&page=1&pageSize=50");
        var (withoutId, _, _) = await GetAsync(client, $"name={code}&page=1&pageSize=50");

        Assert.Equal(new[] { first, second }, withEmptyId.Select(Id).OrderBy(id => id));
        Assert.Equal(withoutId.Select(Id), withEmptyId.Select(Id));
    }

    [Fact]
    public async Task ContractIdFilter_CombinesWithTheOtherFilters()
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var target = await AddContractAsync(customer, c => { c.ContractState = ContractState.Cancelled; c.EntryDate = new DateTime(2025, 6, 1, 10, 0, 0); });
        await AddContractAsync(customer, c => c.EntryDate = new DateTime(2025, 6, 1, 11, 0, 0));
        var client = await AdminAsync();

        async Task<int[]> Ids(string filters) => (await GetAsync(client, $"contractId={target}&{filters}&page=1&pageSize=50")).Items.Select(Id).ToArray();

        Assert.Equal(new[] { target }, await Ids("state=Cancelled"));
        Assert.Empty(await Ids("state=Submitted"));
        Assert.Equal(new[] { target }, await Ids($"name={code}"));
        Assert.Empty(await Ids("name=no-such-customer-" + Guid.NewGuid().ToString("N")));
        Assert.Equal(new[] { target }, await Ids("fromDate=2025-06-01&toDate=2025-06-01"));
        Assert.Empty(await Ids("fromDate=2025-06-02&toDate=2025-06-30"));
    }

    [Fact]
    public async Task ContractIdFilter_WorksWithPagingAndSorting()
    {
        var (customer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var target = await AddContractAsync(customer, c => c.RefundedDt = new DateTime(2025, 6, 3, 9, 0, 0));
        var client = await AdminAsync();

        var (firstPage, total, pages) = await GetAsync(client, $"contractId={target}&sortBy=refundedDate&sortDir=desc&page=1&pageSize=1");
        var (secondPage, _, _) = await GetAsync(client, $"contractId={target}&sortBy=refundedDate&sortDir=desc&page=2&pageSize=1");

        Assert.Equal(target, Id(Assert.Single(firstPage)));
        Assert.Equal(1, total);
        Assert.Equal(1, pages);
        Assert.Empty(secondPage);
    }

    [Fact]
    public async Task Export_UsesTheContractIdFilter_AndRejectsAnInvalidOne()
    {
        var (customer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var target = await AddContractAsync(customer);
        var other = await AddContractAsync(customer);
        var client = await AdminAsync();

        var csv = await client.GetStringAsync($"/api/contracts/export?contractId={target}");
        var invalid = await client.GetAsync("/api/contracts/export?contractId=12x");

        var exportedIds = csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split(',')[0].Trim()).ToArray();
        Assert.Equal(new[] { target.ToString() }, exportedIds);
        Assert.DoesNotContain(other.ToString(), exportedIds);
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
    }

    #endregion

    #region Who sees which contracts, and the State and date filters (grid and export alike)

    [Theory]
    [InlineData(5, false)]    // Customer
    [InlineData(6, true)]     // Worker
    [InlineData(7, true)]     // Manager
    [InlineData(8, true)]     // Administrator
    [InlineData(1, false)]    // "None", allowed for ax_user.role_id
    [InlineData(3, false)]    // a role the application does not know
    public async Task GridAndExport_ShowStaffEveryContract_AndEveryoneElseOnlyTheirOwn(int roleId, bool isStaff)
    {
        // Same rule as CanAccessContract: a user without a staff role used to get every contract from the grid (the export
        // already limited such a user to their own contracts)
        var (userId, code) = await TestUsers.CreateAsync(_factory, roleId);
        var (otherCustomer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var own = await AddContractAsync(userId);
        var foreign = await AddContractAsync(otherCustomer);
        var client = await TestUsers.LoginAsync(_factory, code);

        foreach (var (contract, visible) in new[] { (own, true), (foreign, isStaff) })
        {
            var grid = (await GetAsync(client, $"contractId={contract}&page=1&pageSize=50")).Items.Select(Id).ToArray();
            var exported = await ExportedIdsAsync(client, $"contractId={contract}");
            Assert.Equal(visible ? new[] { contract } : Array.Empty<int>(), grid);
            Assert.Equal(grid, exported);
        }
    }

    public static TheoryData<string, string?, string?, bool> UnusualClaims() => new()
    {
        // case, NameIdentifier ("own" = the user's ID), role, sees the own contract
        { "no role claim", "own", null, true },
        { "a role claim that is not a number", "own", "manager", true },
        { "no NameIdentifier", null, "5", false },
        { "a NameIdentifier that is not a number", "abc", "5", false },
        { "NameIdentifier 0", "0", "5", false },
        { "no claims at all", null, null, false }
    };

    [Theory]
    [MemberData(nameof(UnusualClaims))]
    public async Task GridAndExport_UnusualClaims_NeverShowMoreThanTheUsersOwnContracts(string claims, string? nameIdentifier, string? role, bool seesOwn)
    {
        // A sign-in through /api/login always sets the user ID and the role, so these principals are built directly: without
        // a staff role only the own contracts, and without a usable user ID none - not the contracts that have no owner
        var (userId, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var (otherCustomer, _) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var own = await AddContractAsync(userId);
        var foreign = await AddContractAsync(otherCustomer);
        var withoutOwner = await AddContractAsync(userId, c => c.InputUserId = null);
        var identity = new ClaimsIdentity("Test");
        if (nameIdentifier != null) identity.AddClaim(new Claim(ClaimTypes.NameIdentifier, nameIdentifier == "own" ? userId.ToString(CultureInfo.InvariantCulture) : nameIdentifier));
        if (role != null) identity.AddClaim(new Claim(ClaimTypes.Role, role));
        var user = new ClaimsPrincipal(identity);

        foreach (var (contract, visible) in new[] { (own, seesOwn), (foreign, false), (withoutOwner, false) })
        {
            var grid = await ControllerGridIdsAsync(user, $"{contract}");
            var exported = await ControllerExportIdsAsync(user, $"{contract}");
            Assert.True((visible ? new[] { contract } : Array.Empty<int>()).SequenceEqual(grid), $"{claims}: grid shows [{string.Join(",", grid)}] for contract {contract}");
            Assert.Equal(grid, exported);
        }
    }

    [Fact]
    public async Task GridAndExport_WithoutASignIn_AreRefused()
    {
        var client = _factory.CreateClientNoRedirect();

        var grid = await client.GetAsync("/api/contracts?page=1&pageSize=50");
        var export = await client.GetAsync("/api/contracts/export");

        Assert.Equal(HttpStatusCode.Unauthorized, grid.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, export.StatusCode);
        Assert.DoesNotContain("\"items\"", await grid.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("UnknownState")]
    [InlineData("Written-Off")]
    [InlineData("999")]
    [InlineData("0")]
    [InlineData("-17")]
    [InlineData("Draft,Submitted")]
    public async Task StateFilter_UnknownState_IsRejected_InTheGridAndTheExport_InsteadOfSearchingEveryState(string state)
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        await AddContractAsync(customer);
        var client = await AdminAsync();
        var query = $"state={Uri.EscapeDataString(state)}&name={code}";

        var grid = await client.GetAsync($"/api/contracts?{query}&page=1&pageSize=50");
        var export = await client.GetAsync($"/api/contracts/export?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, grid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, export.StatusCode);
        Assert.Equal(ContractsController.InvalidStateMessage, (await grid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        Assert.Equal(ContractsController.InvalidStateMessage, (await export.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    [Theory]
    [InlineData("Cancelled", ContractState.Cancelled)]
    [InlineData("cancelled", ContractState.Cancelled)]
    [InlineData(" Cancelled ", ContractState.Cancelled)]
    [InlineData("19", ContractState.Cancelled)]
    [InlineData("WrittenOff", ContractState.WrittenOff)]
    [InlineData("writtenoff", ContractState.WrittenOff)]
    public async Task StateFilter_StateNameOrLookupId_FiltersTheGridAndTheExportAlike(string state, ContractState expected)
    {
        // The labels with a space ("Written Off") come from lookup_set; they are checked against SQL Server
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var ids = new Dictionary<ContractState, int>();
        foreach (var s in new[] { ContractState.Cancelled, ContractState.WrittenOff, ContractState.Submitted })
            ids[s] = await AddContractAsync(customer, c => c.ContractState = s);
        var client = await AdminAsync();
        var query = $"state={Uri.EscapeDataString(state)}&name={code}";

        Assert.Equal(new[] { ids[expected] }, (await GetAsync(client, query + "&page=1&pageSize=50")).Items.Select(Id));
        Assert.Equal(new[] { ids[expected] }, await ExportedIdsAsync(client, query));
    }

    [Theory]
    [InlineData("fromDate", "not-a-date", "From Date")]
    [InlineData("toDate", "2025-13-45", "To Date")]
    public async Task DateFilters_InvalidDate_IsRejected_InTheGridAndTheExport_InsteadOfBeingIgnored(string parameter, string value, string label)
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        await AddContractAsync(customer);
        var client = await AdminAsync();
        var query = $"{parameter}={Uri.EscapeDataString(value)}&name={code}";

        var grid = await client.GetAsync($"/api/contracts?{query}&page=1&pageSize=50");
        var export = await client.GetAsync($"/api/contracts/export?{query}");

        Assert.Equal(HttpStatusCode.BadRequest, grid.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, export.StatusCode);
        Assert.Equal($"{label} must be a valid date.", (await grid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
    }

    #endregion

    #region Refunded Date (bug 11)

    [Fact]
    public async Task RefundedDate_IsReturnedLikeTheOtherDates_AndEmptyWithoutARefund()
    {
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var refunded = await AddContractAsync(customer, c =>
        {
            c.ContractState = ContractState.Cancelled;
            c.CancelledDt = new DateTime(2025, 6, 2, 8, 0, 0);
            c.RefundedDt = new DateTime(2025, 6, 3, 14, 15, 16);
        });
        var withoutRefund = await AddContractAsync(customer, c => c.RefundedDt = NoDate);
        var withNullRefund = await AddContractAsync(customer, c => c.RefundedDt = null);
        var client = await AdminAsync();

        var (items, _, _) = await GetAsync(client, $"name={code}&page=1&pageSize=50");
        var byId = items.ToDictionary(Id);

        Assert.Equal("2025-06-03 14:15:16", byId[refunded].GetProperty("refundedDate").GetString());
        Assert.Equal("2025-06-02 08:00:00", byId[refunded].GetProperty("cancelledDate").GetString());
        Assert.Equal("", byId[withoutRefund].GetProperty("refundedDate").GetString());
        Assert.Equal("", byId[withNullRefund].GetProperty("refundedDate").GetString());
    }

    #endregion

    #region Sorting by the date columns (bug 10)

    public static TheoryData<string, bool> DateSorts()
    {
        var data = new TheoryData<string, bool>();
        foreach (var column in new[] { "deliveredDate", "writtenOffDate", "rejectedDate", "cancelledDate", "refundedDate" })
        {
            data.Add(column, false);
            data.Add(column, true);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(DateSorts))]
    public async Task DateColumns_SortByTheDateBeforePaging_EmptyDatesLast_TiesByContractId(string column, bool desc)
    {
        // Distinct dates, one date on two contracts, the 1900-01-01 "no date" value and NULL. Entry dates make the default
        // order (Entry Date, newest first) differ from the sorted order, so sorting only the current page would be noticed.
        DateTime? Day(int day) => new DateTime(2025, 1, day, 9, 30, 0);
        DateTime?[] dates = { Day(10), NoDate, Day(12), null, Day(10), Day(15), NoDate, Day(11) };
        int[] entryDays = { 3, 7, 1, 5, 0, 6, 2, 4 };
        var (customer, code) = await TestUsers.CreateAsync(_factory, (int)UserRole.Customer);
        var rows = new List<(int Id, DateTime? Date)>();
        for (var i = 0; i < dates.Length; i++)
        {
            var date = dates[i];
            var entry = new DateTime(2025, 2, 1, 8, 0, 0).AddDays(entryDays[i]);
            rows.Add((await AddContractAsync(customer, c => { SetDate(c, column, date); c.EntryDate = entry; }), date));
        }
        var client = await AdminAsync();

        var paged = new List<int>();
        for (var page = 1; page <= 3; page++)
        {
            var (items, total, pages) = await GetAsync(client, $"name={code}&sortBy={column}&sortDir={(desc ? "desc" : "asc")}&page={page}&pageSize=3");
            Assert.Equal(8, total);
            Assert.Equal(3, pages);
            paged.AddRange(items.Select(Id));
        }

        static bool HasDate(DateTime? d) => d.HasValue && d.Value.Date != NoDate;
        var dated = rows.Where(r => HasDate(r.Date));
        var expected = (desc ? dated.OrderByDescending(r => r.Date).ThenBy(r => r.Id) : dated.OrderBy(r => r.Date).ThenBy(r => r.Id))
            .Concat(rows.Where(r => !HasDate(r.Date)).OrderBy(r => r.Id))
            .Select(r => r.Id)
            .ToList();
        Assert.Equal(expected, paged);
    }

    private static void SetDate(Contract contract, string column, DateTime? value)
    {
        switch (column)
        {
            case "deliveredDate": contract.DeliveredDt = value; break;
            case "writtenOffDate": contract.WrittenOffDt = value; break;
            case "rejectedDate": contract.RejectedDt = value; break;
            case "cancelledDate": contract.CancelledDt = value; break;
            case "refundedDate": contract.RefundedDt = value; break;
            default: throw new ArgumentOutOfRangeException(nameof(column), column, null);
        }
    }

    #endregion

    #region Helpers

    private static int Id(JsonElement item) => item.GetProperty("id").GetInt32();

    private async Task<HttpClient> AdminAsync()
    {
        var (client, cookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(cookie)) client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    private async Task<int> AddContractAsync(int customerId, Action<Contract>? configure = null, int? id = null)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract
        {
            InputUserId = customerId,
            ContractState = ContractState.Submitted,
            EntryDate = new DateTime(2025, 6, 1, 12, 0, 0),
            Amount = 100m,
            AmtMatched = 0m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        if (id.HasValue) contract.Id = id.Value;
        configure?.Invoke(contract);
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    private static async Task<(List<JsonElement> Items, int TotalCount, int TotalPages)> GetAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/contracts?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("items").EnumerateArray().ToList(), body.GetProperty("totalCount").GetInt32(), body.GetProperty("totalPages").GetInt32());
    }

    private static async Task<List<int>> ExportedIdsAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/contracts/export?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return CsvIds(await response.Content.ReadAsStringAsync());
    }

    private static List<int> CsvIds(string csv) =>
        csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1)
            .Select(line => int.Parse(line.Split(',')[0], CultureInfo.InvariantCulture)).ToList();

    // The contracts controller called directly with the given user, for claims a real sign-in cannot produce
    private static ContractsController Controller(IServiceScope scope, ClaimsPrincipal user) =>
        new(scope.ServiceProvider.GetRequiredService<AppDbContext>(), scope.ServiceProvider.GetRequiredService<IHostEnvironment>())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext { User = user } }
        };

    private async Task<int[]> ControllerGridIdsAsync(ClaimsPrincipal user, string contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var result = Assert.IsType<ContentResult>(await Controller(scope, user).GetContracts(contractId, null, null, null, null, 1, 50, null, null));
        Assert.Equal(StatusCodes.Status200OK, result.StatusCode);
        return JsonDocument.Parse(result.Content!).RootElement.GetProperty("items").EnumerateArray().Select(Id).ToArray();
    }

    private async Task<int[]> ControllerExportIdsAsync(ClaimsPrincipal user, string contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var file = Assert.IsType<FileContentResult>(await Controller(scope, user).Export(contractId, null, null, null, null));
        return CsvIds(Encoding.UTF8.GetString(file.FileContents)).ToArray();
    }

    #endregion
}
