using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using OnlineContract.Services.Notifications;
using System.Data;

namespace OnlineContract.Services.DraftPurge
{
    /// <summary>
    /// Service interface for the Draft Contract Purge process.
    /// </summary>
    public interface IDraftContractPurgeService
    {
        /// <summary>
        /// Executes the Draft Contract Purge process.
        /// </summary>
        Task<DraftContractPurgeResult> ExecuteAsync(DraftContractPurgeRequest request, CancellationToken ct = default);

        /// <summary>
        /// Checks if a task related to this process exists with Not Started or Started status.
        /// </summary>
        Task<bool> HasPendingTaskAsync(CancellationToken ct = default);
    }

    /// <summary>
    /// Service that orchestrates the Draft Contract Purge process.
    /// Deletes Draft contracts that have not been changed for more than 30 days, with all their dependent records.
    /// </summary>
    public class DraftContractPurgeService : IDraftContractPurgeService
    {
        private readonly AppDbContext _db;
        private readonly INotificationService _notificationService;

        public const string ProcessName = "Draft Contract Purge";
        private const int SystemUserId = 2;
        private const int BatchSize = 5000;
        private const int DaysOld = 30;

        // Makes "is it running? -> mark started" atomic between the scheduler and a manual run in this app instance,
        // otherwise both could pass the running check before either marks the process as started.
        private static readonly SemaphoreSlim StartGate = new(1, 1);

        public DraftContractPurgeService(
            AppDbContext db,
            INotificationService notificationService)
        {
            _db = db;
            _notificationService = notificationService;
        }

        public async Task<DraftContractPurgeResult> ExecuteAsync(DraftContractPurgeRequest request, CancellationToken ct = default)
        {
            var startTime = DateTime.Now;
            var result = new DraftContractPurgeResult { Success = true };
            int? taskId = null;
            SchedulerProcess? process = null;
            // True once this run has marked the process as started; only then may it finalize the process/task.
            var runStarted = false;

            var initiatedByUserId = request.Mode == DraftPurgeMode.Scheduled
                ? SystemUserId
                : request.TriggeredByUserId;

            try
            {
                await StartGate.WaitAsync(ct);
                try
                {
                    // Get or update scheduler process with concurrency lock
                    process = await GetSchedulerProcessWithLockAsync(ct);
                    if (process == null)
                    {
                        result.Success = false;
                        result.ErrorMessage = "Scheduler process not found.";
                        return result;
                    }

                    // Check if already running. The other run owns the process record, so this one must not touch it.
                    if (IsProcessRunning(process))
                    {
                        result.Success = false;
                        result.ErrorMessage = "Process is already running.";
                        SendAlreadyRunningNotification(initiatedByUserId);
                        return result;
                    }

                    // Mark process as started
                    await UpdateProcessOnStartAsync(process, ct);
                    runStarted = true;
                    result.Started = true;
                }
                finally
                {
                    StartGate.Release();
                }

                // Create task with Started status
                taskId = await CreateTaskAsync(initiatedByUserId, ct);

                // Log initiation
                var modeStr = request.Mode.ToString();
                await LogEventAsync(EventType.Information,
                    $"Draft Contract Purge has been initiated (mode: {modeStr}).",
                    null, initiatedByUserId, ct);

                // Send notification for manual runs
                if (request.Mode == DraftPurgeMode.Manual)
                {
                    SendStartNotification(initiatedByUserId);
                }

                // Execute the purge in batches
                await ExecutePurgeAsync(result, initiatedByUserId, taskId, ct);
            }
            catch (Exception ex)
            {
                result.Success = false;
                // Application shutdown cancels the running batch: the contract being deleted is rolled back and
                // the remaining drafts are deleted by the next run.
                result.ErrorMessage = ct.IsCancellationRequested ? InterruptedMessage : ex.Message;
                await LogEventAsync(EventType.Error,
                    $"Draft Contract Purge failed: {result.ErrorMessage}",
                    ex.ToString(), initiatedByUserId, ct);
            }
            finally
            {
                result.Duration = DateTime.Now - startTime;

                if (runStarted)
                {
                    // Finalization must happen even when the run was cancelled, otherwise the process stays "running"
                    // forever and blocks every later run, so it does not use the (possibly cancelled) token.
                    var noCancel = CancellationToken.None;
                    await DiscardOpenTransactionAsync();

                    // Update task status
                    if (taskId.HasValue)
                    {
                        var taskStatusId = await GetTaskStatusIdAsync(result.Status, noCancel);
                        await UpdateTaskAsync(taskId.Value, taskStatusId, noCancel);
                    }

                    // Update scheduler process
                    if (process != null)
                    {
                        await UpdateProcessOnFinishAsync(process, noCancel);
                    }

                    // Log summary
                    await LogEventAsync(EventType.Information,
                        $"Successfully processed: {result.DeletedCount}",
                        null, initiatedByUserId, noCancel);
                    await LogEventAsync(result.FailedCount > 0 ? EventType.Warning : EventType.Information,
                        $"Unsuccessfully processed: {result.FailedCount}",
                        null, initiatedByUserId, noCancel);

                    // Log completion
                    var statusStr = result.Status.ToString();
                    var durationFmt = DateRangeHelper.FormatDuration(result.Duration);
                    await LogEventAsync(
                        result.Status switch
                        {
                            DraftPurgeStatus.Successful => EventType.Information,
                            DraftPurgeStatus.SuccessfulNothingProcessed => EventType.Information,
                            DraftPurgeStatus.Warning => EventType.Warning,
                            DraftPurgeStatus.Cancelled => EventType.Warning,
                            _ => EventType.Error
                        },
                        $"Draft Contract Purge completed with status: {statusStr}. Duration: {durationFmt}.",
                        null, initiatedByUserId, noCancel);

                    // Send completion notification
                    SendCompletionNotification(initiatedByUserId, result);
                }
                else if (!result.Success)
                {
                    // Nothing was started (already running, process missing or failed before start).
                    await LogEventAsync(EventType.Warning,
                        $"Draft Contract Purge was not started: {result.ErrorMessage}",
                        null, initiatedByUserId, CancellationToken.None);
                }
            }

            return result;
        }

