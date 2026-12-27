using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;
using TaskStatus = OnlineContract.Helpers.TaskStatus;

namespace OnlineContract.Tests;

/// <summary>
/// Editing a task (priority/comments) has the same rights as changing its status, and approving a refund task
/// never leaves the task Approved when the refund itself fails.
/// </summary>
public class TaskEditRightsAndRefundApprovalTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;

    public TaskEditRightsAndRefundApprovalTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    private async Task<int> CreateTaskAsync(int assignedTo, int initiatedBy, int? contractId = null, string subject = "Follow up", string comments = "Original", int status = (int)TaskStatus.Started)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var task = new TaskItem
        {
            Subject = subject,
            Comments = comments,
            InputDt = DateTime.Now,
            AssignedToUserId = assignedTo,
            InitiatedByUserId = initiatedBy,
            Priority = (int)TaskPriority.Low,
            Status = status,
            ReminderDt = DateTime.Now.AddDays(1),
            ContractId = contractId,
            Stamp = 0
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();
        return task.Id;
    }

    private async Task<TaskItem> GetTaskAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Tasks.AsNoTracking().SingleAsync(t => t.Id == id);
    }

    private static Task<HttpResponseMessage> UpdateAsync(HttpClient client, int taskId) =>
        client.PutAsJsonAsync($"/api/tasks/{taskId}", new { PriorityId = (int)TaskPriority.Urgent, Comments = "Changed" });

    [Fact]
    public async Task UpdateTask_ByInitiator_IsAllowed_LikeChangingTheStatus()
    {
        var (initiatorId, initiatorCode) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var (assigneeId, _) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var taskId = await CreateTaskAsync(assignedTo: assigneeId, initiatedBy: initiatorId);
        var initiator = await TestUsers.LoginAsync(_factory, initiatorCode);

        var response = await UpdateAsync(initiator, taskId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var task = await GetTaskAsync(taskId);
        Assert.Equal((int)TaskPriority.Urgent, task.Priority);
        Assert.Equal("Changed", task.Comments);
    }

    [Fact]
    public async Task UpdateTask_ByAdministrator_IsAllowed()
    {
        var (initiatorId, _) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var (assigneeId, _) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var taskId = await CreateTaskAsync(assignedTo: assigneeId, initiatedBy: initiatorId);
        var (admin, cookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(cookie)) admin.DefaultRequestHeaders.Add("Cookie", cookie);

        var response = await UpdateAsync(admin, taskId);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("Changed", (await GetTaskAsync(taskId)).Comments);
    }

    [Fact]
    public async Task UpdateTask_ByUnrelatedUser_ReturnsNotFound_AndKeepsTheTask()
    {
        var (initiatorId, _) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var (assigneeId, _) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var taskId = await CreateTaskAsync(assignedTo: assigneeId, initiatedBy: initiatorId);
        var stranger = await TestUsers.CreateAndLoginAsync(_factory, roleId: 6);

        var response = await UpdateAsync(stranger, taskId);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var task = await GetTaskAsync(taskId);
        Assert.Equal("Original", task.Comments);
        Assert.Equal((int)TaskPriority.Low, task.Priority);
    }

    private async Task<int> CreateContractAsync(ContractState state, string? paymentStatus)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract
        {
            InputUserId = 126,
            ContractState = state,
            CancelledDt = state == ContractState.Cancelled ? DateTime.Now.AddDays(-1) : new DateTime(1900, 1, 1),
            EntryDate = DateTime.Now.AddDays(-5),
            Amount = 4000m,
            AmtMatched = 4000m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        if (paymentStatus != null)
        {
            db.Payments.Add(new Payment
            {
                ContractId = contract.Id,
                Provider = "WSPay",
                ExternalOrderId = "C-" + Guid.NewGuid().ToString("N"),
                AmountGross = 4000m,
                Currency = "RSD",
                Status = paymentStatus,
                TransactionId = "TX-" + contract.Id,
                CreatedDt = DateTime.Now.AddDays(-5)
            });
            await db.SaveChangesAsync();
        }
        return contract.Id;
    }

    private async Task<(int TaskId, HttpResponseMessage Response)> ApproveRefundTaskAsync(int contractId)
    {
        var taskId = await CreateTaskAsync(
            assignedTo: 124, initiatedBy: 125, contractId: contractId,
            subject: $"Refund Approval - Payment #{contractId}",
            comments: "Refund request.\nOriginal Amount: 4000 RSD\nRefund Amount: 1500.00 RSD\n");
        var (admin, cookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(cookie)) admin.DefaultRequestHeaders.Add("Cookie", cookie);
        var response = await admin.PostAsJsonAsync($"/api/tasks/{taskId}/status", new
        {
            NextStatusId = (int)TaskStatus.Approved,
            Comment = "Approved"
        });
        return (taskId, response);
    }

    private async Task<int> CountNotesAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Notes.CountAsync(n => n.ContractId == contractId);
    }

    [Fact]
    public async Task ApproveRefundTask_WithoutAPayment_IsRolledBack_AndReturnsTheReason()
    {
        var contractId = await CreateContractAsync(ContractState.Cancelled, paymentStatus: null);

        var (taskId, response) = await ApproveRefundTaskAsync(contractId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(body.GetProperty("success").GetBoolean());
        Assert.Contains("No completed payment", body.GetProperty("message").GetString());
        Assert.Equal((int)TaskStatus.Started, (await GetTaskAsync(taskId)).Status);
        Assert.Equal(0, await CountNotesAsync(contractId));
    }

    [Fact]
    public async Task ApproveRefundTask_WhenTheRefundIsRejected_IsRolledBack_AndLeavesPaymentAndContractUnchanged()
    {
        // Refunds are only allowed for cancelled contracts, so the refund service rejects this one
        var contractId = await CreateContractAsync(ContractState.Submitted, paymentStatus: "Succeeded");

        var (taskId, response) = await ApproveRefundTaskAsync(contractId);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("only allowed for cancelled contracts", body.GetProperty("message").GetString());
        Assert.Contains("task status was not changed", body.GetProperty("message").GetString());

        var task = await GetTaskAsync(taskId);
        Assert.Equal((int)TaskStatus.Started, task.Status);
        Assert.Null(task.CompletedDt);
        Assert.Equal(0, await CountNotesAsync(contractId));
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("Succeeded", (await db.Payments.AsNoTracking().SingleAsync(p => p.ContractId == contractId)).Status);
        Assert.Equal(ContractState.Submitted, (await db.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).ContractState);
    }

    private async Task<HttpClient> AdminAsync()
    {
        var (admin, cookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(cookie)) admin.DefaultRequestHeaders.Add("Cookie", cookie);
        return admin;
    }

    private static async Task<int[]> OfferedNextStatusesAsync(HttpClient client, int taskId)
    {
        var data = await client.GetFromJsonAsync<JsonElement>($"/api/tasks/{taskId}/status/modal-data");
        return data.GetProperty("nextStatuses").EnumerateArray().Select(s => s.GetProperty("id").GetInt32()).ToArray();
    }

    private async Task<ContractState> GetContractStateAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return (await db.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId)).ContractState;
    }

    [Fact]
    public async Task ApprovalTask_RequesterOutsideTheAssignedTeam_CannotApproveOrReject_ButCanWithdraw()
    {
        var (teamId, _) = await TestUsers.CreateAsync(_factory, roleId: 7, isGroup: true);
        var (requesterId, requesterCode) = await TestUsers.CreateAsync(_factory, roleId: 6);
        var contractId = await CreateContractAsync(ContractState.Delivered, paymentStatus: null);
        var taskId = await CreateTaskAsync(assignedTo: teamId, initiatedBy: requesterId, contractId: contractId, subject: $"Contract {contractId} Write-Off");
        var requester = await TestUsers.LoginAsync(_factory, requesterCode);

        var offered = await OfferedNextStatusesAsync(requester, taskId);
        Assert.DoesNotContain((int)TaskStatus.Approved, offered);
        Assert.DoesNotContain((int)TaskStatus.Rejected, offered);
        Assert.Contains((int)TaskStatus.Cancelled, offered);

        var response = await requester.PostAsJsonAsync($"/api/tasks/{taskId}/status", new { NextStatusId = (int)TaskStatus.Approved, Comment = "Self approval" });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("assigned to", body.GetProperty("message").GetString());
        Assert.Equal((int)TaskStatus.Started, (await GetTaskAsync(taskId)).Status);
        Assert.Equal(ContractState.Delivered, await GetContractStateAsync(contractId));

        // The assigned approver still sees and can use Approve/Reject
        var admin = await AdminAsync();
        Assert.Contains((int)TaskStatus.Approved, await OfferedNextStatusesAsync(admin, taskId));

        var withdraw = await requester.PostAsJsonAsync($"/api/tasks/{taskId}/status", new { NextStatusId = (int)TaskStatus.Cancelled, Comment = "Withdrawn" });
        Assert.Equal(HttpStatusCode.OK, withdraw.StatusCode);
        Assert.Equal((int)TaskStatus.Cancelled, (await GetTaskAsync(taskId)).Status);
    }

    [Fact]
    public async Task ApprovalTask_TeamMemberWhoRequestedIt_CanApprove()
    {
        var (teamId, _) = await TestUsers.CreateAsync(_factory, roleId: 7, isGroup: true);
        var (managerId, managerCode) = await TestUsers.CreateAsync(_factory, roleId: 7);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var managerUser = await db.AxUsers.FindAsync(managerId);
            managerUser!.OwnerId = teamId;
            await db.SaveChangesAsync();
        }
        var contractId = await CreateContractAsync(ContractState.Delivered, paymentStatus: null);
        var taskId = await CreateTaskAsync(assignedTo: teamId, initiatedBy: managerId, contractId: contractId, subject: $"Contract {contractId} Write-Off");
        var manager = await TestUsers.LoginAsync(_factory, managerCode);

        var response = await manager.PostAsJsonAsync($"/api/tasks/{taskId}/status", new { NextStatusId = (int)TaskStatus.Approved, Comment = "Approved" });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal((int)TaskStatus.Approved, (await GetTaskAsync(taskId)).Status);
        Assert.Equal(ContractState.WrittenOff, await GetContractStateAsync(contractId));
    }

    [Fact]
    public async Task ApprovalTask_RequestDetails_CannotBeChanged_ButPriorityCan()
    {
        const string original = "Refund request.\nOriginal Amount: 4000 RSD\nRefund Amount: 1500.00 RSD\n";
        var contractId = await CreateContractAsync(ContractState.Cancelled, paymentStatus: "Succeeded");
        var taskId = await CreateTaskAsync(assignedTo: 124, initiatedBy: 125, contractId: contractId,
            subject: $"Refund Approval - Payment #{contractId}", comments: original);
        var admin = await AdminAsync();

        var details = await admin.GetFromJsonAsync<JsonElement>($"/api/tasks/{taskId}");
        Assert.True(details.GetProperty("isApprovalTask").GetBoolean());

        var tampered = await admin.PutAsJsonAsync($"/api/tasks/{taskId}", new
        {
            PriorityId = (int)TaskPriority.Urgent,
            Comments = original.Replace("1500.00", "4000.00")
        });
        Assert.Equal(HttpStatusCode.BadRequest, tampered.StatusCode);
        Assert.Contains("cannot be changed", (await tampered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("message").GetString());
        var unchanged = await GetTaskAsync(taskId);
        Assert.Equal(original, unchanged.Comments);
        Assert.Equal((int)TaskPriority.Low, unchanged.Priority);

        // The same text (as the popup shows it, trimmed) or no comments at all only change the priority
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/tasks/{taskId}", new { PriorityId = (int)TaskPriority.High, Comments = original.Trim() })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await admin.PutAsJsonAsync($"/api/tasks/{taskId}", new { PriorityId = (int)TaskPriority.Urgent, Comments = (string?)null })).StatusCode);
        var updated = await GetTaskAsync(taskId);
        Assert.Equal((int)TaskPriority.Urgent, updated.Priority);
        Assert.Equal(original, updated.Comments);

        var ordinary = await CreateTaskAsync(assignedTo: 124, initiatedBy: 125);
        Assert.False((await admin.GetFromJsonAsync<JsonElement>($"/api/tasks/{ordinary}")).GetProperty("isApprovalTask").GetBoolean());
    }
}

