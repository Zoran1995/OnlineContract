using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Dtos;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

public class RefundTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public RefundTests(WebAppFactory factory) { _factory = factory; }

    private async Task<int> SeedPaymentAsync(int contractId, decimal amount, string status = "Succeeded")
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var payment = new Payment
        {
            ContractId = contractId,
            Provider = "WSPay",
            ExternalOrderId = $"C-{contractId}-{Guid.NewGuid():N}",
            AmountGross = amount,
            Currency = "HRK",
            Status = status,
            TransactionId = $"TX-{Guid.NewGuid():N}",
            CreatedDt = DateTime.Now,
            LastCallbackDt = DateTime.Now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        return payment.PaymentId;
    }

    private async Task<int> SeedContractAsync(int userId, decimal amount, ContractState state = ContractState.Cancelled)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            InputUserId = userId,
            ContractState = state,
            EntryDate = DateTime.Now,
            Amount = amount,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();

        return contract.Id;
    }

    [Fact]
    public async Task Refund_WithAmount_UnderThreshold_ProcessesDirectly()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 5000m);
        var paymentId = await SeedPaymentAsync(contractId, 5000m);

        // Refund amount under threshold (1000) should process directly
        var request = new RefundRequestDto { Amount = 500m, Reason = "Customer requested" };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode, $"Expected success, got {resp.StatusCode}");
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(500m, result.RefundAmount);
        Assert.NotNull(result.RefundTransactionId);
        Assert.Null(result.TaskId); // No approval needed - under threshold
    }

    [Fact]
    public async Task Refund_AdminOverThreshold_CreatesApprovalTask()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 5000m);
        var paymentId = await SeedPaymentAsync(contractId, 5000m);

        // Refund amount 1500 > threshold 1000 - should create approval task even for admin
        var request = new RefundRequestDto { Amount = 1500m, Reason = "Customer requested" };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode, $"Expected success, got {resp.StatusCode}");
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.NotNull(result.TaskId); // Approval required - over threshold
        Assert.Contains("approval", result.Message.ToLower());
    }

    [Fact]
    public async Task Refund_WithPercentage_CalculatesCorrectAmount()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 1000m);
        var paymentId = await SeedPaymentAsync(contractId, 1000m);

        // 40% of 1000 = 400 (under threshold, processes directly)
        var request = new RefundRequestDto { Percentage = 40m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode);
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(400m, result.RefundAmount); // 40% of 1000
    }

    [Fact]
    public async Task Refund_FailsWhenBothAmountAndPercentageProvided()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 3000m);
        var paymentId = await SeedPaymentAsync(contractId, 3000m);

        var request = new RefundRequestDto { Amount = 500m, Percentage = 25m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_FailsWhenNeitherAmountNorPercentageProvided()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 3000m);
        var paymentId = await SeedPaymentAsync(contractId, 3000m);

        var request = new RefundRequestDto { };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_FailsWhenAmountExceedsPayment()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 1000m);
        var paymentId = await SeedPaymentAsync(contractId, 1000m);

        var request = new RefundRequestDto { Amount = 1500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_FailsForPendingPayment()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 1000m);
        var paymentId = await SeedPaymentAsync(contractId, 1000m, "Pending");

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_WorkerOverThreshold_CreatesApprovalTask()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("worker", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(125, 5000m);
        var paymentId = await SeedPaymentAsync(contractId, 5000m);

        // Refund amount is 1500, threshold is 1000 - should create task
        var request = new RefundRequestDto { Amount = 1500m, Reason = "Customer cancellation" };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode, $"Expected success, got {resp.StatusCode}");
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.NotNull(result.TaskId);
        Assert.Contains("approval", result.Message.ToLower());

        // Verify task was created
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var task = await db.Tasks.FirstOrDefaultAsync(t => t.Id == result.TaskId);
        Assert.NotNull(task);
        Assert.Equal(contractId, task!.ContractId);
        Assert.Equal(124, task.AssignedToUserId); // Should be assigned to admin per rule
        Assert.Equal(125, task.InitiatedByUserId); // Initiated by worker
        Assert.Contains("Refund Approval", task.Subject);
    }

    [Fact]
    public async Task Refund_WorkerUnderThreshold_ProcessesDirectly()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("worker", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(125, 2000m);
        var paymentId = await SeedPaymentAsync(contractId, 2000m);

        // Refund amount is 500, threshold is 1000 - should process directly
        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode);
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Null(result.TaskId); // No approval needed
        Assert.NotNull(result.RefundTransactionId); // Processed directly
    }

    [Fact]
    public async Task Refund_CustomerCannotRefund()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(123, 1000m);
        var paymentId = await SeedPaymentAsync(contractId, 1000m);

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_PaymentNotFound_Returns400()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync("/api/payments/99999/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_UpdatesPaymentStatus_ToPartiallyRefunded()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 2000m);
        var paymentId = await SeedPaymentAsync(contractId, 2000m);

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.PaymentId == paymentId);
        Assert.NotNull(payment);
        Assert.Equal("PartiallyRefunded", payment!.Status);
    }

    [Fact]
    public async Task Refund_FullAmount_UpdatesPaymentStatus_ToRefunded()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Use amount under threshold (800 < 1000) so refund processes directly
        var contractId = await SeedContractAsync(124, 800m);
        var paymentId = await SeedPaymentAsync(contractId, 800m);

        var request = new RefundRequestDto { Percentage = 100m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var payment = await db.Payments.FirstOrDefaultAsync(p => p.PaymentId == paymentId);
        Assert.NotNull(payment);
        Assert.Equal("Refunded", payment!.Status);
    }

    [Fact]
    public async Task Refund_InvalidPercentage_Returns400()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 1000m);
        var paymentId = await SeedPaymentAsync(contractId, 1000m);

        var request = new RefundRequestDto { Percentage = 150m }; // Over 100%
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Refund_FailsForNonCancelledContract()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Create contract in Submitted status (not Cancelled)
        var contractId = await SeedContractAsync(124, 2000m, ContractState.Submitted);
        var paymentId = await SeedPaymentAsync(contractId, 2000m);

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        
        var result = await resp.Content.ReadFromJsonAsync<RefundResponseDto>();
        Assert.NotNull(result);
        Assert.False(result!.Success);
        Assert.Contains("cancelled", result.Message.ToLower());
    }

    [Fact]
    public async Task Refund_FailsForCompletedContract()
    {
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Create contract in Completed status (not Cancelled)
        var contractId = await SeedContractAsync(124, 2000m, ContractState.Completed);
        var paymentId = await SeedPaymentAsync(contractId, 2000m);

        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);
        
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }
}