        public async Task<bool> HasPendingTaskAsync(CancellationToken ct = default)
        {
            // Resolve TaskStatus IDs for 'Not Started' and 'Started' from lookup_set
            var notStartedId = await GetLookupIdAsync("TaskStatus", "Not Started", ct);
            var startedId = await GetLookupIdAsync("TaskStatus", "Started", ct);

            var pendingStatusIds = new List<int>();
            if (notStartedId.HasValue) pendingStatusIds.Add(notStartedId.Value);
            if (startedId.HasValue) pendingStatusIds.Add(startedId.Value);

            // Fallback to hardcoded IDs if lookup fails
            if (pendingStatusIds.Count == 0)
            {
                pendingStatusIds.Add((int)Helpers.TaskStatus.NotStarted);
                pendingStatusIds.Add((int)Helpers.TaskStatus.Started);
            }

            return await _db.Tasks
                .AsNoTracking()
                .AnyAsync(t => t.Subject == ProcessName
                            && pendingStatusIds.Contains(t.Status)
                            && t.ContractId == null
                            && t.AssignedToUserId == SystemUserId, ct);
        }

        private async Task ExecutePurgeAsync(DraftContractPurgeResult result, int userId, int? taskId, CancellationToken ct)
        {
            await EnsureDeleteProcedureSettingsAsync(ct);

            // Resolve Draft state ID
            var draftStateId = await GetLookupIdAsync("ContractState", "Draft", ct) ?? (int)ContractState.Draft;

            // Keyset paging by contract_id: contracts that could not be deleted are not selected again,
            // so the loop always ends (previously a failing contract was retried forever).
            var afterContractId = 0;
            while (!ct.IsCancellationRequested)
            {
                // Cancel on the Processes / Process Log page sets this run's task to Cancelled; stop between batches.
                if (taskId.HasValue && await IsTaskCancelledAsync(taskId.Value, ct))
                {
                    result.Cancelled = true;
                    break;
                }

                // Get batch of candidate contract IDs using sargable query
                var candidateIds = await GetPurgeCandidatesAsync(draftStateId, afterContractId, ct);

                if (candidateIds.Count == 0)
                    break;

                // Delete batch using stored procedure
                var (deleted, failed) = await DeleteBatchAsync(candidateIds, userId, ct);

                result.DeletedCount += deleted;
                result.FailedCount += failed;
                afterContractId = candidateIds[^1];

                // Note: Individual contract deletions are logged in the stored procedure
            }

            if (ct.IsCancellationRequested && !result.Cancelled)
            {
                // Application shutdown: the remaining drafts are left for the next run
                result.Success = false;
                result.ErrorMessage = InterruptedMessage;
            }
        }

