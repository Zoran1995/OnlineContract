using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using OnlineContract.Helpers;
using Xunit;
using Xunit.Abstractions;

namespace OnlineContract.Tests.SqlServer;

/// <summary>
/// Contracts grid against SQL Server: sorting of every column (bug 10) - including the customer name with the collation of the
/// name columns, the allocation status and the workflow order of the contract state - the Refunded Date column read from
/// dbo.contract.refunded_dt (bug 11), the Contract ID filter combined with the other filters, and the grid and its export
/// listing the same contracts for the same user and filters, with State labels from lookup_set and invalid filters rejected
/// (bug 9). The contract date columns are NOT NULL there; 1900-01-01 is the "no date" value that the grid shows as an empty cell.
/// </summary>
public class ContractsGridSqlServerTests : IClassFixture<SqlServerTestDatabase>
{
    private static readonly DateTime NoDate = new(1900, 1, 1);
    private readonly SqlServerTestDatabase _db;
    private readonly ITestOutputHelper _output;

    public ContractsGridSqlServerTests(SqlServerTestDatabase db, ITestOutputHelper output)
    {
        _db = db;
        _output = output;
    }

    private sealed record Row(int Id, string Customer, decimal Amount, decimal AmtMatched, int State, DateTime Entry,
        DateTime Delivered, DateTime WrittenOff, DateTime Rejected, DateTime Cancelled, DateTime Refunded);

    /// <summary>
    /// Every sort key the Contracts grid sends (the column keys in wwwroot/js/contracts.js), in both directions, so a sortable
    /// column without its own sorting on the server fails here instead of silently falling back to the default order.
    /// </summary>
    public static TheoryData<string, bool> SortableColumns()
    {
        var data = new TheoryData<string, bool>();
        foreach (var column in GridSortKeys())
        {
            data.Add(column, false);
            data.Add(column, true);
        }
        return data;
    }