/// <summary>
/// Once WSPay has returned the money the refund must be recorded, even if the HTTP request was aborted meanwhile
/// (otherwise the payment stays "Succeeded" and the same refund can be approved and paid out again).
/// </summary>
public class RefundPersistenceTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;

    public RefundPersistenceTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    private sealed class CancelDuringRefundWspayClient : OnlineContract.Services.IWspayClient
    {
        private readonly CancellationTokenSource _requestAborted;

        public CancelDuringRefundWspayClient(CancellationTokenSource requestAborted)
        {
            _requestAborted = requestAborted;
        }

        public Task<OnlineContract.Services.RefundResult> RefundAsync(string originalTransactionId, string originalExternalOrderId, decimal amount, string currency)
        {
            // The browser disconnects while WSPay is processing the refund; WSPay still returns the money
            _requestAborted.Cancel();
            return Task.FromResult(new OnlineContract.Services.RefundResult(true, "RF-" + originalTransactionId, null));
        }

        public Task<(bool ok, string redirectUrl, string externalOrderId, string? error)> CreateHostedPaymentAsync(int contractId, decimal amount, string currency, string customerEmail, string customerName) => throw new NotSupportedException();
        public string BuildRedirectUrl(int contractId, string externalOrderId) => throw new NotSupportedException();
        public bool VerifyWebhookSignature(string signature, string canonical, string secret) => throw new NotSupportedException();
        public string BuildCanonicalStringForWebhook(IDictionary<string, string?> fields) => throw new NotSupportedException();
    }

    [Fact]
    public async Task Refund_WhenTheRequestIsAbortedAfterWspayReturnedTheMoney_StillRecordsTheRefund()
    {
        int contractId, paymentId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var contract = new Contract
            {
                InputUserId = 126, ContractState = ContractState.Cancelled, CancelledDt = DateTime.Now.AddDays(-1),
                EntryDate = DateTime.Now.AddDays(-5), Amount = 2000m, AmtMatched = 2000m, IsActive = true, IsDeleted = false, Stamp = 0
            };
            db.Contracts.Add(contract);
            await db.SaveChangesAsync();
            var payment = new Payment
            {
                ContractId = contract.Id, Provider = "WSPay", ExternalOrderId = "C-" + Guid.NewGuid().ToString("N"),
                AmountGross = 2000m, Currency = "RSD", Status = "Succeeded", TransactionId = "TX-" + contract.Id, CreatedDt = DateTime.Now.AddDays(-5)
            };
            db.Payments.Add(payment);
            await db.SaveChangesAsync();
            (contractId, paymentId) = (contract.Id, payment.PaymentId);
        }

        using var requestAborted = new CancellationTokenSource();
        OnlineContract.Dtos.RefundResponseDto result;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var service = new OnlineContract.Services.RefundService(db, new CancelDuringRefundWspayClient(requestAborted));
            result = await service.ProcessRefundAsync(paymentId, new OnlineContract.Dtos.RefundRequestDto { Amount = 500m }, 124, "Admin", requestAborted.Token, bypassApproval: true);
        }

        Assert.True(result.Success, result.Message);
        using var verify = _factory.Services.CreateScope();
        var verifyDb = verify.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal("PartiallyRefunded", (await verifyDb.Payments.AsNoTracking().SingleAsync(p => p.PaymentId == paymentId)).Status);
        var contractAfter = await verifyDb.Contracts.AsNoTracking().SingleAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Refunded, contractAfter.ContractState);
        Assert.Equal(1500m, contractAfter.AmtMatched);
        Assert.True(await verifyDb.Notes.AnyAsync(n => n.ContractId == contractId && n.Subject == "Refund processed"));
    }
}