        private const string InterruptedMessage =
            "The run was interrupted because the application is shutting down. The remaining drafts will be deleted by the next run.";

        /// <summary>
        /// A batch interrupted by a cancel or command timeout could leave the current contract's transaction open on
        /// this connection; the finalization would then run inside it and be rolled back later (the process would stay
        /// "running" and block every later run). Roll such a transaction back first.
        /// </summary>
        private async Task DiscardOpenTransactionAsync()
        {
            try
            {
                if (!_db.Database.IsSqlServer()) return;
                var connection = _db.Database.GetDbConnection();
                if (connection.State != ConnectionState.Open) return;
                using var command = connection.CreateCommand();
                command.CommandText = "IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;";
                await command.ExecuteNonQueryAsync(CancellationToken.None);
            }
            catch
            {
                // A broken connection is not reused; closing it ends its session and any open transaction
                try { await _db.Database.CloseConnectionAsync(); } catch { }
            }
        }

        private async Task<bool> IsTaskCancelledAsync(int taskId, CancellationToken ct)
        {
            var cancelledId = await GetLookupIdAsync("TaskStatus", "Cancelled", ct) ?? (int)Helpers.TaskStatus.Cancelled;
            return await _db.Tasks.AsNoTracking().AnyAsync(t => t.Id == taskId && t.Status == cancelledId, ct);
        }

        /// <summary>
        /// A stored procedure keeps the QUOTED_IDENTIFIER / ANSI_NULLS values it was created with. If it was created
        /// with either OFF (e.g. by sqlcmd without -I), SQL Server rejects its DELETE on dbo.contract (filtered indexes)
        /// with an unclear error, so fail fast with a message that says how to fix it.
        /// </summary>
        private async Task EnsureDeleteProcedureSettingsAsync(CancellationToken ct)
        {
            if (!_db.Database.IsSqlServer()) return;

            var connection = _db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(ct);

            using var command = connection.CreateCommand();
            command.CommandText = @"
                SELECT OBJECTPROPERTY(OBJECT_ID(N'dbo.usp_DeleteDraftContractsBatch'), 'ExecIsQuotedIdentOn'),
                       OBJECTPROPERTY(OBJECT_ID(N'dbo.usp_DeleteDraftContractsBatch'), 'ExecIsAnsiNullsOn')";
            using var reader = await command.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct) || reader.IsDBNull(0))
                throw new InvalidOperationException("Stored procedure dbo.usp_DeleteDraftContractsBatch does not exist. Run Database/schema.sql.");

