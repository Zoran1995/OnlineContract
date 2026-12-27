using System.Data;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using OnlineContract.Helpers;
using OnlineContract.Services;
using OnlineContract.Services.DraftPurge;
using OnlineContract.Services.Notifications;
using Xunit;
using TaskStatus = OnlineContract.Helpers.TaskStatus;

namespace OnlineContract.Tests.SqlServer;

/// <summary>
/// Draft Contract Purge and database scripts against a real SQL Server database (the error the user reported,
/// "DELETE failed because ... 'QUOTED_IDENTIFIER'", only exists on SQL Server).
/// </summary>
public class DraftPurgeSqlServerTests : IClassFixture<SqlServerTestDatabase>
{
    private const int Draft = (int)ContractState.Draft;
    private const int Submitted = (int)ContractState.Submitted;
    private static readonly TimeSpan RunTimeout = TimeSpan.FromMinutes(2);

    private readonly SqlServerTestDatabase _db;

    public DraftPurgeSqlServerTests(SqlServerTestDatabase db)
    {
        _db = db;
    }

    #region Database scripts

    [SqlServerFact]
    public async Task Scripts_RunLikeSqlcmdWithoutI_CreateEveryModuleWithQuotedIdentifierOn_AndSeedAllData()
    {
        Assert.Equal(0, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.sql_modules WHERE uses_quoted_identifier = 0 OR uses_ansi_nulls = 0"));
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT OBJECTPROPERTY(OBJECT_ID(N'dbo.usp_DeleteDraftContractsBatch'), 'ExecIsQuotedIdentOn')"));

        // seed.sql used to roll back completely (scheduler_process without id, approval_rule context 42 missing,
        // INSERT into dbo.contract with QUOTED_IDENTIFIER OFF)
        Assert.Equal(2, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.scheduler_process WHERE name IN (N'EOM Report Generation', N'Draft Contract Purge')"));
        Assert.Equal("Refund Payment", await _db.ScalarAsync<string>(
            "SELECT value FROM dbo.lookup_set WHERE lookup_set_id = @id", ("@id", (int)ApprovalRuleContext.RefundPayment)));
        Assert.Equal("Contract Write-Off", await _db.ScalarAsync<string>(
            "SELECT value FROM dbo.lookup_set WHERE lookup_set_id = @id", ("@id", (int)ApprovalRuleContext.ContractWriteOff)));
        Assert.Equal((int)ApprovalRuleContext.RefundPayment, await _db.ScalarAsync<int>(
            "SELECT approval_rule_context_id FROM dbo.approval_rule WHERE name = N'Refund Payment'"));
        Assert.Equal((int)ApprovalRuleContext.ContractWriteOff, await _db.ScalarAsync<int>(
            "SELECT approval_rule_context_id FROM dbo.approval_rule WHERE name = N'Contract Write-Off'"));

        // contract_det is created before product_variant; its FK used to abort the batch and skip the remaining constraints
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.foreign_keys WHERE name = N'FK_contract_det_product_variant'"));
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.key_constraints WHERE name = N'UQ_contract_det_contract_variant'"));
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.check_constraints WHERE name = N'CK_contract_det_item_state_set'"));

        // Without it every deleted contract scanned the whole note table twice (DELETE + FK check): ~40x slower purge
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.indexes WHERE name = N'IX_note_contract' AND object_id = OBJECT_ID(N'dbo.note')"));
    }

    [SqlServerFact]
    public async Task Scripts_CanBeRunAgainOnAnExistingDatabase()
    {
        // GetLocalTime is referenced by DEFAULT constraints; ALTER-ing it on a re-run failed with error 3729
        await _db.RunScriptFileAsync("schema.sql");
        await _db.RunScriptFileAsync("seed.sql");

        Assert.Equal(0, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM sys.sql_modules WHERE uses_quoted_identifier = 0 OR uses_ansi_nulls = 0"));
        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'"));
    }

    [SqlServerFact]
    public async Task DeleteProcedure_CreatedWithQuotedIdentifierOff_FailsWithTheReportedError()
    {
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var contractId = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));

        await RecreateDeleteProcedureAsync(quotedIdentifier: false);
        try
        {
            var ex = await Assert.ThrowsAsync<SqlException>(() => ExecuteDeleteProcedureAsync(contractId));
            Assert.Equal(1934, ex.Number);
            Assert.Contains("DELETE failed because the following SET options have incorrect settings: 'QUOTED_IDENTIFIER'", ex.Message);
            Assert.Equal(1, await CountContractAsync(contractId));
        }
        finally
        {
            await RecreateDeleteProcedureAsync(quotedIdentifier: true);
        }

        // The procedure exactly as schema.sql creates it deletes the same contract
        var (deleted, failed) = await ExecuteDeleteProcedureAsync(contractId);
        Assert.Equal(1, deleted);
        Assert.Equal(0, failed);
        Assert.Equal(0, await CountContractAsync(contractId));
    }

    #endregion

    #region Purge service

    [SqlServerFact]
    public async Task Purge_WhenProcedureWasCreatedWithQuotedIdentifierOff_FailsWithAClearMessage_AndFinishesTheRun()
    {
        await ResetPurgeProcessAsync();
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var contractId = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));

