using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Models;
using OnlineContract.Helpers;
using Xunit;

namespace OnlineContract.Tests;

public class PaymentNotesTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public PaymentNotesTests(WebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task OnlinePayment_Success_CreatesNote()
    {
        // Seed contract and payment
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            Id = 9001,
            InputUserId = 123,
            ContractState = ContractState.Draft,
            EntryDate = DateTime.Now,
            Amount = 1500m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);

        var det = new ContractDet
        {
            Id = 9002,
            ContractId = 9001,
            ProductVariantId = 101,
            Quantity = 1,
            Amount = 1500m,
            ProductName = "T-Shirt",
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
            PaymentId = 9003,
            ContractId = 9001,
            Provider = "WSPay",
            ExternalOrderId = "C-9001-payment",
            AmountGross = 1500m,
            Currency = "RSD",
            Status = "Pending",
            TransactionId = "TX-9001",
            CreatedDt = DateTime.Now
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Count existing notes for this contract
        var notesBefore = await db.Notes.CountAsync(n => n.ContractId == 9001);

        // Simulate payment callback
        var (client, _) = await _factory.CreateAuthenticatedClientAsync("testuser", "Password1");
        var callback = await client.PostAsJsonAsync("/api/payments/wspay/callback", new
        {
            status = "success",
            contractId = 9001,
            external_order_id = "C-9001-payment",
            transaction_id = "TX-9001"
        });

        Assert.True(callback.IsSuccessStatusCode);

        // Verify note was created
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();

        var notesAfter = await db2.Notes.CountAsync(n => n.ContractId == 9001);
        Assert.Equal(notesBefore + 1, notesAfter);

        var note = await db2.Notes.FirstOrDefaultAsync(n => n.ContractId == 9001 && n.Subject == "Online payment");
        Assert.NotNull(note);
        Assert.Contains("Online payment completed successfully", note!.Comment);
        Assert.Contains("1500", note.Comment);
        Assert.Contains("TX-9001", note.Comment);
    }

    [Fact]
    public async Task Refund_Success_CreatesNote()
    {
        // Seed contract (Cancelled) and payment (Succeeded)
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            Id = 9010,
            InputUserId = 124,
            ContractState = ContractState.Cancelled,
            CancelledDt = DateTime.Now.AddDays(-1),
            EntryDate = DateTime.Now.AddDays(-5),
            Amount = 2000m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);

        var payment = new Payment
        {
            PaymentId = 9011,
            ContractId = 9010,
            Provider = "WSPay",
            ExternalOrderId = "C-9010-payment",
            AmountGross = 2000m,
            Currency = "RSD",
            Status = "Succeeded",
            TransactionId = "TX-9010",
            CreatedDt = DateTime.Now.AddDays(-5)
        };
        db.Payments.Add(payment);
        await db.SaveChangesAsync();

        // Count existing notes
        var notesBefore = await db.Notes.CountAsync(n => n.ContractId == 9010);

        // Process refund as admin
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie);

        var refundResp = await client.PostAsJsonAsync("/api/payments/9011/refund", new
        {
            Amount = 500m,
            Reason = "Partial refund test"
        });

        Assert.True(refundResp.IsSuccessStatusCode, $"Refund failed: {await refundResp.Content.ReadAsStringAsync()}");

        // Verify note was created
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();

        var notesAfter = await db2.Notes.CountAsync(n => n.ContractId == 9010);
        Assert.Equal(notesBefore + 1, notesAfter);

        var note = await db2.Notes.FirstOrDefaultAsync(n => n.ContractId == 9010 && n.Subject == "Refund processed");
        Assert.NotNull(note);
        Assert.Contains("500.00", note!.Comment);
        Assert.Contains("2000.00", note.Comment);
        Assert.Contains("Payment ID: 9011", note.Comment);
    }

    [Fact]
    public async Task RefundRejection_CreatesNote()
    {
        // Seed contract, payment, and approval task
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            Id = 9020,
            InputUserId = 125,
            ContractState = ContractState.Cancelled,
            CancelledDt = DateTime.Now.AddDays(-1),
            EntryDate = DateTime.Now.AddDays(-5),
            Amount = 3000m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);

        var payment = new Payment
        {
            PaymentId = 9021,
            ContractId = 9020,
            Provider = "WSPay",
            ExternalOrderId = "C-9020-payment",
            AmountGross = 3000m,
            Currency = "RSD",
            Status = "Succeeded",
            TransactionId = "TX-9020",
            CreatedDt = DateTime.Now.AddDays(-5)
        };
        db.Payments.Add(payment);

        // Create a refund approval task
        var task = new TaskItem
        {
            Id = 9022,
            Subject = "Refund Approval - Payment #9021",
            Comments = "Refund request for payment #9021.\n" +
                       "Original Amount: 3000 RSD\n" +
                       "Refund Amount: 1500.00 RSD\n" +
                       "External Order: C-9020-payment\n",
            InputDt = DateTime.Now,
            AssignedToUserId = 124, // Admin
            InitiatedByUserId = 125,
            Priority = (int)TaskPriority.High,
            Status = (int)OnlineContract.Helpers.TaskStatus.Started,
            ReminderDt = DateTime.Now.AddDays(1),
            ContractId = 9020,
            CompletedDt = new DateTime(1900, 1, 1),
            Stamp = 0
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();

        // Count existing notes
        var notesBefore = await db.Notes.CountAsync(n => n.ContractId == 9020);

        // Reject the task as admin
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie);

        var rejectResp = await client.PostAsJsonAsync("/api/tasks/9022/status", new
        {
            NextStatusId = (int)OnlineContract.Helpers.TaskStatus.Rejected,
            Comment = "Refund not justified"
        });

        Assert.True(rejectResp.IsSuccessStatusCode, $"Reject failed: {await rejectResp.Content.ReadAsStringAsync()}");

        // Verify notes were created (one for status change, one for rejection)
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();

        var notesAfter = await db2.Notes.CountAsync(n => n.ContractId == 9020);
        Assert.True(notesAfter >= notesBefore + 2, $"Expected at least 2 new notes, got {notesAfter - notesBefore}");

        var rejectedNote = await db2.Notes.FirstOrDefaultAsync(n => n.ContractId == 9020 && n.Subject == "Refund rejected");
        Assert.NotNull(rejectedNote);
        Assert.Contains("1500", rejectedNote!.Comment);
        Assert.Contains("Refund not justified", rejectedNote.Comment);
    }

    [Fact]
    public async Task RefundApproval_ProcessesRefund_AndCreatesNote()
    {
        // Seed contract, payment, and approval task
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var contract = new Contract
        {
            Id = 9030,
            InputUserId = 125,
            ContractState = ContractState.Cancelled,
            CancelledDt = DateTime.Now.AddDays(-1),
            EntryDate = DateTime.Now.AddDays(-5),
            Amount = 4000m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);

        var payment = new Payment
        {
            PaymentId = 9031,
            ContractId = 9030,
            Provider = "WSPay",
            ExternalOrderId = "C-9030-payment",
            AmountGross = 4000m,
            Currency = "RSD",
            Status = "Succeeded",
            TransactionId = "TX-9030",
            CreatedDt = DateTime.Now.AddDays(-5)
        };
        db.Payments.Add(payment);

        // Create a refund approval task
        var task = new TaskItem
        {
            Id = 9032,
            Subject = "Refund Approval - Payment #9031",
            Comments = "Refund request for payment #9031.\n" +
                       "Original Amount: 4000 RSD\n" +
                       "Refund Amount: 2000.00 RSD\n" +
                       "External Order: C-9030-payment\n",
            InputDt = DateTime.Now,
            AssignedToUserId = 124, // Admin
            InitiatedByUserId = 125,
            Priority = (int)TaskPriority.High,
            Status = (int)OnlineContract.Helpers.TaskStatus.Started,
            ReminderDt = DateTime.Now.AddDays(1),
            ContractId = 9030,
            CompletedDt = new DateTime(1900, 1, 1),
            Stamp = 0
        };
        db.Tasks.Add(task);
        await db.SaveChangesAsync();

        // Count existing notes
        var notesBefore = await db.Notes.CountAsync(n => n.ContractId == 9030);

        // Approve the task as admin
        var (client, authCookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie);

        var approveResp = await client.PostAsJsonAsync("/api/tasks/9032/status", new
        {
            NextStatusId = (int)OnlineContract.Helpers.TaskStatus.Approved,
            Comment = "Approved for refund"
        });

        Assert.True(approveResp.IsSuccessStatusCode, $"Approve failed: {await approveResp.Content.ReadAsStringAsync()}");

        // Verify refund note was created
        using var scope2 = _factory.Services.CreateScope();
        var db2 = scope2.ServiceProvider.GetRequiredService<AppDbContext>();

        var refundNote = await db2.Notes.FirstOrDefaultAsync(n => n.ContractId == 9030 && n.Subject == "Refund processed");
        Assert.NotNull(refundNote);
        Assert.Contains("2000.00", refundNote!.Comment);

        // Verify payment status changed
        var updatedPayment = await db2.Payments.FirstOrDefaultAsync(p => p.PaymentId == 9031);
        Assert.NotNull(updatedPayment);
        Assert.Equal("PartiallyRefunded", updatedPayment!.Status);
    }
}