            var quotedIdentifierOn = Convert.ToInt32(reader.GetValue(0)) == 1;
            var ansiNullsOn = !reader.IsDBNull(1) && Convert.ToInt32(reader.GetValue(1)) == 1;
            if (!quotedIdentifierOn || !ansiNullsOn)
                throw new InvalidOperationException(
                    "Stored procedure dbo.usp_DeleteDraftContractsBatch was created with QUOTED_IDENTIFIER or ANSI_NULLS OFF, " +
                    "so SQL Server rejects its DELETE statements. Re-run Database/schema.sql to recreate it with the correct settings.");
        }

        private async Task<List<int>> GetPurgeCandidatesAsync(int draftStateId, int afterContractId, CancellationToken ct)
        {
            // A draft is purged when it has not been changed for more than 30 days
            // (last change = last_updated_dt, or input_dt when the draft was never changed).
            var sql = @"
                SELECT TOP (@BatchSize) c.contract_id
                FROM dbo.contract c
                WHERE c.is_active = 1
                  AND c.is_deleted = 0
                  AND c.contract_state = @DraftStateId
                  AND c.contract_id > @AfterContractId
                  AND COALESCE(c.last_updated_dt, c.input_dt) < DATEADD(DAY, -@DaysOld, dbo.GetLocalTime())
                ORDER BY c.contract_id ASC";

            var connection = _db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(ct);

            var result = new List<int>();

            using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.Parameters.Add(new SqlParameter("@BatchSize", BatchSize));
            command.Parameters.Add(new SqlParameter("@DraftStateId", draftStateId));
            command.Parameters.Add(new SqlParameter("@AfterContractId", afterContractId));
            command.Parameters.Add(new SqlParameter("@DaysOld", DaysOld));

            using var reader = await command.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                result.Add(reader.GetInt32(0));
            }

            return result;
        }

        private async Task<(int Deleted, int Failed)> DeleteBatchAsync(List<int> contractIds, int userId, CancellationToken ct)
        {
            if (contractIds.Count == 0)
                return (0, 0);

            var connection = _db.Database.GetDbConnection();
            if (connection.State != ConnectionState.Open)
                await connection.OpenAsync(ct);

            using var command = connection.CreateCommand();
            command.CommandType = CommandType.StoredProcedure;
            command.CommandText = "dbo.usp_DeleteDraftContractsBatch";
            command.CommandTimeout = 300; // 5 minutes for large batches

            // Create TVP parameter
            var tvp = new DataTable();
            tvp.Columns.Add("contract_id", typeof(int));
            foreach (var id in contractIds)
            {
                tvp.Rows.Add(id);
            }

            var tvpParam = new SqlParameter("@ContractIds", SqlDbType.Structured)
            {
                TypeName = "dbo.ContractIdList",
                Value = tvp
            };
            command.Parameters.Add(tvpParam);

            var deletedParam = new SqlParameter("@DeletedCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
            var failedParam = new SqlParameter("@FailedCount", SqlDbType.Int) { Direction = ParameterDirection.Output };
            command.Parameters.Add(deletedParam);
            command.Parameters.Add(failedParam);

            await command.ExecuteNonQueryAsync(ct);

            var deleted = (int)(deletedParam.Value ?? 0);
            var failed = (int)(failedParam.Value ?? 0);

            return (deleted, failed);
        }

        private async Task<SchedulerProcess?> GetSchedulerProcessWithLockAsync(CancellationToken ct)
        {
            try
            {
                if (!_db.Database.IsSqlite())
                {
                    var process = await _db.SchedulerProcesses
                        .FromSqlRaw(@"SELECT scheduler_process_id, name, description, last_end_dt, last_start_dt, 
                                             next_run_dt, duration_sec, duration_fmt, is_active, is_deleted, stamp 
                                      FROM dbo.scheduler_process WITH (UPDLOCK, HOLDLOCK) 
                                      WHERE name = 'Draft Contract Purge' AND is_deleted = 0")
                        .FirstOrDefaultAsync(ct);
                    return process;
                }
            }
            catch { /* Fall through to regular query */ }

            return await _db.SchedulerProcesses
                .Where(p => p.Name == ProcessName && !p.IsDeleted)
                .FirstOrDefaultAsync(ct);
        }

        private static bool IsProcessRunning(SchedulerProcess process)
        {
            if (!process.LastStartDt.HasValue) return false;
            if (process.LastStartDt.Value.Year < 1901) return false;
            if (!process.LastEndDt.HasValue) return true;
            return process.LastEndDt.Value.Year < 1901 || process.LastEndDt < process.LastStartDt;
        }

        // The process entity is tracked, so only the changed columns are written. Update() wrote back every column
        // from the start of the run, e.g. re-activating a process that an administrator deactivated meanwhile.
        private async Task UpdateProcessOnStartAsync(SchedulerProcess process, CancellationToken ct)
        {
            if (_db.Entry(process).State == EntityState.Detached) _db.SchedulerProcesses.Attach(process);
            process.LastStartDt = DateTime.Now;
            process.LastEndDt = null;
            await _db.SaveChangesAsync(ct);
        }

        private async Task UpdateProcessOnFinishAsync(SchedulerProcess process, CancellationToken ct)
        {
            if (_db.Entry(process).State == EntityState.Detached) _db.SchedulerProcesses.Attach(process);
            process.LastEndDt = DateTime.Now;
            process.NextRunDt = GetNextRunAt0300(DateTime.Now);
            await _db.SaveChangesAsync(ct);
        }

        /// <summary>
        /// Computes the next local 03:00.
        /// If now is before today's 03:00, returns today at 03:00.
        /// Otherwise returns tomorrow at 03:00.
        /// </summary>
        public static DateTime GetNextRunAt0300(DateTime now)
        {
            var today0300 = new DateTime(now.Year, now.Month, now.Day, 3, 0, 0, DateTimeKind.Local);
            return now < today0300 ? today0300 : today0300.AddDays(1);
        }

        private async Task<int> CreateTaskAsync(int initiatedByUserId, CancellationToken ct)
        {
            // Resolve TaskPriority '4 - Low' and TaskStatus 'Started' from lookup_set
            var priorityId = await GetLookupIdAsync("TaskPriority", "4 - Low", ct) ?? (int)TaskPriority.Low;
            var statusStartedId = await GetLookupIdAsync("TaskStatus", "Started", ct) ?? (int)Helpers.TaskStatus.Started;

            var task = new TaskItem
            {
                Subject = ProcessName,
                Comments = "Draft Contract Purge has started.",
                InputDt = DateTime.Now,
                AssignedToUserId = SystemUserId,
                InitiatedByUserId = initiatedByUserId,
                Priority = priorityId,
                Status = statusStartedId,
                ReminderDt = new DateTime(1900, 1, 1),
                ContractId = null,
                CompletedDt = null,
                Stamp = 0
            };

            _db.Tasks.Add(task);
            await _db.SaveChangesAsync(ct);
            return task.Id;
        }

        private async Task UpdateTaskAsync(int taskId, int statusId, CancellationToken ct)
        {
            var task = await _db.Tasks.FindAsync(new object[] { taskId }, ct);
            if (task != null)
            {
                task.Status = statusId;
                task.CompletedDt = DateTime.Now;
                await _db.SaveChangesAsync(ct);
            }
        }

        private async Task<int> GetTaskStatusIdAsync(DraftPurgeStatus status, CancellationToken ct)
        {
            var (lookupValue, fallbackId) = status switch
            {
                DraftPurgeStatus.Successful => ("Successful", (int)Helpers.TaskStatus.Successful),
                DraftPurgeStatus.Warning => ("Warning", (int)Helpers.TaskStatus.Warning),
                DraftPurgeStatus.Failed => ("Failed", (int)Helpers.TaskStatus.Failed),
                DraftPurgeStatus.SuccessfulNothingProcessed => ("Successful Nothing Processed", (int)Helpers.TaskStatus.SuccessfulNothingProcessed),
                DraftPurgeStatus.Cancelled => ("Cancelled", (int)Helpers.TaskStatus.Cancelled),
                _ => ("Failed", (int)Helpers.TaskStatus.Failed)
            };

            return await GetLookupIdAsync("TaskStatus", lookupValue, ct) ?? fallbackId;
        }

        private async Task<int?> GetLookupIdAsync(string setName, string value, CancellationToken ct)
        {
            var lookup = await _db.LookupSets
                .AsNoTracking()
                .Where(l => l.SetName == setName && l.Value == value)
                .FirstOrDefaultAsync(ct);
            return lookup?.LookupSetId;
        }

        private async Task LogEventAsync(EventType type, string description, string? stackTrace, int userId, CancellationToken ct)
        {
            try
            {
                await LoggerHelper.LogEventAsync(_db, type, description, stackTrace, userId);
            }
            catch
            {
                // Logging should never break the main process
            }
        }

        private void SendStartNotification(int userId)
        {
            _notificationService.SendNotification(new NotificationMessage
            {
                Title = "Process Started",
                Body = $"The '{ProcessName}' process has been initiated. You will be notified upon completion.",
                Type = NotificationType.Information,
                UserId = userId
            });
        }

        private void SendAlreadyRunningNotification(int userId)
        {
            _notificationService.SendNotification(new NotificationMessage
            {
                Title = "Execution already in progress",
                Body = $"The '{ProcessName}' process cannot be started because another run is already in progress or pending. Please wait until the current run finishes.",
                Type = NotificationType.Warning,
                UserId = userId
            });
        }

        private void SendCompletionNotification(int userId, DraftContractPurgeResult result)
        {
            var (title, body, type) = result.Status switch
            {
                DraftPurgeStatus.Successful => (
                    "Process Completed",
                    $"The '{ProcessName}' process has successfully completed. Deleted: {result.DeletedCount} contracts.",
                    NotificationType.Information),
                DraftPurgeStatus.SuccessfulNothingProcessed => (
                    "Process Completed",
                    $"The '{ProcessName}' process completed — nothing to delete.",
                    NotificationType.Information),
                DraftPurgeStatus.Warning => (
                    "Process Completed with Warnings",
                    $"The '{ProcessName}' process completed with warnings. Deleted: {result.DeletedCount}, Failed: {result.FailedCount}. See Event Log for details.",
                    NotificationType.Warning),
                DraftPurgeStatus.Cancelled => (
                    "Process Cancelled",
                    $"The '{ProcessName}' process was cancelled. Deleted before cancellation: {result.DeletedCount} contracts.",
                    NotificationType.Warning),
                _ => (
                    "Process Failed",
                    $"The '{ProcessName}' process has failed. Please review the Event Log for details.",
                    NotificationType.Error)
            };

            _notificationService.SendNotification(new NotificationMessage
            {
                Title = title,
                Body = body,
                Type = type,
                UserId = userId
            });
        }
    }
}
