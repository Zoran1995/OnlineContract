using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

public class WebhookSecretWebAppFactory : WebAppFactory
{
    public const string Secret = "test-webhook-secret";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["Payments:WSPay:WebhookSecret"] = Secret }));
    }
}

/// <summary>
/// The legacy /api/payments/webhook used to mark any contract as paid for an unauthenticated request.
/// </summary>
public class PaymentsWebhookTests : IClassFixture<WebhookSecretWebAppFactory>
{
    private readonly WebhookSecretWebAppFactory _factory;
    public PaymentsWebhookTests(WebhookSecretWebAppFactory factory) { _factory = factory; }

    private static string Sign(string canonical, string secret = WebhookSecretWebAppFactory.Secret)
    {
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        return Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static object SignedPayload(int contractId, string status = "success", long? timestamp = null, int? signedContractId = null)
    {
        var ts = (timestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString();
        var signature = Sign($"{signedContractId ?? contractId}|{status}|{ts}");
        return new { contractId, status, timestamp = ts, signature };
    }

    private async Task<int> SeedUnpaidContractAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var c = new Contract { InputUserId = 123, ContractState = ContractState.Submitted, EntryDate = DateTime.Now, Amount = 2500m, AmtMatched = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
        db.Contracts.Add(c);
        await db.SaveChangesAsync();
        return c.Id;
    }

    private async Task<decimal> MatchedAsync(int contractId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.Contracts.AsNoTracking().Where(c => c.Id == contractId).Select(c => c.AmtMatched).SingleAsync();
    }

    [Fact]
    public async Task UnsignedRequest_IsRejected_AndContractStaysUnpaid()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", new { status = "success", contractId });

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal(0m, await MatchedAsync(contractId));
    }

    [Fact]
    public async Task ValidSignature_MarksContractAsPaid()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", SignedPayload(contractId));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(2500m, await MatchedAsync(contractId));
    }

    [Fact]
    public async Task SignatureForAnotherContract_IsRejected()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();

        // Valid signature taken from contract X cannot be replayed against contract Y.
        var resp = await client.PostAsJsonAsync("/api/payments/webhook", SignedPayload(contractId, signedContractId: contractId + 1));

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal(0m, await MatchedAsync(contractId));
    }

    [Fact]
    public async Task WrongSecret_IsRejected()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", new { contractId, status = "success", timestamp = ts, signature = Sign($"{contractId}|success|{ts}", "other-secret") });

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal(0m, await MatchedAsync(contractId));
    }

    [Fact]
    public async Task StaleTimestamp_IsRejected_AsReplay()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();
        var oldTimestamp = DateTimeOffset.UtcNow.AddMinutes(-10).ToUnixTimeSeconds();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", SignedPayload(contractId, timestamp: oldTimestamp));

        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal(0m, await MatchedAsync(contractId));
    }

    [Fact]
    public async Task SignedNonSuccessStatus_IsIgnored()
    {
        var contractId = await SeedUnpaidContractAsync();
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", SignedPayload(contractId, status: "failure"));

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(0m, await MatchedAsync(contractId));
    }
}

/// <summary>
/// Without a configured webhook secret the legacy webhook is disabled.
/// </summary>
public class PaymentsWebhookNotConfiguredTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public PaymentsWebhookNotConfiguredTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task Webhook_WithoutSecret_Returns503_AndDoesNotTouchContract()
    {
        int contractId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var c = new Contract { InputUserId = 123, ContractState = ContractState.Submitted, EntryDate = DateTime.Now, Amount = 900m, AmtMatched = 0m, IsActive = true, IsDeleted = false, Stamp = 0 };
            db.Contracts.Add(c);
            await db.SaveChangesAsync();
            contractId = c.Id;
        }
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/payments/webhook", new { status = "success", contractId, timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), signature = "abc" });

        Assert.Equal(HttpStatusCode.ServiceUnavailable, resp.StatusCode);
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.Equal(0m, await db2.Contracts.AsNoTracking().Where(c => c.Id == contractId).Select(c => c.AmtMatched).SingleAsync());
    }
}
