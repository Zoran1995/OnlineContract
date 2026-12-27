using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Retrying online payment for the same order must not create several payable requests.
/// </summary>
public class PaymentIntentReuseTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public PaymentIntentReuseTests(WebAppFactory factory) { _factory = factory; }

    private async Task<(int ContractId, int DetId)> SeedDraftAsync(int ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract { InputUserId = ownerId, ContractState = ContractState.Draft, EntryDate = DateTime.Now, Amount = 1500m, IsActive = true, IsDeleted = false, Stamp = 0 };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        var det = new ContractDet { ContractId = contract.Id, ProductVariantId = 101, Quantity = 1, Amount = 1500m, ProductName = "T-Shirt", Size = "M", Color = "Red", ItemStateId = ProductStateInOrder.Draft, InputDt = DateTime.Now, InputUserId = ownerId, IsActive = true, IsDeleted = false, Stamp = 0 };
        db.ContractDets.Add(det);
        await db.SaveChangesAsync();
        return (contract.Id, det.Id);
    }

    private async Task<string> SubmitOnlineAsync(HttpClient client, int contractId)
    {
        var resp = await client.PostAsync($"/api/contracts/{contractId}/submit?method=online", null);
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)body!["success"]!, body.ToJsonString());
        return (string)body["reference"]!;
    }

    private async Task<List<Payment>> PaymentsAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Payments.AsNoTracking().Where(p => p.ContractId == contractId).ToListAsync();
    }

    private async Task<ContractState> StateAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Contracts.AsNoTracking().Where(c => c.Id == contractId).Select(c => c.ContractState).SingleAsync();
    }

    [Fact]
    public async Task RepeatedOnlineSubmit_ForSameAmount_ReusesThePendingPaymentRequest()
    {
        // Dedicated customer: other test classes look up "the" draft of the shared seeded users.
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var (contractId, _) = await SeedDraftAsync(customer.Id);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);

        var first = await SubmitOnlineAsync(client, contractId);
        var second = await SubmitOnlineAsync(client, contractId);

        Assert.Equal(first, second);
        var payments = await PaymentsAsync(contractId);
        Assert.Single(payments);
        Assert.Equal("Pending", payments[0].Status);
    }

    [Fact]
    public async Task OnlineSubmit_AfterCartChange_SupersedesOldRequest_AndOldRequestCannotSubmitTheOrder()
    {
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var (contractId, detId) = await SeedDraftAsync(customer.Id);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);
        var oldRef = await SubmitOnlineAsync(client, contractId);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var det = await db.ContractDets.SingleAsync(d => d.Id == detId);
            det.Quantity = 2;
            await db.SaveChangesAsync();
        }

        var newRef = await SubmitOnlineAsync(client, contractId);
        Assert.NotEqual(oldRef, newRef);

        var payments = await PaymentsAsync(contractId);
        Assert.Equal("Cancelled", payments.Single(p => p.ExternalOrderId == oldRef).Status);
        Assert.Equal("Pending", payments.Single(p => p.ExternalOrderId == newRef).Status);
        Assert.Equal(1, payments.Count(p => p.Status == "Pending"));

        // Paying the superseded request must not submit the order.
        var stale = await (await client.PostAsJsonAsync("/api/payments/wspay/mock-callback", new { reference = oldRef, status = "Succeeded", contractId }))
            .Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)stale!["success"]!);
        Assert.Equal(ContractState.Draft, await StateAsync(contractId));

        // Paying the current request works as before.
        var current = await (await client.PostAsJsonAsync("/api/payments/wspay/mock-callback", new { reference = newRef, status = "Succeeded", contractId }))
            .Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)current!["success"]!);
        Assert.Equal(ContractState.Submitted, await StateAsync(contractId));
    }

    [Fact]
    public async Task OnlineSubmit_AfterFailedPayment_CreatesNewRequest()
    {
        var customer = await TestUsers.CreateAsync(_factory, 5);
        var (contractId, _) = await SeedDraftAsync(customer.Id);
        var client = await TestUsers.LoginAsync(_factory, customer.Code);
        var firstRef = await SubmitOnlineAsync(client, contractId);

        await client.PostAsJsonAsync("/api/payments/wspay/mock-callback", new { reference = firstRef, status = "Failed", contractId });
        var retryRef = await SubmitOnlineAsync(client, contractId);

        Assert.NotEqual(firstRef, retryRef);
        var payments = await PaymentsAsync(contractId);
        Assert.Equal("Failed", payments.Single(p => p.ExternalOrderId == firstRef).Status);
        Assert.Equal("Pending", payments.Single(p => p.ExternalOrderId == retryRef).Status);
    }
}