        await RecreateDeleteProcedureAsync(quotedIdentifier: false);
        try
        {
            var result = await RunPurgeAsync(DraftPurgeMode.Manual);

            Assert.False(result.Success);
            Assert.Equal(DraftPurgeStatus.Failed, result.Status);
            Assert.Contains("QUOTED_IDENTIFIER", result.ErrorMessage);
            Assert.Contains("Database/schema.sql", result.ErrorMessage);
            Assert.Equal(1, await CountContractAsync(contractId));
            Assert.Equal((int)TaskStatus.Failed, await LatestPurgeTaskStatusAsync());
            Assert.False(await IsPurgeProcessRunningAsync());
        }
        finally
        {
            await RecreateDeleteProcedureAsync(quotedIdentifier: true);
        }
    }

    [SqlServerFact]
    public async Task Purge_DeletesDraftsNotChangedFor30Days_WithTheirChildRows_AndKeepsEverythingElse()
    {
        await ResetPurgeProcessAsync();
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var oldDraft = await InsertContractAsync(userId, Draft, DaysAgo(45), DaysAgo(40));
        await InsertChildRowsAsync(oldDraft);
        var draftUnchangedFor31Days = await InsertContractAsync(userId, Draft, DaysAgo(31), DaysAgo(31));
        var oldDraftChangedRecently = await InsertContractAsync(userId, Draft, DaysAgo(60), DaysAgo(2));
        var draftUnchangedFor29Days = await InsertContractAsync(userId, Draft, DaysAgo(29), DaysAgo(29));
        var newDraft = await InsertContractAsync(userId, Draft, DaysAgo(1), DaysAgo(1));
        var oldSubmitted = await InsertContractAsync(userId, Submitted, DaysAgo(60), DaysAgo(60));
        var oldInactiveDraft = await InsertContractAsync(userId, Draft, DaysAgo(60), DaysAgo(60), isActive: false);
        var oldDeletedDraft = await InsertContractAsync(userId, Draft, DaysAgo(60), DaysAgo(60), isActive: false, isDeleted: true);

        var result = await RunPurgeAsync(DraftPurgeMode.Scheduled);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(DraftPurgeStatus.Successful, result.Status);
        Assert.Equal(0, result.FailedCount);
        Assert.True(result.DeletedCount >= 2);

        Assert.Equal(0, await CountContractAsync(oldDraft));
        foreach (var table in new[] { "contract_det", "note", "task", "payment" })
            Assert.Equal(0, await CountRowsForContractAsync(table, oldDraft));
        Assert.Equal(0, await CountContractAsync(draftUnchangedFor31Days));

        foreach (var kept in new[] { oldDraftChangedRecently, draftUnchangedFor29Days, newDraft, oldSubmitted, oldInactiveDraft, oldDeletedDraft })
            Assert.Equal(1, await CountContractAsync(kept));
        // seed.sql's placeholder contract 0 (Draft, 1900-01-01) is never purged
        Assert.Equal(1, await CountContractAsync(0));

        Assert.Equal(1, await _db.ScalarAsync<int>(
            "SELECT COUNT(*) FROM dbo.event_log WHERE description = N'Contract ' + CAST(@id AS NVARCHAR(20)) + N' has been deleted.'",
            ("@id", oldDraft)));
        Assert.Equal((int)TaskStatus.Successful, await LatestPurgeTaskStatusAsync());
        Assert.False(await IsPurgeProcessRunningAsync());
        var nextRun = await _db.ScalarAsync<DateTime>("SELECT next_run_dt FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'");
        Assert.Equal(DraftContractPurgeService.GetNextRunAt0300(DateTime.Now), nextRun, TimeSpan.FromMinutes(5));
    }

    [SqlServerFact]
    public async Task Purge_ContractThatCannotBeDeleted_IsCountedAsFailedOnce_AndTheRunEndsWithWarning()
    {
        await ResetPurgeProcessAsync();
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var blocked = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));
        var deletable = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));
        // A table the procedure does not know about still references the contract, so its DELETE fails (FK)
        await _db.ExecuteAsync(
            "CREATE TABLE dbo.it_purge_blocker (contract_id INT NOT NULL REFERENCES dbo.contract(contract_id)); " +
            "INSERT dbo.it_purge_blocker (contract_id) VALUES (@id);", ("@id", blocked));
        try
        {
            // A contract that failed used to be selected again forever, so this run never ended
            var result = await RunPurgeAsync(DraftPurgeMode.Scheduled);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(DraftPurgeStatus.Warning, result.Status);
            Assert.Equal(1, result.FailedCount);
            Assert.True(result.DeletedCount >= 1);
            Assert.Equal(1, await CountContractAsync(blocked));
            Assert.Equal(0, await CountContractAsync(deletable));
            Assert.Equal(1, await _db.ScalarAsync<int>(
                "SELECT COUNT(*) FROM dbo.event_log WHERE event_type = 4 AND description LIKE N'Contract ' + CAST(@id AS NVARCHAR(20)) + N' cannot be deleted:%'",
                ("@id", blocked)));
            Assert.Equal((int)TaskStatus.Warning, await LatestPurgeTaskStatusAsync());
            Assert.False(await IsPurgeProcessRunningAsync());
        }
        finally
        {
            await _db.ExecuteAsync("DROP TABLE IF EXISTS dbo.it_purge_blocker;");
        }
    }

    [SqlServerFact]
    public async Task Purge_TaskCancelledFromTheUi_StopsTheRun_AndKeepsCancelledStatus()
    {
        await ResetPurgeProcessAsync();
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var draft = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));
        // Same effect as Cancel on the Processes / Process Log page right after the run started
        await _db.ExecuteBatchAsync(@"
            CREATE OR ALTER TRIGGER dbo.trg_it_cancel_purge ON dbo.event_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE description LIKE N'Draft Contract Purge has been initiated%')
                    UPDATE dbo.task SET status = 34, completed_dt = dbo.GetLocalTime()
                    WHERE subject = N'Draft Contract Purge' AND status = 31;
            END");
        try
        {
            var result = await RunPurgeAsync(DraftPurgeMode.Manual);

            Assert.True(result.Cancelled);
            Assert.Equal(DraftPurgeStatus.Cancelled, result.Status);
            Assert.Equal(0, result.DeletedCount);
            Assert.Equal(1, await CountContractAsync(draft));
            Assert.Equal((int)TaskStatus.Cancelled, await LatestPurgeTaskStatusAsync());
            Assert.False(await IsPurgeProcessRunningAsync());
        }
        finally
        {
            await _db.ExecuteAsync("DROP TRIGGER IF EXISTS dbo.trg_it_cancel_purge;");
        }
    }

    [SqlServerFact]
    public async Task Purge_InterruptedByShutdownDuringABatch_RecordsTheFailure_AndRollsBackOnlyTheContractInProgress()
    {
        await ResetPurgeProcessAsync();
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var inProgress = await InsertContractAsync(userId, Draft, DaysAgo(40), DaysAgo(40));
        await InsertChildRowsAsync(inProgress);

        // Another session locks the contract's payment, so the procedure waits inside the contract's transaction
        // (after deleting its task, notes and items) until the application shuts down.
        await using var blocker = await _db.OpenAsync();
        await using var lockTransaction = (SqlTransaction)await blocker.BeginTransactionAsync();
        await using (var lockPayment = blocker.CreateCommand())
        {
            lockPayment.Transaction = lockTransaction;
            lockPayment.CommandText = "UPDATE dbo.payment SET stamp = stamp WHERE contract_id = @id;";
            lockPayment.Parameters.AddWithValue("@id", inProgress);
            await lockPayment.ExecuteNonQueryAsync();
        }
        DraftContractPurgeResult result;
        try
        {
            using var shutdown = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            result = await RunPurgeAsync(DraftPurgeMode.Scheduled, shutdown.Token);
        }
        finally
        {
            await lockTransaction.RollbackAsync();
        }

        try
        {
            Assert.False(result.Success);
            Assert.Equal(DraftPurgeStatus.Failed, result.Status);
            Assert.Contains("shutting down", result.ErrorMessage);

            // The final status is committed: it used to run inside the interrupted contract's still open transaction
            // and was rolled back later, leaving the process "running" (every later run was then blocked).
            Assert.Equal((int)TaskStatus.Failed, await LatestPurgeTaskStatusAsync());
            Assert.False(await IsPurgeProcessRunningAsync());
            Assert.Equal(1, await CountContractAsync(inProgress));
            foreach (var table in new[] { "contract_det", "note", "task", "payment" })
                Assert.Equal(1, await CountRowsForContractAsync(table, inProgress));
        }
        finally
        {
            await ResetPurgeProcessAsync();
        }
    }

    [SqlServerFact]
    public async Task Purge_WhenAnotherRunIsInProgress_LeavesTheProcessAndTasksUntouched()
    {
        var startedAt = DateTime.Now.AddMinutes(-5);
        startedAt = startedAt.AddTicks(-(startedAt.Ticks % TimeSpan.TicksPerSecond));
        await _db.ExecuteAsync(
            "UPDATE dbo.task SET status = 34 WHERE subject = N'Draft Contract Purge' AND status IN (30, 31); " +
            "UPDATE dbo.scheduler_process SET last_start_dt = @start, last_end_dt = NULL WHERE name = N'Draft Contract Purge';",
            ("@start", startedAt));
        var tasksBefore = await CountPurgeTasksAsync();
        try
        {
            var result = await RunPurgeAsync(DraftPurgeMode.Scheduled);

            Assert.False(result.Started);
            Assert.False(result.Success);
            Assert.Equal(tasksBefore, await CountPurgeTasksAsync());
            // The run in progress still owns the process record (it used to be marked as finished here)
            Assert.True(await IsPurgeProcessRunningAsync());
            Assert.Equal(startedAt, await _db.ScalarAsync<DateTime>(
                "SELECT last_start_dt FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'"), TimeSpan.FromSeconds(1));
        }
        finally
        {
            await ResetPurgeProcessAsync();
        }
    }

    [SqlServerFact]
    public async Task Purge_FinishingRun_DoesNotOverwriteChangesMadeToTheProcessMeanwhile()
    {
        await ResetPurgeProcessAsync();
        // An administrator deactivates the process while the run is in progress
        await _db.ExecuteBatchAsync(@"
            CREATE OR ALTER TRIGGER dbo.trg_it_deactivate_purge ON dbo.event_log AFTER INSERT AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM inserted WHERE description LIKE N'Draft Contract Purge has been initiated%')
                    UPDATE dbo.scheduler_process SET is_active = 0 WHERE name = N'Draft Contract Purge';
            END");
        try
        {
            var result = await RunPurgeAsync(DraftPurgeMode.Manual);

            Assert.True(result.Success, result.ErrorMessage);
            Assert.False(await _db.ScalarAsync<bool>("SELECT is_active FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'"));
            Assert.False(await IsPurgeProcessRunningAsync());
        }
        finally
        {
            await _db.ExecuteAsync("DROP TRIGGER IF EXISTS dbo.trg_it_deactivate_purge;");
            await ResetPurgeProcessAsync();
        }
    }

    #endregion

    #region Manual run (Processes page) and scheduler

    [SqlServerFact]
    public async Task ManualRun_FromTheProcessesPage_ReturnsAccepted_AndPurgesInTheBackground()
    {
        await ResetPurgeProcessAsync();
        var (_, adminCode) = await CreateUserAsync(roleId: 8);
        var (customerId, _) = await CreateUserAsync(roleId: 5);
        var oldDraft = await InsertContractAsync(customerId, Draft, DaysAgo(40), DaysAgo(40));
        await InsertChildRowsAsync(oldDraft);
        var recentDraft = await InsertContractAsync(customerId, Draft, DaysAgo(3), DaysAgo(3));
        var processId = await _db.ScalarAsync<int>("SELECT scheduler_process_id FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'");

        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var client = await LoginAsync(factory, adminCode);

        var response = await client.PostAsync($"/api/processes/{processId}/run", null);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True(body.GetProperty("success").GetBoolean());
        Assert.Equal("Started", body.GetProperty("status").GetString());

        var run = factory.Services.GetRequiredService<IBackgroundProcessRunner>().GetRun(DraftContractPurgeService.ProcessName);
        Assert.NotNull(run);
        await run!.WaitAsync(RunTimeout);

        Assert.Equal(0, await CountContractAsync(oldDraft));
        foreach (var table in new[] { "contract_det", "note", "task", "payment" })
            Assert.Equal(0, await CountRowsForContractAsync(table, oldDraft));
        Assert.Equal(1, await CountContractAsync(recentDraft));
        Assert.Equal((int)TaskStatus.Successful, await LatestPurgeTaskStatusAsync());

        // The Processes grid shows the run as finished
        var list = await client.GetFromJsonAsync<JsonElement>("/api/processes?page=1&pageSize=10");
        var row = list.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetInt32() == processId);
        Assert.False(row.GetProperty("isRunning").GetBoolean());
    }

    [SqlServerFact]
    public async Task Scheduler_WhenTheDueRunIsRejectedBeforeStarting_MovesNextRunForward()
    {
        // Looks like a crashed run: started, not finished, no pending task. The scheduled run is due.
        await _db.ExecuteAsync(
            "UPDATE dbo.task SET status = 34 WHERE subject = N'Draft Contract Purge' AND status IN (30, 31); " +
            "UPDATE dbo.scheduler_process SET last_start_dt = DATEADD(MINUTE, -10, GETDATE()), last_end_dt = NULL, " +
            "next_run_dt = DATEADD(MINUTE, -1, GETDATE()), is_active = 1 WHERE name = N'Draft Contract Purge';");
        var tasksBefore = await CountPurgeTasksAsync();

        await using var factory = new SqlServerWebAppFactory(_db.ConnectionString);
        var scheduler = new DraftContractPurgeScheduler(factory.Services, NullLogger<DraftContractPurgeScheduler>.Instance);
        await scheduler.StartAsync(CancellationToken.None);
        try
        {
            // next_run_dt used to stay in the past, so the scheduler retried the purge every 100 ms
            var deadline = DateTime.UtcNow.AddSeconds(30);
            DateTime? nextRun;
            do
            {
                await Task.Delay(200);
                nextRun = await _db.ScalarAsync<DateTime?>("SELECT next_run_dt FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'");
            }
            while ((nextRun == null || nextRun <= DateTime.Now) && DateTime.UtcNow < deadline);

            Assert.NotNull(nextRun);
            Assert.True(nextRun > DateTime.Now, $"next_run_dt was not moved forward: {nextRun}");
            Assert.Equal(tasksBefore, await CountPurgeTasksAsync());
            Assert.True(await IsPurgeProcessRunningAsync());
        }
        finally
        {
            await scheduler.StopAsync(CancellationToken.None);
            await ResetPurgeProcessAsync();
        }
    }

    #endregion

    #region Item workflow function

    [SqlServerFact]
    public async Task ItemNextStateFunction_ExistsInSchema_AndDrivesTheItemWorkflow()
    {
        var (userId, _) = await CreateUserAsync(roleId: 5);
        var contractId = await InsertContractAsync(userId, Submitted, DaysAgo(1), DaysAgo(1));
        var itemId = await InsertChildRowsAsync(contractId, itemStateId: (int)ProductStateInOrder.Submitted);
        await _db.ExecuteAsync(
            "INSERT dbo.contract_state_transition (from_state_id, to_state_id) VALUES (23, 24), (23, 25);");
        try
        {
            await using (var connection = await _db.OpenAsync())
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = "SELECT next_state_name FROM dbo.ufn_item_next_state_names(23) ORDER BY next_state_id";
                var names = new List<string>();
                await using var reader = await command.ExecuteReaderAsync();
                while (await reader.ReadAsync()) names.Add(reader.GetString(0));
                Assert.Equal(new[] { "Accepted", "Rejected" }, names);
            }

            await using var context = _db.CreateDbContext();
            var (newId, newName) = await new ContractItemWorkflowService(context).SetStateAsync(itemId, (int)ProductStateInOrder.Accepted, userId);

            Assert.Equal((int)ProductStateInOrder.Accepted, newId);
            Assert.Equal("Accepted", newName);
            Assert.Equal((int)ProductStateInOrder.Accepted, await _db.ScalarAsync<int>(
                "SELECT item_state_id FROM dbo.contract_det WHERE contract_det_id = @id", ("@id", itemId)));
        }
        finally
        {
            await _db.ExecuteAsync("DELETE FROM dbo.contract_state_transition WHERE from_state_id = 23 AND to_state_id IN (24, 25);");
        }
    }

    #endregion

    #region Helpers

    private static DateTime DaysAgo(int days)
    {
        var value = DateTime.Now.AddDays(-days);
        return value.AddTicks(-(value.Ticks % TimeSpan.TicksPerSecond));
    }

    private async Task<(int Id, string Code)> CreateUserAsync(int roleId)
    {
        var code = "it" + Guid.NewGuid().ToString("N")[..20];
        var id = await _db.ScalarAsync<int>(@"
            INSERT dbo.ax_user (first_name, last_name, code, password, is_active, is_deleted, email, stamp, phone_number,
                                is_group, owner_id, created_dt, password_dt, city, street_address, postal_code, role_id,
                                input_user_id, is_temp_password)
            OUTPUT INSERTED.ax_user_id
            VALUES (N'Test', N'User', @code, @password, 1, 0, @email, 0, N'+381611111111',
                    0, 0, GETDATE(), GETDATE(), N'Belgrade', N'Test street 1', N'11000', @role, 0, 0);",
            ("@code", code), ("@password", PasswordHelper.HashPassword(TestUsers.Password)),
            ("@email", code + "@example.com"), ("@role", roleId));
        return (id, code);
    }

    private Task<int> InsertContractAsync(int userId, int state, DateTime inputDt, DateTime lastUpdatedDt, bool isActive = true, bool isDeleted = false) =>
        _db.ScalarAsync<int>(@"
            INSERT dbo.contract (input_dt, input_user_id, contract_state, last_modified_by_id, last_updated_dt, stamp,
                                 is_active, is_deleted, amount, amt_matched)
            OUTPUT INSERTED.contract_id
            VALUES (@input, @user, @state, @user, @updated, 0, @active, @deleted, 100, 0);",
            ("@input", inputDt), ("@user", userId), ("@state", state), ("@updated", lastUpdatedDt),
            ("@active", isActive), ("@deleted", isDeleted));

    /// <summary>Adds an item (with its product/variant), a note, a task and a payment to the contract; returns the item id.</summary>
    private Task<int> InsertChildRowsAsync(int contractId, int itemStateId = (int)ProductStateInOrder.Draft) =>
        _db.ScalarAsync<int>(@"
            DECLARE @product TABLE (id INT);
            DECLARE @variant TABLE (id INT);
            DECLARE @item TABLE (id INT);
            INSERT dbo.product (name, input_user_id, last_modified_by_id) OUTPUT INSERTED.product_id INTO @product VALUES (N'IT product', 2, 2);
            INSERT dbo.product_variant (product_id, size, color, amount, input_user_id, last_modified_by_id)
                OUTPUT INSERTED.product_variant_id INTO @variant
                SELECT id, N'M', N'Red', 10, 2, 2 FROM @product;
            INSERT dbo.contract_det (contract_id, product_variant_id, quantity, amount, product_name, size, color,
                                     item_state_id, input_user_id, last_modified_by_id, stamp)
                OUTPUT INSERTED.contract_det_id INTO @item
                SELECT @contract, id, 1, 10, N'IT product', N'M', N'Red', @itemState, 2, 2, 0 FROM @variant;
            INSERT dbo.note (contract_id, subject, input_user_id, last_modified_by_id, comment)
                VALUES (@contract, N'IT note', 2, 2, N'Integration test');
            INSERT dbo.task (subject, comments, assigned_to_user_id, initiated_by_user_id, priority, status, contract_id)
                VALUES (N'IT task', N'', 2, 2, 29, 30, @contract);
            INSERT dbo.payment (contract_id, provider, external_order_id, amt_gross, currency, status)
                VALUES (@contract, N'WSPay', @externalOrder, 10, N'RSD', N'Pending');
            SELECT id FROM @item;",
            ("@contract", contractId), ("@itemState", itemStateId), ("@externalOrder", "IT-" + Guid.NewGuid().ToString("N")));

    private Task<int> CountContractAsync(int contractId) =>
        _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.contract WHERE contract_id = @id", ("@id", contractId));

    private Task<int> CountRowsForContractAsync(string table, int contractId) =>
        _db.ScalarAsync<int>($"SELECT COUNT(*) FROM dbo.{table} WHERE contract_id = @id", ("@id", contractId));

    private Task<int> CountPurgeTasksAsync() =>
        _db.ScalarAsync<int>("SELECT COUNT(*) FROM dbo.task WHERE subject = N'Draft Contract Purge'");

    private Task<int?> LatestPurgeTaskStatusAsync() =>
        _db.ScalarAsync<int?>("SELECT TOP 1 status FROM dbo.task WHERE subject = N'Draft Contract Purge' ORDER BY task_id DESC");

    private async Task<bool> IsPurgeProcessRunningAsync() =>
        await _db.ScalarAsync<int>(@"
            SELECT CASE WHEN last_start_dt > '1901-01-01' AND (last_end_dt IS NULL OR last_end_dt < last_start_dt) THEN 1 ELSE 0 END
            FROM dbo.scheduler_process WHERE name = N'Draft Contract Purge'") == 1;

    private Task ResetPurgeProcessAsync() =>
        _db.ExecuteAsync(@"
            UPDATE dbo.task SET status = 34 WHERE subject = N'Draft Contract Purge' AND status IN (30, 31);
            UPDATE dbo.scheduler_process
               SET last_start_dt = '1900-01-01', last_end_dt = '1900-01-01', next_run_dt = DATEADD(DAY, 1, GETDATE()), is_active = 1
             WHERE name = N'Draft Contract Purge';");

    private async Task<DraftContractPurgeResult> RunPurgeAsync(DraftPurgeMode mode, CancellationToken ct = default)
    {
        await using var context = _db.CreateDbContext();
        var service = new DraftContractPurgeService(context, new NotificationService());
        return await service.ExecuteAsync(new DraftContractPurgeRequest { Mode = mode, TriggeredByUserId = 2 }, ct).WaitAsync(RunTimeout);
    }

    private async Task RecreateDeleteProcedureAsync(bool quotedIdentifier)
    {
        var batch = SqlServerTestDatabase.SplitBatches(SqlServerTestDatabase.ReadScript("schema.sql"))
            .Single(b => b.Contains("CREATE OR ALTER PROCEDURE [dbo].[usp_DeleteDraftContractsBatch]"));
        await _db.ExecuteBatchAsync(batch, quotedIdentifier);
    }

    private async Task<(int Deleted, int Failed)> ExecuteDeleteProcedureAsync(params int[] contractIds)
    {
        var ids = new DataTable();
        ids.Columns.Add("contract_id", typeof(int));
        foreach (var id in contractIds) ids.Rows.Add(id);

        await using var connection = await _db.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = "dbo.usp_DeleteDraftContractsBatch";
        command.Parameters.Add(new SqlParameter("@ContractIds", SqlDbType.Structured) { TypeName = "dbo.ContractIdList", Value = ids });
        var deleted = new SqlParameter("@DeletedCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
        var failed = new SqlParameter("@FailedCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
        command.Parameters.Add(deleted);
        command.Parameters.Add(failed);
        await command.ExecuteNonQueryAsync();
        return ((int)deleted.Value, (int)failed.Value);
    }

    private static async Task<HttpClient> LoginAsync(SqlServerWebAppFactory factory, string code)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.PostAsJsonAsync("/api/login", new { Code = code, Password = TestUsers.Password });
        login.EnsureSuccessStatusCode();
        var cookie = login.Headers.GetValues("Set-Cookie")
            .Select(c => c.Split(';')[0].Trim())
            .First(c => c.StartsWith(".OnlineContract.Auth=", StringComparison.Ordinal));
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    #endregion
}
