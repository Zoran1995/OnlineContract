using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Infrastructure;
using OnlineContract.Models;
using OnlineContract.Dtos;
using TaskPriority = OnlineContract.Helpers.TaskPriority;
using TaskStatus = OnlineContract.Helpers.TaskStatus;
using ContractState = OnlineContract.Helpers.ContractState;

namespace OnlineContract.Controllers
{
    [ApiController]
    [Route("api/tasks")]
    public class TasksController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly IHostEnvironment _env;

        public TasksController(AppDbContext db, IHostEnvironment env)
        {
            _db = db; _env = env;
        }

        /// <summary>
        /// Gets current user context with owner ID and admin flag for task authorization.
        /// </summary>
        private async Task<(int UserId, List<int> UserIds, bool IsAdmin)> GetTaskAuthContextAsync()
        {
            var uid = UserContextHelper.GetCurrentUserId(HttpContext);
            var ownerId = await _db.AxUsers.AsNoTracking()
                .Where(u => u.Id == uid)
                .Select(u => (int?)u.OwnerId)
                .FirstOrDefaultAsync() ?? 0;
            if (ownerId <= 0) ownerId = uid;
            var userIds = new List<int> { uid, ownerId };
            var isAdmin = UserContextHelper.IsAdministrator(HttpContext);
            return (uid, userIds, isAdmin);
        }

        [HttpGet("lookups")]
        [Authorize]
        public IActionResult GetLookups()
        {
            var priority = new[] {
                new { id = (int)TaskPriority.Urgent, name = nameof(TaskPriority.Urgent) },
                new { id = (int)TaskPriority.High, name = nameof(TaskPriority.High) },
                new { id = (int)TaskPriority.Normal, name = nameof(TaskPriority.Normal) },
                new { id = (int)TaskPriority.Low, name = nameof(TaskPriority.Low) },
            };
            var status = new[] {
                new { id = (int)TaskStatus.NotStarted, name = "Not Started" },
                new { id = (int)TaskStatus.Started, name = "Started" },
                new { id = (int)TaskStatus.Approved, name = "Approved" },
                new { id = (int)TaskStatus.Rejected, name = "Rejected" },
                new { id = (int)TaskStatus.Cancelled, name = "Cancelled" },
                new { id = (int)TaskStatus.Completed, name = "Completed" },
                new { id = (int)TaskStatus.Failed, name = "Failed" },
            };
            return JsonResultHelper.StableJson(_env, new { priority, status });
        }

        [HttpGet]
        [Authorize]
        public async Task<IActionResult> Get(int? taskId, int? contractId, int? priorityId, int? statusId, int page = 1, int pageSize = 10, string? sortBy = null, string? sortDir = null)
        {
            var (uid, userIds, isAdmin) = await GetTaskAuthContextAsync();
            
            // Administrators see ALL tasks
            // Manager/Worker see tasks they initiated OR tasks assigned to them (or their owner)
            IQueryable<TaskItem> q = isAdmin
                ? _db.Tasks.AsNoTracking()
                : _db.Tasks.AsNoTracking().Where(t => 
                    userIds.Contains(t.AssignedToUserId) || 
                    userIds.Contains(t.InitiatedByUserId));
            
            if (taskId.HasValue && taskId.Value > 0) q = q.Where(t => t.Id == taskId.Value);
            if (contractId.HasValue && contractId.Value > 0) q = q.Where(t => t.ContractId == contractId.Value);
            if (priorityId.HasValue && priorityId.Value > 0) q = q.Where(t => t.Priority == priorityId.Value);
            if (statusId.HasValue && statusId.Value > 0) q = q.Where(t => t.Status == statusId.Value);

            var totalCount = await q.CountAsync();
            var sortSpec = string.IsNullOrWhiteSpace(sortBy) ? null : new SortSpec(sortBy!.Trim(), string.Equals(sortDir, "desc", StringComparison.OrdinalIgnoreCase));
            var sortMap = new System.Collections.Generic.Dictionary<string, System.Linq.Expressions.Expression<Func<TaskItem, object?>>> {
                { "id", e => e.Id },
                { "subject", e => e.Subject },
                { "comment", e => e.Comments },
                { "entryDate", e => e.InputDt },
                { "initiatedByUserId", e => e.InitiatedByUserId },
                { "contractId", e => e.ContractId ?? 0 },
                { "priority", e => e.Priority },
                { "status", e => e.Status }
            };
            var ordered = sortSpec == null
                ? q.OrderByDescending(e => e.InputDt).ThenBy(e => e.Id)
                : q.ApplySort(sortSpec, sortMap, e => e.Id);

            var items = await ordered
                .Skip(PaginationHelper.CalculateSkip(page, pageSize))
                .Take(pageSize)
                .Join(_db.AxUsers.AsNoTracking(), t => t.InitiatedByUserId, u => u.Id, (t, u) => new { t, u })
                .Select(x => new {
                    id = x.t.Id,
                    subject = x.t.Subject,
                    comment = x.t.Comments,
                    entryDate = ResponseHelper.FormatDateTime(x.t.InputDt),
                    initiatedByUserId = x.t.InitiatedByUserId,
                    initiatedByUserCode = x.u.Code ?? "",
                    assignedToUserId = x.t.AssignedToUserId,
                    contractId = x.t.ContractId,
                    priority = x.t.Priority,
                    priorityText = MapPriority(x.t.Priority),
                    status = x.t.Status,
                    statusText = MapStatus(x.t.Status)
                })
                .ToListAsync();

            var totalPages = PaginationHelper.CalculateTotalPages(totalCount, pageSize);
            return JsonResultHelper.StableJson(_env, new { items, totalPages, totalCount, sortBy = sortBy ?? "", sortDir = sortDir ?? "" });
        }