    private static List<string> GridSortKeys()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "wwwroot", "js", "contracts.js"))) dir = dir.Parent;
        if (dir == null) throw new FileNotFoundException($"wwwroot/js/contracts.js was not found above {AppContext.BaseDirectory}.");
        var script = File.ReadAllText(Path.Combine(dir.FullName, "wwwroot", "js", "contracts.js"));
        var list = Regex.Match(script, @"const keys = \[(?<keys>[^\]]*)\]");
        var keys = Regex.Matches(list.Groups["keys"].Value, "'(?<key>[^']*)'").Select(m => m.Groups["key"].Value).Where(k => k.Length > 0).ToList();
        if (keys.Count == 0) throw new InvalidOperationException("The column sort keys (const keys = [...]) were not found in wwwroot/js/contracts.js.");
        return keys;
    }

    [SqlServerTheory]
    [MemberData(nameof(SortableColumns))]
    public async Task EverySortableColumn_IsSortedInTheDatabaseBeforePaging_InBothDirections(string column, bool desc)
    {
        var (token, rows) = await CreateContractsAsync();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);
        var sort = $"name={token}&sortBy={column}&sortDir={(desc ? "desc" : "asc")}";

        var paged = new List<int>();
        for (var page = 1; page <= 3; page++)
        {
            var (ids, total, pages) = await GetAsync(client, $"{sort}&page={page}&pageSize=3");
            Assert.Equal(rows.Count, total);
            Assert.Equal(3, pages);
            paged.AddRange(ids);
        }
        var (unpaged, _, _) = await GetAsync(client, $"{sort}&page=1&pageSize=50");

        var expected = ExpectedOrder(rows, column, desc);
        Assert.Equal(expected, paged);
        Assert.Equal(expected, unpaged);
        // The data puts other contracts on the first page than the default order (Entry Date, newest first) does, so sorting
        // only the rows of each page after paging fails above. Entry Date descending is the default order itself.
        if (!(column == "entryDate" && desc))
            Assert.NotEqual(ExpectedOrder(rows, "", false).Take(3).Order(), expected.Take(3).Order());
    }

    [SqlServerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CustomerFullName_IsSortedBySqlServerWithTheNameCollation_BeforePaging_TiesByContractId(bool desc)
    {
        // The name columns use Latin1_General_100_CI_AS_SC_UTF8: names that differ only in case are equal (the contract ID
        // decides) and "Č" sorts with "C". An ordinal sort in memory would put "ana zelic" and "Čedomir" after "Zoran", and the
        // entry dates make the default order (Entry Date, newest first) differ from the name order in both directions.
        var token = NewToken();
        var customers = new Dictionary<string, int>();
        foreach (var (first, last) in new[] { ("Zoran", "Zec"), ("ana", "zelic"), ("Čedomir", "Babic"), ("Bojan", "Antic"), ("Ana", "Zelic") })
            customers[$"{first} {last}"] = (await _db.CreateUserAsync((int)UserRole.Customer, first, last, token)).Id;
        var contracts = new (string Name, int EntryDay)[]
        {
            ("Zoran Zec", 4), ("ana zelic", 1), ("Čedomir Babic", 6), ("Bojan Antic", 0), ("Ana Zelic", 5), ("Bojan Antic", 3), ("Čedomir Babic", 2)
        };
        var ids = new List<int>();
        foreach (var (name, day) in contracts)
            ids.Add(await InsertContractAsync(customers[name], 100m, (int)ContractState.Submitted, new DateTime(2025, 8, 1, 9, 0, 0).AddDays(day)));
        var order = desc ? new[] { 0, 2, 6, 3, 5, 1, 4 } : new[] { 1, 4, 3, 5, 2, 6, 0 };
        var commands = new ConcurrentQueue<string>();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString, commands.Enqueue);
        var client = await AdminClientAsync(factory);
        commands.Clear();

        var shown = new List<JsonElement>();
        for (var page = 1; page <= 3; page++)
            shown.AddRange(await GetItemsAsync(client, $"name={token}&sortBy=customerFullName&sortDir={(desc ? "desc" : "asc")}&page={page}&pageSize=3"));

        Assert.Equal(order.Select(i => ids[i]), shown.Select(i => i.GetProperty("id").GetInt32()));
        Assert.Equal(order.Select(i => contracts[i].Name), shown.Select(i => i.GetProperty("customerFullName").GetString()));
        // SQL Server sorts by the full-name expression and then the contract ID before OFFSET/FETCH (nothing is sorted in memory)
        var pageQueries = commands.Where(c => c.Contains("[contract]", StringComparison.Ordinal) && c.Contains("OFFSET", StringComparison.Ordinal)).ToList();
        Assert.Equal(3, pageQueries.Count);
        foreach (var sql in pageQueries)
        {
            var orderBy = Regex.Match(sql, @"ORDER BY (?<order>.*?)\s+OFFSET @\w+ ROWS FETCH NEXT @\w+ ROWS ONLY", RegexOptions.Singleline);
            Assert.True(orderBy.Success, sql);
            var clause = orderBy.Groups["order"].Value;
            Assert.Contains("[first_name]", clause);
            Assert.Contains("[last_name]", clause);
            Assert.True(clause.IndexOf("[last_name]", StringComparison.Ordinal) < clause.LastIndexOf("[contract_id]", StringComparison.Ordinal), clause);
            Assert.Equal(desc, clause.Contains("DESC", StringComparison.Ordinal));
        }
    }

    [SqlServerTheory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ContractState_IsSortedInWorkflowOrder_NotAlphabeticallyByItsLabel(bool desc)
    {
        // The grid shows the ContractState lookup label but sorts by its lookup_set_id, the workflow order (Draft 9, Submitted 10,
        // Accepted 11 ... Delivered 17, Cancelled 19, Written Off 20), like the status, priority and type columns of the Tasks,
        // System Process Log and Event Log grids. Alphabetically these labels are in another order, so the two are told apart.
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, codePrefix: token);
        var states = new[] { ContractState.Submitted, ContractState.WrittenOff, ContractState.Cancelled, ContractState.Draft, ContractState.Delivered, ContractState.Accepted };
        for (var i = 0; i < states.Length; i++)
            await InsertContractAsync(customerId, 100m, (int)states[i], new DateTime(2025, 7, 1, 9, 0, 0).AddDays(i));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        var shown = new List<string?>();
        for (var page = 1; page <= 3; page++)
            shown.AddRange((await GetItemsAsync(client, $"name={token}&sortBy=contractState&sortDir={(desc ? "desc" : "asc")}&page={page}&pageSize=2"))
                .Select(i => i.GetProperty("contractStateText").GetString()));

        var workflow = new[] { "Draft", "Submitted", "Accepted", "Delivered", "Cancelled", "Written Off" };
        var alphabetical = workflow.Order(StringComparer.Ordinal).ToArray();
        if (desc)
        {
            Array.Reverse(workflow);
            Array.Reverse(alphabetical);
        }
        _output.WriteLine($"{(desc ? "desc" : "asc")}: shown [{string.Join(", ", shown)}]; alphabetical would be [{string.Join(", ", alphabetical)}]");
        Assert.NotEqual(alphabetical, workflow);
        Assert.Equal(workflow, shown);
    }

    [SqlServerFact]
    public async Task ContractIdFilter_IsCombinedWithEveryOtherFilter_AndTheExportListsTheSameContracts()
    {
        // Contract ID does not override the other filters: every populated filter must match (AND). The contract with the ID
        // was entered in March; the same customer has another contract in May, another customer one in March.
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, "Mara", "Kovac", token);
        var (otherCustomerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, "Ivo", "Lukic", token);
        var march = await InsertContractAsync(customerId, 100m, (int)ContractState.Submitted, new DateTime(2025, 3, 10, 9, 0, 0));
        var may = await InsertContractAsync(customerId, 200m, (int)ContractState.Submitted, new DateTime(2025, 5, 15, 9, 0, 0));
        var otherCustomer = await InsertContractAsync(otherCustomerId, 300m, (int)ContractState.Submitted, new DateTime(2025, 3, 20, 9, 0, 0));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        var cases = new (string Case, string Query, int[] Expected)[]
        {
            ("A. ID + matching date range", $"contractId={march}&fromDate=2025-03-01&toDate=2025-03-31", new[] { march }),
            ("B. ID + date range without it (May)", $"contractId={march}&fromDate=2025-05-01&toDate=2025-05-31", Array.Empty<int>()),
            ("C. ID + another state", $"contractId={march}&state=Cancelled", Array.Empty<int>()),
            ("D. ID + another customer's name", $"contractId={march}&name=Ivo%20Lukic", Array.Empty<int>()),
            ("E. ID + every filter matching", $"contractId={march}&state=Submitted&name=Mara%20Kovac&fromDate=2025-03-01&toDate=2025-03-31", new[] { march }),
            ("F. no ID + the other filters", $"name={token}&state=Submitted&fromDate=2025-03-01&toDate=2025-05-31", new[] { may, otherCustomer, march }),
            ("G. after Clear (no ID) the filters of A", $"name={token}&fromDate=2025-03-01&toDate=2025-03-31", new[] { otherCustomer, march }),
        };
        foreach (var (name, query, expected) in cases)
        {
            var (grid, total, _) = await GetAsync(client, query + "&page=1&pageSize=50");
            var exported = await ExportedIdsAsync(client, query);
            _output.WriteLine($"{name}: expected [{string.Join(", ", expected)}], grid [{string.Join(", ", grid)}] (total {total}), export [{string.Join(", ", exported)}]");
            Assert.Equal(expected, grid);
            Assert.Equal(expected.Length, total);
            // H. The export applies the same filters as the grid
            Assert.Equal(grid, exported);
        }
    }

    [SqlServerFact]
    public async Task Export_ListsTheContractsOfTheGrid_ForStatesWithASpace_AndWithoutDeletedContracts()
    {
        // The export used to filter on its own: it ignored a state whose label is not an enum name ("Written Off",
        // "Partially Accepted") and exported deleted contracts (e.g. a draft whose last item was deleted) that the grid hides.
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, codePrefix: token);
        var writtenOff = await InsertContractAsync(customerId, 100m, (int)ContractState.WrittenOff, new DateTime(2025, 4, 1, 9, 0, 0));
        var partlyAccepted = await InsertContractAsync(customerId, 100m, (int)ContractState.PartiallyAccepted, new DateTime(2025, 4, 2, 9, 0, 0));
        var draft = await InsertContractAsync(customerId, 100m, (int)ContractState.Draft, new DateTime(2025, 4, 3, 9, 0, 0));
        var deletedDraft = await InsertContractAsync(customerId, 100m, (int)ContractState.Draft, new DateTime(2025, 4, 4, 9, 0, 0));
        await _db.ExecuteAsync("UPDATE dbo.contract SET is_deleted = 1, is_active = 0 WHERE contract_id = @id", ("@id", deletedDraft));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        foreach (var (query, expected) in new[]
        {
            ($"name={token}&state=Written%20Off", new[] { writtenOff }),
            ($"name={token}&state=Partially%20Accepted", new[] { partlyAccepted }),
            ($"name={token}&state=Draft", new[] { draft }),
            ($"name={token}", new[] { draft, partlyAccepted, writtenOff })
        })
        {
            var (grid, _, _) = await GetAsync(client, query + "&page=1&pageSize=50");
            var exported = await ExportedIdsAsync(client, query);
            _output.WriteLine($"{query}: expected [{string.Join(", ", expected)}], grid [{string.Join(", ", grid)}], export [{string.Join(", ", exported)}]");
            Assert.Equal(expected, grid);
            Assert.Equal(grid, exported);
        }
    }

    [SqlServerFact]
    public async Task StateFilter_LabelsWithASpaceInAnyCapitalization_FilterTheGridAndTheExportAlike_AndUnknownLabelsAreRejected()
    {
        // The State dropdown sends the lookup labels ("Written Off"); an unknown value, also a label that no longer exists in
        // lookup_set, must be rejected (400) instead of silently searching every state
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, codePrefix: token);
        var ids = new Dictionary<ContractState, int>();
        var day = 0;
        foreach (var state in new[] { ContractState.WrittenOff, ContractState.PartiallyAccepted, ContractState.Draft, ContractState.Submitted })
            ids[state] = await InsertContractAsync(customerId, 100m, (int)state, new DateTime(2025, 2, 1, 9, 0, 0).AddDays(day++));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        async Task<(HttpStatusCode Grid, HttpStatusCode Export, List<int> GridIds, List<int> ExportIds)> SearchAsync(string state)
        {
            var query = $"name={token}&state={Uri.EscapeDataString(state)}";
            var grid = await client.GetAsync($"/api/contracts?{query}&page=1&pageSize=50");
            var export = await client.GetAsync($"/api/contracts/export?{query}");
            var gridIds = grid.IsSuccessStatusCode
                ? (await grid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()).ToList()
                : new List<int>();
            var exportIds = export.IsSuccessStatusCode ? CsvIds(await export.Content.ReadAsStringAsync()) : new List<int>();
            _output.WriteLine($"state \"{state}\": grid {(int)grid.StatusCode} [{string.Join(", ", gridIds)}], export {(int)export.StatusCode} [{string.Join(", ", exportIds)}]");
            return (grid.StatusCode, export.StatusCode, gridIds, exportIds);
        }

        foreach (var (state, expected) in new[]
        {
            ("Written Off", ContractState.WrittenOff), ("written off", ContractState.WrittenOff), ("WRITTEN OFF", ContractState.WrittenOff),
            (" Written Off ", ContractState.WrittenOff), ("WrittenOff", ContractState.WrittenOff), ("20", ContractState.WrittenOff),
            ("Partially Accepted", ContractState.PartiallyAccepted), ("partially accepted", ContractState.PartiallyAccepted),
            ("Draft", ContractState.Draft), ("draft", ContractState.Draft)
        })
        {
            var result = await SearchAsync(state);
            Assert.Equal(HttpStatusCode.OK, result.Grid);
            Assert.Equal(new[] { ids[expected] }, result.GridIds);
            Assert.Equal(result.GridIds, result.ExportIds);
        }
        foreach (var state in new[] { "UnknownState", "Written-Off", "999" })
        {
            var result = await SearchAsync(state);
            Assert.Equal(HttpStatusCode.BadRequest, result.Grid);
            Assert.Equal(HttpStatusCode.BadRequest, result.Export);
        }

        // A renamed lookup label: the old label is unknown now (400), the state name and the new label still work
        var original = await _db.ScalarAsync<string>("SELECT value FROM dbo.lookup_set WHERE lookup_set_id = @id", ("@id", (int)ContractState.WrittenOff));
        await _db.ExecuteAsync("UPDATE dbo.lookup_set SET value = N'Written off (closed)' WHERE lookup_set_id = @id", ("@id", (int)ContractState.WrittenOff));
        try
        {
            var oldLabel = await SearchAsync("Written Off");
            Assert.Equal(HttpStatusCode.BadRequest, oldLabel.Grid);
            Assert.Equal(HttpStatusCode.BadRequest, oldLabel.Export);
            Assert.Equal(new[] { ids[ContractState.WrittenOff] }, (await SearchAsync("Written off (closed)")).GridIds);
            Assert.Equal(new[] { ids[ContractState.WrittenOff] }, (await SearchAsync("WrittenOff")).GridIds);
        }
        finally
        {
            await _db.ExecuteAsync("UPDATE dbo.lookup_set SET value = @value WHERE lookup_set_id = @id", ("@value", original), ("@id", (int)ContractState.WrittenOff));
        }
    }

    [SqlServerFact]
    public async Task Export_HoldsTheContractsOfAllGridPages_ForTheSameUserAndFilters()
    {
        // The grid is paged; the export must hold exactly the contracts of all its pages, for the same user and filters. A
        // customer sees only their own contracts in both; deleted and inactive contracts appear in neither.
        var token = NewToken();
        var (maraId, maraCode) = await _db.CreateUserAsync((int)UserRole.Customer, "Mara", "Kovac", token);
        var (ivoId, _) = await _db.CreateUserAsync((int)UserRole.Customer, "Ivo", "Lukic", token);
        var mara = new List<int>();
        foreach (var (state, month, day) in new[] { (ContractState.Submitted, 3, 10), (ContractState.WrittenOff, 3, 20), (ContractState.Delivered, 4, 5),
                     (ContractState.WrittenOff, 5, 15), (ContractState.Draft, 6, 1), (ContractState.Cancelled, 6, 20), (ContractState.Submitted, 7, 2) })
            mara.Add(await InsertContractAsync(maraId, 100m, (int)state, new DateTime(2025, month, day, 9, 0, 0)));
        var ivo = new List<int>();
        foreach (var (state, month, day) in new[] { (ContractState.WrittenOff, 3, 12), (ContractState.Submitted, 5, 1), (ContractState.Draft, 6, 30) })
            ivo.Add(await InsertContractAsync(ivoId, 200m, (int)state, new DateTime(2025, month, day, 9, 0, 0)));
        var deleted = await InsertContractAsync(maraId, 300m, (int)ContractState.WrittenOff, new DateTime(2025, 4, 1, 9, 0, 0));
        var inactive = await InsertContractAsync(maraId, 300m, (int)ContractState.WrittenOff, new DateTime(2025, 4, 2, 9, 0, 0));
        await _db.ExecuteAsync("UPDATE dbo.contract SET is_deleted = 1, is_active = 0 WHERE contract_id = @id", ("@id", deleted));
        await _db.ExecuteAsync("UPDATE dbo.contract SET is_active = 0 WHERE contract_id = @id", ("@id", inactive));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var admin = await AdminClientAsync(factory);
        var customer = await SqlServerTestDatabase.LoginAsync(factory, maraCode);

        var cases = new (string Case, string Query)[]
        {
            ("no filters", ""),
            ("Contract ID only", $"contractId={mara[1]}"),
            ("State only", "state=Written%20Off"),
            ("Customer name only", $"name={token}"),
            ("From Date only", "fromDate=2025-05-01"),
            ("To Date only", "toDate=2025-04-30"),
            ("all filters", $"contractId={mara[3]}&state=Written%20Off&name=Mara&fromDate=2025-05-01&toDate=2025-05-31"),
            ("the Contract ID outside the date range", $"contractId={mara[1]}&fromDate=2025-05-01&toDate=2025-05-31")
        };
        foreach (var (user, client) in new[] { ("administrator", admin), ("customer", customer) })
        {
            foreach (var (name, query) in cases)
            {
                var grid = await AllGridIdsAsync(client, query);
                var exported = await ExportedIdsAsync(client, query);
                _output.WriteLine($"{user}, {name}: grid (all pages) {grid.Count}, export {exported.Count}");
                Assert.Equal(grid, exported);
                Assert.DoesNotContain(deleted, exported);
                Assert.DoesNotContain(inactive, exported);
                if (user == "customer") Assert.All(exported, id => Assert.Contains(id, mara));
            }
        }

        // The expected contracts of the test data for both users (the administrator sees Ivo's contracts as well)
        Assert.Equal(new[] { mara[3], mara[1] }, await ExportedIdsAsync(customer, $"name={token}&state=Written%20Off"));
        Assert.Equal(new[] { mara[3], mara[1], ivo[0] }, await ExportedIdsAsync(admin, $"name={token}&state=Written%20Off"));
        Assert.Equal(new[] { mara[3] }, await AllGridIdsAsync(customer, $"contractId={mara[3]}&state=Written%20Off&name=Mara&fromDate=2025-05-01&toDate=2025-05-31"));
        Assert.Empty(await AllGridIdsAsync(customer, $"contractId={ivo[0]}"));
        Assert.Empty(await AllGridIdsAsync(admin, $"contractId={mara[1]}&fromDate=2025-05-01&toDate=2025-05-31"));
        foreach (var invalid in new[] { "contractId=12x", "state=UnknownState", "fromDate=not-a-date" })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await customer.GetAsync($"/api/contracts?{invalid}&page=1&pageSize=50")).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await customer.GetAsync($"/api/contracts/export?{invalid}")).StatusCode);
        }
    }

    [SqlServerFact]
    public async Task EveryFilterValue_IsSentToSqlServerAsAParameter()
    {
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync((int)UserRole.Customer, codePrefix: token);
        var contract = await InsertContractAsync(customerId, 100m, (int)ContractState.WrittenOff, new DateTime(2025, 8, 14, 9, 0, 0));
        var contractsBefore = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.contract");
        var commands = new ConcurrentQueue<string>();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString, commands.Enqueue);
        var client = await AdminClientAsync(factory);
        const string name = "zz'); DROP TABLE dbo.contract; --";
        commands.Clear();

        var query = $"contractId={contract}&state=Written%20Off&name={Uri.EscapeDataString(name)}&fromDate=2025-08-13&toDate=2025-08-15";
        var grid = await client.GetAsync($"/api/contracts?{query}&page=1&pageSize=50");
        var export = await client.GetAsync($"/api/contracts/export?{query}");

        Assert.Equal(HttpStatusCode.OK, grid.StatusCode);
        Assert.Empty((await grid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray());
        Assert.Empty(CsvIds(await export.Content.ReadAsStringAsync()));
        Assert.Equal(contractsBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.contract"));
        var sql = string.Join("\n", commands);
        Assert.Contains("[contract]", sql);
        foreach (var literal in new[] { "DROP TABLE", "zz'", "Written Off", "written off", "2025-08-13", "2025-08-15" })
            Assert.DoesNotContain(literal, sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotMatch(new Regex($@"\[contract_id\] = {contract}\b"), sql);
    }

    [SqlServerFact]
    public async Task RefundedDate_IsReadFromTheRefundedDtColumn_AndEmptyForTheNoDateValue()
    {
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync(roleId: (int)UserRole.Customer, codePrefix: token);
        var refunded = await InsertContractAsync(customerId, 100m, (int)ContractState.Cancelled, new DateTime(2025, 11, 1, 9, 0, 0),
            cancelled: new DateTime(2025, 11, 2, 8, 0, 0), refunded: new DateTime(2025, 11, 4, 16, 5, 9));
        var notRefunded = await InsertContractAsync(customerId, 100m, (int)ContractState.Cancelled, new DateTime(2025, 11, 1, 10, 0, 0),
            cancelled: new DateTime(2025, 11, 3, 8, 0, 0));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        var items = await GetItemsAsync(client, $"name={token}&page=1&pageSize=50");
        var byId = items.ToDictionary(i => i.GetProperty("id").GetInt32());

        var stored = await _db.ScalarAsync<DateTime>("SELECT refunded_dt FROM dbo.contract WHERE contract_id = @id", ("@id", refunded));
        Assert.Equal(stored.ToString("yyyy-MM-dd HH:mm:ss"), byId[refunded].GetProperty("refundedDate").GetString());
        Assert.Equal("2025-11-04 16:05:09", byId[refunded].GetProperty("refundedDate").GetString());
        Assert.Equal("2025-11-02 08:00:00", byId[refunded].GetProperty("cancelledDate").GetString());
        Assert.Equal(NoDate, await _db.ScalarAsync<DateTime>("SELECT refunded_dt FROM dbo.contract WHERE contract_id = @id", ("@id", notRefunded)));
        Assert.Equal("", byId[notRefunded].GetProperty("refundedDate").GetString());
    }

    [SqlServerFact]
    public async Task RefundedDate_KeepsFilteringAndPagingCorrect()
    {
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync(roleId: (int)UserRole.Customer, codePrefix: token);
        // Refunded dates run opposite to the entry dates, so the refunded order differs from the default order
        var refundedIds = new List<int>();
        for (var i = 0; i < 3; i++)
            refundedIds.Add(await InsertContractAsync(customerId, 100m, (int)ContractState.Cancelled, new DateTime(2025, 12, 1 + i, 9, 0, 0),
                cancelled: new DateTime(2025, 12, 10, 8, 0, 0), refunded: new DateTime(2025, 12, 22 - i, 12, 0, 0)));
        await InsertContractAsync(customerId, 100m, (int)ContractState.Delivered, new DateTime(2025, 12, 5, 9, 0, 0));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);
        var query = $"name={token}&state=Cancelled&sortBy=refundedDate&sortDir=desc&pageSize=2";

        var (first, total, pages) = await GetAsync(client, $"{query}&page=1");
        var (second, _, _) = await GetAsync(client, $"{query}&page=2");
        var shown = (await GetItemsAsync(client, $"{query}&page=1")).Concat(await GetItemsAsync(client, $"{query}&page=2"))
            .Select(i => i.GetProperty("refundedDate").GetString());

        Assert.Equal(3, total);
        Assert.Equal(2, pages);
        Assert.Equal(new[] { refundedIds[0], refundedIds[1], refundedIds[2] }, first.Concat(second));
        Assert.Equal(new[] { "2025-12-22 12:00:00", "2025-12-21 12:00:00", "2025-12-20 12:00:00" }, shown);
    }

    [SqlServerFact]
    public async Task ContractIdFilter_MatchesExactly_IsSentAsAQueryParameter_AndRejectsInjection()
    {
        var token = NewToken();
        var (customerId, _) = await _db.CreateUserAsync(roleId: (int)UserRole.Customer, codePrefix: token);
        var target = await InsertContractAsync(customerId, 70m, (int)ContractState.Submitted, new DateTime(2025, 10, 1, 9, 0, 0));
        await InsertContractAsync(customerId, 80m, (int)ContractState.Submitted, new DateTime(2025, 10, 2, 9, 0, 0));
        var contractsBefore = await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.contract");
        var commands = new ConcurrentQueue<string>();
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString, commands.Enqueue);
        var client = await AdminClientAsync(factory);
        commands.Clear();

        var (ids, total, _) = await GetAsync(client, $"contractId={target}&page=1&pageSize=50");
        var (combined, _, _) = await GetAsync(client, $"contractId={target}&name={token}&state=Submitted&page=1&pageSize=50");
        var (otherState, _, _) = await GetAsync(client, $"contractId={target}&state=Cancelled&page=1&pageSize=50");
        var injection = await client.GetAsync($"/api/contracts?contractId={Uri.EscapeDataString(target + "; DROP TABLE dbo.contract; --")}&page=1&pageSize=50");

        Assert.Equal(new[] { target }, ids);
        Assert.Equal(1, total);
        Assert.Equal(new[] { target }, combined);
        Assert.Empty(otherState);
        Assert.Equal(HttpStatusCode.BadRequest, injection.StatusCode);
        Assert.Equal(contractsBefore, await _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.contract"));

        var gridQueries = commands.Where(c => c.Contains("[contract]", StringComparison.Ordinal) && c.Contains("OFFSET", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(gridQueries);
        Assert.All(gridQueries, sql =>
        {
            Assert.Matches(new Regex(@"\[contract_id\] = @\w+"), sql);
            Assert.DoesNotMatch(new Regex($@"\[contract_id\] = {target}\b"), sql);
        });
    }

    [SqlServerFact]
    public async Task ContractIdSearch_ListsOnlyThatContract_AndOnlyWhenItIsActiveVisibleToTheUserAndMatchesEveryOtherFilter()
    {
        // A is active and entered in February; B belongs to another customer; C is inactive; D is deleted; E is another
        // contract of A's customer. IDs are generated by SQL Server.
        var token = NewToken();
        var (maraId, maraCode) = await _db.CreateUserAsync((int)UserRole.Customer, "Mara", "Kovac", token);
        var (ivoId, ivoCode) = await _db.CreateUserAsync((int)UserRole.Customer, "Ivo", "Lukic", token);
        var a = await InsertContractAsync(maraId, 100m, (int)ContractState.Cancelled, new DateTime(2026, 2, 27, 18, 31, 14));
        var b = await InsertContractAsync(ivoId, 100m, (int)ContractState.Submitted, new DateTime(2026, 3, 15, 9, 0, 0));
        var c = await InsertContractAsync(maraId, 100m, (int)ContractState.Cancelled, new DateTime(2026, 4, 10, 9, 0, 0));
        var d = await InsertContractAsync(maraId, 100m, (int)ContractState.Cancelled, new DateTime(2026, 4, 11, 9, 0, 0));
        var e = await InsertContractAsync(maraId, 100m, (int)ContractState.Cancelled, new DateTime(2026, 5, 20, 9, 0, 0));
        await _db.ExecuteAsync("UPDATE dbo.contract SET is_active = 0 WHERE contract_id = @id", ("@id", c));
        await _db.ExecuteAsync("UPDATE dbo.contract SET is_active = 0, is_deleted = 1 WHERE contract_id = @id", ("@id", d));
        var missing = await _db.ScalarAsync<int>("SELECT MAX(contract_id) + 1000 FROM dbo.contract");
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var staff = await AdminClientAsync(factory);
        var mara = await SqlServerTestDatabase.LoginAsync(factory, maraCode);
        var ivo = await SqlServerTestDatabase.LoginAsync(factory, ivoCode);
        const string year = "fromDate=2026-01-01&toDate=2027-01-01";

        var cases = new (string Case, HttpClient User, string Query, int[] Expected)[]
        {
            ("A. existing active ID", staff, $"contractId={a}&{year}", new[] { a }),
            ("B. nonexistent ID", staff, $"contractId={missing}&{year}", Array.Empty<int>()),
            ("C. deleted contract's ID", staff, $"contractId={d}&{year}", Array.Empty<int>()),
            ("D. inactive contract's ID", staff, $"contractId={c}&{year}", Array.Empty<int>()),
            ("E. ID outside the date range", staff, $"contractId={a}&fromDate=2026-05-01&toDate=2026-05-31", Array.Empty<int>()),
            ("F. ID with another state", staff, $"contractId={a}&state=Submitted&{year}", Array.Empty<int>()),
            ("G. ID with another customer's name", staff, $"contractId={a}&name=Ivo%20Lukic&{year}", Array.Empty<int>()),
            ("H. ID with every filter matching", staff, $"contractId={a}&state=Cancelled&name=Mara%20Kovac&{year}", new[] { a }),
            ("I. empty ID with the other filters", staff, $"contractId=&name={token}&{year}", new[] { e, b, a }),
            ("K. ID with leading zeroes", staff, $"contractId=000{a}&{year}", new[] { a }),
            ("L. a customer searching another customer's ID", ivo, $"contractId={a}&{year}", Array.Empty<int>()),
            ("L. a customer searching their own ID", mara, $"contractId={a}&{year}", new[] { a }),
            ("M. staff searching an ID", staff, $"contractId={e}&{year}", new[] { e }),
        };
        foreach (var (name, user, query, expected) in cases)
        {
            // N and O: in every sort order, on every page (one row per page), the total and the pages count the same contracts
            foreach (var sort in new[] { "", "&sortBy=id&sortDir=desc", "&sortBy=customerFullName&sortDir=asc" })
            {
                var shown = new List<int>();
                var (firstPage, total, pages) = await GetAsync(user, $"{query}{sort}&page=1&pageSize=1");
                shown.AddRange(firstPage);
                for (var page = 2; page <= expected.Length + 1; page++) shown.AddRange((await GetAsync(user, $"{query}{sort}&page={page}&pageSize=1")).Ids);
                _output.WriteLine($"{name}{sort}: {query} -> [{string.Join(", ", shown)}], total {total}, pages {pages}");
                Assert.Equal(expected.Length, total);
                Assert.Equal(expected.Length, pages);
                Assert.Equal(expected.Order(), shown.Order());
            }
            // P. The export holds the same contracts for the same user and filters
            Assert.Equal(expected, await ExportedIdsAsync(user, query));
        }
    }

    #region Data

    private static string NewToken() => "cg" + Guid.NewGuid().ToString("N")[..8];

    /// <summary>
    /// Eight contracts of four customers whose codes share a token (two customers have the same name). Each date column has
    /// distinct dates, one date shared by two contracts and contracts without the date; amounts, states and allocation status
    /// (fully, partly and not allocated, including 59.99 of 60) repeat too.
    /// </summary>
    private async Task<(string Token, List<Row> Rows)> CreateContractsAsync()
    {
        var token = NewToken();
        var customers = new Dictionary<string, (int Id, string Name)>();
        foreach (var (key, first, last) in new[] { ("A1", "Ana", "Zelic"), ("A2", "Ana", "Zelic"), ("B", "Bojan", "Antic"), ("C", "Cedomir", "Babic") })
            customers[key] = ((await _db.CreateUserAsync((int)UserRole.Customer, first, last, token)).Id, $"{first} {last}");

        static DateTime Jan(int day) => new(2026, 1, day, 9, 30, 0);
        var e = NoDate;
        var data = new (string Customer, decimal Amount, decimal Matched, ContractState State, int EntryDay, DateTime Delivered, DateTime WrittenOff, DateTime Rejected, DateTime Cancelled, DateTime Refunded)[]
        {
            ("B",  50m, 50m,    ContractState.Cancelled,  3, Jan(10), e,       Jan(5), e,      e),
            ("A1", 20m, 20m,    ContractState.Delivered,  7, e,       Jan(20), Jan(9), e,      Jan(25)),
            ("C",  50m, 0m,     ContractState.Submitted,  1, Jan(12), e,       e,      Jan(3), e),
            ("A2", 10m, 5m,     ContractState.Rejected,   5, e,       Jan(22), e,      Jan(2), e),
            ("B",  30m, 30m,    ContractState.Delivered,  0, Jan(10), Jan(20), Jan(7), e,      Jan(27)),
            ("C",  40m, 0m,     ContractState.Cancelled,  6, Jan(15), e,       Jan(5), Jan(3), e),
            ("A1", 20m, 20m,    ContractState.WrittenOff, 2, e,       Jan(21), e,      Jan(1), Jan(25)),
            ("B",  60m, 59.99m, ContractState.Draft,      4, Jan(11), e,       Jan(8), e,      Jan(26)),
        };

        var rows = new List<Row>();
        foreach (var d in data)
        {
            var entry = new DateTime(2025, 9, 1, 8, 0, 0).AddDays(d.EntryDay);
            var id = await InsertContractAsync(customers[d.Customer].Id, d.Amount, (int)d.State, entry,
                d.Delivered, d.WrittenOff, d.Rejected, d.Cancelled, d.Refunded, d.Matched);
            rows.Add(new Row(id, customers[d.Customer].Name, d.Amount, d.Matched, (int)d.State, entry, d.Delivered, d.WrittenOff, d.Rejected, d.Cancelled, d.Refunded));
        }
        return (token, rows);
    }

    /// <summary>The order the grid must show: by the column (dates without a value last), ties by contract ID; "" is the default order.</summary>
    private static List<int> ExpectedOrder(IReadOnlyList<Row> rows, string column, bool desc)
    {
        IOrderedEnumerable<Row> By<T>(Func<Row, T> key, IComparer<T>? comparer = null) =>
            (desc ? rows.OrderByDescending(key, comparer) : rows.OrderBy(key, comparer)).ThenBy(r => r.Id);

        IOrderedEnumerable<Row> ByDate(Func<Row, DateTime> date)
        {
            var datedFirst = rows.OrderBy(r => date(r) == NoDate ? 1 : 0);
            return (desc ? datedFirst.ThenByDescending(date) : datedFirst.ThenBy(date)).ThenBy(r => r.Id);
        }

        var ordered = column switch
        {
            "id" => desc ? rows.OrderByDescending(r => r.Id) : rows.OrderBy(r => r.Id),
            // "[ " (not fully allocated) before "[ ]" (the matched amount equals the amount)
            "allocationStatus" => By(r => r.AmtMatched == r.Amount ? 1 : 0),
            "customerFullName" => By(r => r.Customer, StringComparer.OrdinalIgnoreCase),
            "amount" => By(r => r.Amount),
            "contractState" => By(r => r.State),
            "entryDate" => By(r => r.Entry),
            "deliveredDate" => ByDate(r => r.Delivered),
            "writtenOffDate" => ByDate(r => r.WrittenOff),
            "rejectedDate" => ByDate(r => r.Rejected),
            "cancelledDate" => ByDate(r => r.Cancelled),
            "refundedDate" => ByDate(r => r.Refunded),
            "" => rows.OrderByDescending(r => r.Entry).ThenBy(r => r.Id),
            _ => throw new ArgumentOutOfRangeException(nameof(column), column, "No expected order is defined for this sort key of the Contracts grid.")
        };
        return ordered.Select(r => r.Id).ToList();
    }

    private Task<int> InsertContractAsync(int customerId, decimal amount, int state, DateTime entry,
        DateTime? delivered = null, DateTime? writtenOff = null, DateTime? rejected = null, DateTime? cancelled = null, DateTime? refunded = null,
        decimal amtMatched = 0m) =>
        _db.ScalarAsync<int>(@"
            INSERT dbo.contract (input_dt, input_user_id, contract_state, last_modified_by_id, last_updated_dt, stamp, is_active, is_deleted,
                                 delivered_dt, written_off_dt, rejected_dt, cancelled_dt, refunded_dt, amount, amt_matched)
            OUTPUT INSERTED.contract_id
            VALUES (@entry, @user, @state, @user, @entry, 0, 1, 0, @delivered, @writtenOff, @rejected, @cancelled, @refunded, @amount, @matched);",
            ("@entry", entry), ("@user", customerId), ("@state", state),
            ("@delivered", delivered ?? NoDate), ("@writtenOff", writtenOff ?? NoDate), ("@rejected", rejected ?? NoDate),
            ("@cancelled", cancelled ?? NoDate), ("@refunded", refunded ?? NoDate), ("@amount", amount), ("@matched", amtMatched));

    #endregion

    #region Helpers

    private async Task<HttpClient> AdminClientAsync(SqlServerWebAppFactory factory)
    {
        var (_, code) = await _db.CreateUserAsync(roleId: (int)UserRole.Administrator);
        return await SqlServerTestDatabase.LoginAsync(factory, code);
    }

    private static async Task<List<JsonElement>> GetItemsAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/contracts?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<(List<int> Ids, int TotalCount, int TotalPages)> GetAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/contracts?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return (body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetInt32()).ToList(),
            body.GetProperty("totalCount").GetInt32(), body.GetProperty("totalPages").GetInt32());
    }

    /// <summary>The contract IDs of the CSV export (first column), in the order of the file.</summary>
    private static async Task<List<int>> ExportedIdsAsync(HttpClient client, string query)
    {
        var response = await client.GetAsync("/api/contracts/export?" + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csv = await response.Content.ReadAsStringAsync();
        Assert.StartsWith("Id,", csv);
        return CsvIds(csv);
    }

    private static List<int> CsvIds(string csv) =>
        csv.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Skip(1)
            .Select(l => int.Parse(l.Split(',')[0], CultureInfo.InvariantCulture)).ToList();

    /// <summary>The contract IDs of every page of the grid (four per page), in the order shown.</summary>
    private static async Task<List<int>> AllGridIdsAsync(HttpClient client, string query)
    {
        var ids = new List<int>();
        for (var page = 1; ; page++)
        {
            var (pageIds, total, _) = await GetAsync(client, $"{query}&page={page}&pageSize=4");
            ids.AddRange(pageIds);
            if (pageIds.Count == 0 || ids.Count >= total) return ids;
        }
    }

    #endregion
}
