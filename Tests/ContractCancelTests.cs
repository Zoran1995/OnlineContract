using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Tests for customer contract cancellation functionality.
/// </summary>
public class ContractCancelTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public ContractCancelTests(WebAppFactory factory) { _factory = factory; }

    private async Task<int> SeedContractForUserAsync(int userId, ContractState state, decimal amount = 1000m)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            InputUserId = userId,
            ContractState = state,
            EntryDate = DateTime.Now,
            Amount = amount,
            AmtMatched = 0,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();

        // Add an item
        var item = new ContractDet
        {
            ContractId = contract.Id,
            ProductName = "Test Product",
            ProductVariantId = 1,
            Quantity = 1,
            Amount = amount,
            AmtGross = amount,
            ItemStateId = ProductStateInOrder.Draft,
            InputDt = DateTime.Now,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.ContractDets.Add(item);
        await db.SaveChangesAsync();

        return contract.Id;
    }

    [Fact]
    public async Task Cancel_DraftContract_Succeeds()
    {
        // Arrange - create customer and contract
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Draft);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "Changed my mind" });

        // Assert
        Assert.True(resp.IsSuccessStatusCode, $"Expected success but got {resp.StatusCode}");
        var result = await resp.Content.ReadFromJsonAsync<CancelResult>();
        Assert.NotNull(result);
        Assert.True(result!.Success);
        Assert.Contains("cancelled", result.Message, StringComparison.OrdinalIgnoreCase);

        // Verify contract state
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Cancelled, contract!.ContractState);
        Assert.NotNull(contract.CancelledDt);

        // Verify note was created
        var note = await db.Notes.FirstOrDefaultAsync(n => n.ContractId == contractId && n.Subject == "Order Cancelled");
        Assert.NotNull(note);
        Assert.Contains("Changed my mind", note!.Comment ?? "");
    }

    [Fact]
    public async Task Cancel_SubmittedContract_Succeeds()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Submitted);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "Found better price" });

        // Assert
        Assert.True(resp.IsSuccessStatusCode);
        var result = await resp.Content.ReadFromJsonAsync<CancelResult>();
        Assert.True(result!.Success);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Cancelled, contract!.ContractState);
    }

    [Fact]
    public async Task Cancel_InProgressContract_Succeeds()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.InProgress);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "" });

        // Assert
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Cancelled, contract!.ContractState);

        // Verify note contains "No reason provided"
        var note = await db.Notes.FirstOrDefaultAsync(n => n.ContractId == contractId);
        Assert.NotNull(note);
        Assert.Contains("No reason provided", note!.Comment ?? "");
    }

    [Fact]
    public async Task Cancel_CompletedContract_Succeeds()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Completed);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "Need to return" });

        // Assert
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Cancelled, contract!.ContractState);
    }

    [Fact]
    public async Task Cancel_AlreadyCancelledContract_Fails()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Cancelled);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "test" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
        var result = await resp.Content.ReadFromJsonAsync<CancelResult>();
        Assert.False(result!.Success);
    }

    [Fact]
    public async Task Cancel_DeliveredContract_Fails()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Delivered);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "test" });

        // Assert
        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Cancel_VerifiesContractAndNoteCreated()
    {
        // Arrange
        var (client, _, userId) = await _factory.CreateCustomerClientAsync();
        var contractId = await SeedContractForUserAsync(userId, ContractState.Submitted);

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contractId}/cancel", new { reason = "test reason" });

        // Assert
        Assert.True(resp.IsSuccessStatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        
        // Verify contract is cancelled
        var contract = await db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId);
        Assert.Equal(ContractState.Cancelled, contract!.ContractState);
        Assert.NotNull(contract.CancelledDt);
        
        // Verify note was created with reason
        var note = await db.Notes.FirstOrDefaultAsync(n => n.ContractId == contractId);
        Assert.NotNull(note);
        Assert.Contains("test reason", note!.Comment ?? "");
    }

    [Fact]
    public async Task Cancel_OtherUserContract_Returns403()
    {
        // Arrange - create contract for a different user
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var otherContract = new Contract
        {
            InputUserId = 99999, // Different user
            ContractState = ContractState.Draft,
            EntryDate = DateTime.Now,
            Amount = 1000m,
            IsActive = true,
            IsDeleted = false
        };
        db.Contracts.Add(otherContract);
        await db.SaveChangesAsync();

        var (client, _, _) = await _factory.CreateCustomerClientAsync();

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{otherContract.Id}/cancel", new { reason = "test" });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    [Fact]
    public async Task Cancel_NonExistentContract_Returns404()
    {
        // Arrange
        var (client, _, _) = await _factory.CreateCustomerClientAsync();

        // Act
        var resp = await client.PostAsJsonAsync("/api/contracts/999999/cancel", new { reason = "test" });

        // Assert
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task Cancel_AsNonCustomer_Returns403()
    {
        // Arrange - use admin user
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie!);

        // Seed contract for any user
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract
        {
            InputUserId = 1,
            ContractState = ContractState.Draft,
            EntryDate = DateTime.Now,
            Amount = 1000m,
            IsActive = true,
            IsDeleted = false
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();

        // Act
        var resp = await client.PostAsJsonAsync($"/api/contracts/{contract.Id}/cancel", new { reason = "test" });

        // Assert
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
    }

    private class CancelResult
    {
        public bool Success { get; set; }
        public string? Message { get; set; }
    }
}
