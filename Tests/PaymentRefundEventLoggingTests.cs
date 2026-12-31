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

/// <summary>
/// Tests for verifying payment and refund event logging functionality.
/// Note: LoggerHelper.LogEventAsync skips SQL Server-specific logging when using SQLite in tests.
/// These tests verify the overall flow and ensure logging calls are made without errors.
/// </summary>
public class PaymentRefundEventLoggingTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public PaymentRefundEventLoggingTests(WebAppFactory factory) { _factory = factory; }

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
            Currency = "RSD",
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
            AmtMatched = amount,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();

        return contract.Id;
    }

    [Fact]
    public async Task GetByContract_ReturnsPaymentDetails_ForAdminUser()
    {
        // Arrange
        var contractId = await SeedContractAsync(124, 5000m, ContractState.Submitted);
        var paymentId = await SeedPaymentAsync(contractId, 5000m, "Succeeded");

        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Act
        var resp = await client.GetAsync($"/api/payments/by-contract/{contractId}");

        // Assert
        Assert.True(resp.IsSuccessStatusCode);
        var result = await resp.Content.ReadFromJsonAsync<PaymentByContractResult>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(paymentId, result.PaymentId);
        Assert.Equal(5000m, result.Amount);
    }

    [Fact]
    public async Task GetByContract_ReturnsNotFound_ForNonExistentPayment()
    {
        // Arrange
        var contractId = await SeedContractAsync(124, 5000m, ContractState.Cancelled);
        // No payment seeded

        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Act
        var resp = await client.GetAsync($"/api/payments/by-contract/{contractId}");

        // Assert
        Assert.True(resp.IsSuccessStatusCode);
        var result = await resp.Content.ReadFromJsonAsync<PaymentByContractResult>();
        Assert.NotNull(result);
        Assert.False(result!.Success);
    }

    [Fact]
    public async Task GetByContract_Forbidden_ForCustomer()
    {
        // Arrange
        var contractId = await SeedContractAsync(123, 5000m, ContractState.Submitted);
        await SeedPaymentAsync(contractId, 5000m, "Succeeded");

        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Act
        var resp = await client.GetAsync($"/api/payments/by-contract/{contractId}");

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    public async Task GetByContract_AllowedForWorker()
    {
        // Arrange
        var contractId = await SeedContractAsync(125, 3000m, ContractState.Submitted);
        var paymentId = await SeedPaymentAsync(contractId, 3000m, "Succeeded");

        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("worker", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Act
        var resp = await client.GetAsync($"/api/payments/by-contract/{contractId}");

        // Assert
        Assert.True(resp.IsSuccessStatusCode);
        var result = await resp.Content.ReadFromJsonAsync<PaymentByContractResult>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Equal(paymentId, result.PaymentId);
    }

    [Fact]
    public async Task PaymentStatus_ReturnsCorrectStatus_AfterCallback()
    {
        // Arrange - Create contract with payment
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            Id = 8001,
            InputUserId = 123,
            ContractState = ContractState.Draft,
            EntryDate = DateTime.Now,
            Amount = 1000m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);

        var det = new ContractDet
        {
            Id = 8002,
            ContractId = 8001,
            ProductVariantId = 101,
            Quantity = 1,
            Amount = 1000m,
            ProductName = "Test",
            Size = "M",
            Color = "Red",
            ItemStateId = ProductStateInOrder.Draft,
            InputDt = DateTime.Now,
            InputUserId = 123,
            Stamp = 0,
            IsActive = true,
            IsDeleted = false
        };
        db.ContractDets.Add(det);

        var payment = new Payment
        {
            PaymentId = 8003,
            ContractId = 8001,
            Provider = "WSPay",
            ExternalOrderId = "REF-8001-TEST",
            AmountGross = 1000m,
            Currency = "RSD",
            Status = "Pending",
            TransactionId = "TX-8001",
            CreatedDt = DateTime.Now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        var (client, _) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");

        // Act - Check initial status
        var statusBefore = await client.GetFromJsonAsync<PaymentStatusResult>("/api/payments/status?reference=REF-8001-TEST");
        Assert.NotNull(statusBefore);
        Assert.Equal("Pending", statusBefore!.Status);

        // Simulate success callback
        var callback = await client.PostAsJsonAsync("/api/payments/wspay/callback", new
        {
            status = "success",
            contractId = 8001,
            external_order_id = "REF-8001-TEST",
            transaction_id = "TX-8001"
        });
        Assert.True(callback.IsSuccessStatusCode);

        // Check status after callback
        var statusAfter = await client.GetFromJsonAsync<PaymentStatusResult>("/api/payments/status?reference=REF-8001-TEST");
        Assert.NotNull(statusAfter);
        Assert.Equal("Succeeded", statusAfter!.Status);
    }

    [Fact]
    public async Task Refund_UpdatesContractAmtMatched()
    {
        // Arrange
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 2000m);
        var paymentId = await SeedPaymentAsync(contractId, 2000m);

        // Act - Refund 500m (under threshold, processes directly)
        var request = new RefundRequestDto { Amount = 500m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);

        // Assert
        Assert.True(resp.IsSuccessStatusCode);

        // Verify contract amt_matched was decreased
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.NotNull(contract);
        Assert.Equal(1500m, contract!.AmtMatched); // 2000 - 500
        Assert.Equal(ContractState.Refunded, contract.ContractState);
        Assert.NotNull(contract.RefundedDt);
    }

    [Fact]
    public async Task Refund_SetsContractRefundedDt()
    {
        // Arrange
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        var contractId = await SeedContractAsync(124, 800m);
        var paymentId = await SeedPaymentAsync(contractId, 800m);
        
        var beforeRefund = DateTime.Now;

        // Act - Full refund
        var request = new RefundRequestDto { Percentage = 100m };
        var resp = await client.PostAsJsonAsync($"/api/payments/{paymentId}/refund", request);

        // Assert
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.NotNull(contract);
        Assert.NotNull(contract!.RefundedDt);
        Assert.True(contract.RefundedDt >= beforeRefund);
    }

    private class PaymentByContractResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
        public int PaymentId { get; set; }
        public decimal Amount { get; set; }
    }

    private class PaymentStatusResult
    {
        public string? Status { get; set; }
        public int ContractId { get; set; }
    }
}