        [HttpGet("contract-pending")]
        [Authorize]
        public async Task<IActionResult> GetContractPending([FromQuery] int contractId)
        {
            if (contractId <= 0) return StatusCode(400);
            if (!UserContextHelper.IsStaff(HttpContext))
            {
                var ownerId = await _db.Contracts.AsNoTracking()
                    .Where(c => c.Id == contractId)
                    .Select(c => c.InputUserId)
                    .FirstOrDefaultAsync();
                if (!UserContextHelper.CanAccessContract(HttpContext, ownerId)) return StatusCode(StatusCodes.Status403Forbidden);
            }
            var pendingSet = new[] { (int)TaskStatus.NotStarted, (int)TaskStatus.Started };
            var tasks = await _db.Tasks.AsNoTracking()
                .Where(t => t.ContractId == contractId && pendingSet.Contains(t.Status))
                .Select(t => new { t.Id, t.Subject })
                .ToListAsync();
            var count = tasks.Count;
            // Return the first pending task's ID if available
            var taskId = tasks.FirstOrDefault()?.Id;
            return JsonResultHelper.StableJson(_env, new { hasPending = count > 0, count, taskId });
        }

        [HttpGet("{id:int}")]
        [Authorize]
        public async Task<IActionResult> GetOne(int id)
        {
            var (uid, userIds, isAdmin) = await GetTaskAuthContextAsync();
            
            // Administrators can see all tasks
            // Manager/Worker see tasks they initiated OR tasks assigned to them (or their owner)
            var t = isAdmin
                ? await _db.Tasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id)
                : await _db.Tasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (
                    userIds.Contains(x.AssignedToUserId) || 
                    userIds.Contains(x.InitiatedByUserId)));
            
            if (t == null) return StatusCode(404);
            
            var initiatedByUserCode = await _db.AxUsers.AsNoTracking()
                .Where(u => u.Id == t.InitiatedByUserId)
                .Select(u => u.Code)
                .FirstOrDefaultAsync() ?? string.Empty;
            var dto = new {
                id = t.Id,
                subject = t.Subject,
                comments = t.Comments,
                entryDate = ResponseHelper.FormatDateTime(t.InputDt),
                assignedToUserId = t.AssignedToUserId,
                initiatedByUserId = t.InitiatedByUserId,
                initiatedByUserCode,
                priority = t.Priority,
                priorityText = MapPriority(t.Priority),
                status = t.Status,
                statusText = MapStatus(t.Status),
                reminderDt = t.ReminderDt.HasValue ? ResponseHelper.FormatDateTime(t.ReminderDt.Value) : null,
                contractId = t.ContractId,
                completedDt = t.CompletedDt.HasValue ? ResponseHelper.FormatDateTime(t.CompletedDt.Value) : null,
                // The details of an approval request (e.g. the refund amount) cannot be edited
                isApprovalTask = IsApprovalTask(t),
                stamp = t.Stamp
            };
            return JsonResultHelper.StableJson(_env, dto);
        }

        [HttpPut("{id:int}")]
        [Authorize]
        public async Task<IActionResult> UpdateOne(int id, [FromBody] UpdateTaskDto dto)
        {
            if (dto == null) return StatusCode(400);
            var (uid, userIds, isAdmin) = await GetTaskAuthContextAsync();
            
            // Same rights as changing the status: administrator, the assignee (or their owner) and the initiator
            var t = isAdmin
                ? await _db.Tasks.FirstOrDefaultAsync(x => x.Id == id)
                : await _db.Tasks.FirstOrDefaultAsync(x => x.Id == id && (
                    userIds.Contains(x.AssignedToUserId) || userIds.Contains(x.InitiatedByUserId)));
            if (t == null) return StatusCode(404);

            // Approving a refund request reads the amount from the comments, so an approval request cannot be rewritten
            if (dto.Comments != null && IsApprovalTask(t) && NormalizeComments(dto.Comments) != NormalizeComments(t.Comments))
            {
                return JsonResultHelper.StableJson(_env, new { success = false, message = "The details of an approval request (such as the refund amount) cannot be changed." }, StatusCodes.Status400BadRequest);
            }
            
            if (dto.PriorityId.HasValue && dto.PriorityId.Value > 0) t.Priority = dto.PriorityId.Value;
            if (dto.Comments != null && !IsApprovalTask(t)) t.Comments = dto.Comments;
            t.Stamp++;
            
            await _db.SaveChangesAsync();
            await LoggerHelper.LogEventAsync(_db, EventType.Information, "Task updated", $"TaskId={id}", uid);
            return JsonResultHelper.StableJson(_env, new { success = true });
        }

        [HttpGet("{id:int}/status/modal-data")]
        [Authorize]
        public async Task<IActionResult> GetStatusModalData(int id)
        {
            var (_, userIds, isAdmin) = await GetTaskAuthContextAsync();
            
            var t = isAdmin
                ? await _db.Tasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id)
                : await _db.Tasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id && (
                    userIds.Contains(x.AssignedToUserId) || userIds.Contains(x.InitiatedByUserId)));
            
            if (t == null) return StatusCode(404);
            
            var currentName = MapStatus(t.Status);
            var next = AllowedNextStatuses(t.Status)
                .Where(s => CanDecide(t, s, userIds, isAdmin))
                .Select(s => new { id = s, name = MapStatus(s) }).ToArray();
            return JsonResultHelper.StableJson(_env, new { currentStatus = currentName, nextStatuses = next });
        }

        [HttpPost("{id:int}/status")]
        [Authorize]
        public async Task<IActionResult> SetStatus(int id, [FromBody] SetTaskStatusDto dto)
        {
            if (dto == null || dto.NextStatusId <= 0) return StatusCode(400);
            var (uid, userIds, isAdmin) = await GetTaskAuthContextAsync();
            
            var t = isAdmin
                ? await _db.Tasks.FirstOrDefaultAsync(x => x.Id == id)
                : await _db.Tasks.FirstOrDefaultAsync(x => x.Id == id && (
                    userIds.Contains(x.AssignedToUserId) || userIds.Contains(x.InitiatedByUserId)));
            
            if (t == null) return StatusCode(404);
            var allowed = AllowedNextStatuses(t.Status);
            if (!allowed.Contains(dto.NextStatusId)) return StatusCode(409); // conflict
            if (!CanDecide(t, dto.NextStatusId, userIds, isAdmin))
            {
                return JsonResultHelper.StableJson(_env, new { success = false, message = "Only the team this approval request is assigned to, or an administrator, can approve or reject it." }, StatusCodes.Status403Forbidden);
            }

            await using var tx = await _db.Database.BeginTransactionAsync();
            var currentName = MapStatus(t.Status);
            var nextName = MapStatus(dto.NextStatusId);
            t.Status = dto.NextStatusId;
            
            // Set completed date for terminal statuses
            if (IsTerminalStatus(t.Status))
            {
                t.CompletedDt = DateTime.Now;
            }
            t.Stamp++;
            await _db.SaveChangesAsync();

            // Add note for task status change
            var note = new OnlineContract.Models.Note
            {
                ProductId = null,
                ContractId = t.ContractId,
                Comment = (dto.Comment ?? string.Empty),
                Subject = $"Changed Task status from {currentName} to {nextName}",
                IsMain = false,
                IsDeleted = false,
                IsActive = true,
                InputDt = DateTime.Now,
                InputUserId = uid,
                LastModifiedById = uid,
                LastUpdatedDt = DateTime.Now,
                Stamp = 0
            };
            if (t.ContractId != null)
            {
                _db.Notes.Add(note);
            }
            await _db.SaveChangesAsync();

            // If this is an approval for a write-off task, transition contract now
            if (t.Status == (int)TaskStatus.Approved && t.ContractId != null && (t.Subject ?? string.Empty).Contains("Write-Off", StringComparison.OrdinalIgnoreCase))
            {
                var contract = await _db.Contracts.FirstOrDefaultAsync(c => c.Id == t.ContractId.Value);
                if (contract != null)
                {
                    contract.ContractState = ContractState.WrittenOff;
                    contract.WrittenOffDt = DateTime.Now;
                    contract.LastModifiedById = uid;
                    contract.LastUpdatedDt = DateTime.Now;
                    contract.Stamp++;
                    await _db.SaveChangesAsync();
                    await LoggerHelper.LogEventAsync(_db, EventType.Information, "Contract written off via task approval", $"ContractId={contract.Id}; TaskId={t.Id}", uid);
                }
            }

            // Handle refund approval task - process refund when approved
            if (t.Status == (int)TaskStatus.Approved && t.ContractId != null && (t.Subject ?? string.Empty).Contains("Refund Approval", StringComparison.OrdinalIgnoreCase))
            {
                // Parse refund amount from task comments
                var commentsText = t.Comments ?? string.Empty;
                var refundAmountMatch = System.Text.RegularExpressions.Regex.Match(commentsText, @"Refund Amount:\s*([\d,.]+)");
                decimal refundAmount = 0m;
                if (refundAmountMatch.Success)
                {
                    decimal.TryParse(refundAmountMatch.Groups[1].Value.Replace(",", "."), System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out refundAmount);
                }

                // Find the payment for this contract
                var payment = await _db.Payments.FirstOrDefaultAsync(p => p.ContractId == t.ContractId.Value && (p.Status == "Succeeded" || p.Status == "Completed" || p.Status == "Success"));
                string? refundError = null;
                if (payment == null)
                {
                    refundError = "No completed payment was found for this contract.";
                }
                else if (refundAmount <= 0)
                {
                    refundError = "The refund amount could not be read from the task comments.";
                }
                else
                {
                    var refundSvc = HttpContext.RequestServices.GetRequiredService<OnlineContract.Services.IRefundService>();
                    // bypassApproval = true because this refund was already approved via task
                    var refundResult = await refundSvc.ProcessRefundAsync(payment.PaymentId, new Dtos.RefundRequestDto { Amount = refundAmount }, uid, "Admin", HttpContext.RequestAborted, bypassApproval: true);
                    if (refundResult.Success)
                    {
                        await LoggerHelper.LogEventAsync(_db, EventType.Information, "Refund processed via task approval", $"ContractId={t.ContractId}; PaymentId={payment.PaymentId}; Amount={refundAmount}", uid);
                    }
                    else
                    {
                        refundError = string.IsNullOrWhiteSpace(refundResult.Message) ? "Refund processing failed." : refundResult.Message;
                    }
                }

                if (refundError != null)
                {
                    // The task must not end up Approved when no money was returned, so the whole status change is undone.
                    var contractId = t.ContractId;
                    await tx.RollbackAsync();
                    _db.ChangeTracker.Clear();
                    await LoggerHelper.LogEventAsync(_db, EventType.Error, "Refund approval failed", $"TaskId={id}; ContractId={contractId}; Reason={refundError}", uid);
                    return StatusCode(StatusCodes.Status400BadRequest, new
                    {
                        success = false,
                        message = $"The refund could not be processed: {refundError} The task status was not changed."
                    });
                }
            }

            // Handle refund rejection - add specific note for rejected refund
            if (t.Status == (int)TaskStatus.Rejected && t.ContractId != null && (t.Subject ?? string.Empty).Contains("Refund Approval", StringComparison.OrdinalIgnoreCase))
            {
                // Parse refund amount from task comments
                var commentsText = t.Comments ?? string.Empty;
                var refundAmountMatch = System.Text.RegularExpressions.Regex.Match(commentsText, @"Refund Amount:\s*([\d,.]+)");
                string refundAmountStr = "N/A";
                if (refundAmountMatch.Success)
                {
                    refundAmountStr = refundAmountMatch.Groups[1].Value;
                }

                var rejectedNote = new OnlineContract.Models.Note
                {
                    ContractId = t.ContractId,
                    Subject = "Refund rejected",
                    Comment = $"Refund request has been rejected by manager.\n" +
                              $"Requested refund amount: {refundAmountStr}\n" +
                              $"Rejection reason: {dto.Comment ?? "Not specified"}",
                    IsMain = false,
                    IsActive = true,
                    IsDeleted = false,
                    InputDt = DateTime.Now,
                    InputUserId = uid,
                    LastModifiedById = uid,
                    LastUpdatedDt = DateTime.Now,
                    Stamp = 0
                };
                _db.Notes.Add(rejectedNote);
                await _db.SaveChangesAsync();
                await LoggerHelper.LogEventAsync(_db, EventType.Warning, "Refund request rejected", $"ContractId={t.ContractId}; TaskId={t.Id}; Amount={refundAmountStr}", uid);
            }

            await tx.CommitAsync();
            await LoggerHelper.LogEventAsync(_db, EventType.Information, "Task status changed", $"TaskId={id}; From={currentName}; To={nextName}", uid);
            return JsonResultHelper.StableJson(_env, new { success = true, newStatusName = nextName });
        }

        private static string MapPriority(int id) => id switch
        {
            (int)TaskPriority.Urgent => nameof(TaskPriority.Urgent),
            (int)TaskPriority.High => nameof(TaskPriority.High),
            (int)TaskPriority.Normal => nameof(TaskPriority.Normal),
            (int)TaskPriority.Low => nameof(TaskPriority.Low),
            _ => "Unknown"
        };

        private static string MapStatus(int id) => id switch
        {
            (int)TaskStatus.NotStarted => "Not Started",
            (int)TaskStatus.Started => "Started",
            (int)TaskStatus.Approved => "Approved",
            (int)TaskStatus.Rejected => "Rejected",
            (int)TaskStatus.Cancelled => "Cancelled",
            (int)TaskStatus.Completed => "Completed",
            (int)TaskStatus.Failed => "Failed",
            (int)TaskStatus.Successful => "Successful",
            (int)TaskStatus.Warning => "Warning",
            (int)TaskStatus.SuccessfulNothingProcessed => "Successful Nothing Processed",
            _ => "Unknown"
        };

        private static bool IsTerminalStatus(int status) =>
            status == (int)TaskStatus.Approved ||
            status == (int)TaskStatus.Completed ||
            status == (int)TaskStatus.Rejected ||
            status == (int)TaskStatus.Cancelled;

        // Tasks created by approval rules: approving one refunds money (Refund Approval) or writes off a contract (Write-Off)
        private static bool IsApprovalTask(TaskItem t) =>
            t.ContractId != null &&
            ((t.Subject ?? string.Empty).Contains("Refund Approval", StringComparison.OrdinalIgnoreCase) ||
             (t.Subject ?? string.Empty).Contains("Write-Off", StringComparison.OrdinalIgnoreCase));

        private static bool IsApprovalDecision(int statusId) =>
            statusId == (int)TaskStatus.Approved || statusId == (int)TaskStatus.Rejected;

        // An approval request is decided only by the team the approval rule assigned it to (or an administrator);
        // a requester outside that team cannot approve or reject it.
        private static bool CanDecide(TaskItem t, int nextStatusId, List<int> userIds, bool isAdmin) =>
            !IsApprovalDecision(nextStatusId) || !IsApprovalTask(t) || isAdmin || userIds.Contains(t.AssignedToUserId);

        private static string NormalizeComments(string? comments) => (comments ?? string.Empty).Replace("\r\n", "\n").Trim();

        private static int[] AllowedNextStatuses(int current) => current switch
        {
            (int)TaskStatus.NotStarted => new[] { (int)TaskStatus.Started, (int)TaskStatus.Cancelled },
            (int)TaskStatus.Started => new[] { (int)TaskStatus.Approved, (int)TaskStatus.Rejected, (int)TaskStatus.Cancelled, (int)TaskStatus.Completed },
            (int)TaskStatus.Approved or (int)TaskStatus.Rejected => new[] { (int)TaskStatus.Completed },
            _ => Array.Empty<int>()
        };
    }
}