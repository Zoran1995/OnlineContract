using System.Net.Http.Json;
using System.Text.Json;
using OnlineContract.Helpers;
using Xunit;
using TaskStatus = OnlineContract.Helpers.TaskStatus;

namespace OnlineContract.Tests.SqlServer;

/// <summary>
/// Bug 2: the Status column of the System Process Log. The process log rows are dbo.task rows of the scheduled processes;
/// their status is dbo.task.status, a lookup_set_id of the TaskStatus set, and its text must come from dbo.lookup_set.
/// </summary>
public class ProcessLogSqlServerTests : IClassFixture<SqlServerTestDatabase>
{
    private static readonly DateTime Day = new(2025, 3, 14);
    private readonly SqlServerTestDatabase _db;

    public ProcessLogSqlServerTests(SqlServerTestDatabase db)
    {
        _db = db;
    }

    [SqlServerFact]
    public async Task Status_IsReadFromTaskStatus_AndItsTextFromTheTaskStatusLookup()
    {
        var statuses = new[] { TaskStatus.Started, TaskStatus.Cancelled, TaskStatus.Failed, TaskStatus.Successful, TaskStatus.Warning, TaskStatus.SuccessfulNothingProcessed };
        var taskIds = new Dictionary<int, TaskStatus>();
        for (var i = 0; i < statuses.Length; i++)
            taskIds[await InsertProcessTaskAsync(i % 2 == 0 ? "EOM Report Generation" : "Draft Contract Purge", statuses[i], Day.AddHours(i + 1))] = statuses[i];
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);

        var items = await GetItemsAsync(client, $"/api/processlog?dateFrom={Day:yyyy-MM-dd}&dateTo={Day:yyyy-MM-dd}&page=1&pageSize=50");

        Assert.Equal(taskIds.Keys.OrderBy(id => id), items.Select(i => i.GetProperty("id").GetInt32()).OrderBy(id => id));
        foreach (var item in items)
        {
            var id = item.GetProperty("id").GetInt32();
            var stored = await _db.ScalarAsync<int>("SELECT status FROM dbo.task WHERE task_id = @id", ("@id", id));
            var lookup = await _db.ScalarAsync<string>(
                "SELECT value FROM dbo.lookup_set WHERE set_name = N'TaskStatus' AND lookup_set_id = @status", ("@status", stored));
            Assert.Equal((int)taskIds[id], stored);
            Assert.Equal(stored, item.GetProperty("status").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(lookup));
            Assert.Equal(lookup, item.GetProperty("statusText").GetString());
        }
    }

    [SqlServerFact]
    public async Task StatusText_FollowsTheLookupValue_InsteadOfAHardcodedLabel()
    {
        var day = Day.AddDays(1);
        var taskId = await InsertProcessTaskAsync("Draft Contract Purge", TaskStatus.Warning, day.AddHours(2));
        var original = await _db.ScalarAsync<string>("SELECT value FROM dbo.lookup_set WHERE lookup_set_id = @id", ("@id", (int)TaskStatus.Warning));
        await _db.ExecuteAsync("UPDATE dbo.lookup_set SET value = N'Finished with warnings' WHERE lookup_set_id = @id", ("@id", (int)TaskStatus.Warning));
        try
        {
            await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
            var client = await AdminClientAsync(factory);

            var item = Assert.Single(await GetItemsAsync(client, $"/api/processlog?dateFrom={day:yyyy-MM-dd}&dateTo={day:yyyy-MM-dd}&page=1&pageSize=50"));

            Assert.Equal(taskId, item.GetProperty("id").GetInt32());
            Assert.Equal("Finished with warnings", item.GetProperty("statusText").GetString());
        }
        finally
        {
            await _db.ExecuteAsync("UPDATE dbo.lookup_set SET value = @value WHERE lookup_set_id = @id", ("@value", original), ("@id", (int)TaskStatus.Warning));
        }
    }

    [SqlServerFact]
    public async Task StatusFilter_AndStatusSorting_StillWork()
    {
        var day = Day.AddDays(2);
        var failed = await InsertProcessTaskAsync("EOM Report Generation", TaskStatus.Failed, day.AddHours(1));
        var successful = await InsertProcessTaskAsync("EOM Report Generation", TaskStatus.Successful, day.AddHours(2));
        var cancelled = await InsertProcessTaskAsync("Draft Contract Purge", TaskStatus.Cancelled, day.AddHours(3));
        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await AdminClientAsync(factory);
        var range = $"dateFrom={day:yyyy-MM-dd}&dateTo={day:yyyy-MM-dd}&page=1&pageSize=50";

        var onlyFailed = await GetItemsAsync(client, $"/api/processlog?{range}&statusId={(int)TaskStatus.Failed}");
        var ascending = await GetItemsAsync(client, $"/api/processlog?{range}&sortBy=status&sortDir=asc");
        var descending = await GetItemsAsync(client, $"/api/processlog?{range}&sortBy=status&sortDir=desc");

        Assert.Equal(new[] { failed }, onlyFailed.Select(i => i.GetProperty("id").GetInt32()));
        Assert.Equal("Failed", onlyFailed[0].GetProperty("statusText").GetString());
        Assert.Equal(new[] { cancelled, failed, successful }, ascending.Select(i => i.GetProperty("id").GetInt32()));
        Assert.Equal(new[] { successful, failed, cancelled }, descending.Select(i => i.GetProperty("id").GetInt32()));
    }

    private Task<int> InsertProcessTaskAsync(string process, TaskStatus status, DateTime inputDt) =>
        _db.ScalarAsync<int>(@"
            INSERT dbo.task (subject, comments, input_dt, assigned_to_user_id, initiated_by_user_id, priority, status, stamp)
            OUTPUT INSERTED.task_id
            VALUES (@subject, N'Integration test run', @input, 2, 2, @priority, @status, 0);",
            ("@subject", process), ("@input", inputDt), ("@priority", (int)TaskPriority.Low), ("@status", (int)status));

    private async Task<HttpClient> AdminClientAsync(SqlServerWebAppFactory factory)
    {
        var (_, code) = await _db.CreateUserAsync(roleId: (int)UserRole.Administrator);
        return await SqlServerTestDatabase.LoginAsync(factory, code);
    }

    private static async Task<List<JsonElement>> GetItemsAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.EnsureSuccessStatusCode();
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("items").EnumerateArray().ToList();
    }
}
