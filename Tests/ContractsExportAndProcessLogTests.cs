using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

public class ContractsExportTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;

    public ContractsExportTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    private async Task<int> CreateContractAsync(int ownerId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var contract = new Contract
        {
            InputUserId = ownerId,
            ContractState = ContractState.Submitted,
            EntryDate = DateTime.Now.AddDays(-2),
            Amount = 123m,
            IsActive = true,
            IsDeleted = false,
            Stamp = 0
        };
        db.Contracts.Add(contract);
        await db.SaveChangesAsync();
        return contract.Id;
    }

    private static async Task<string[]> ExportedIdsAsync(HttpClient client)
    {
        var response = await client.GetAsync("/api/contracts/export");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var csv = await response.Content.ReadAsStringAsync();
        return csv.Split('\n', StringSplitOptions.RemoveEmptyEntries).Skip(1).Select(line => line.Split(',')[0].Trim()).ToArray();
    }

    [Fact]
    public async Task Export_UserWithoutStaffRole_GetsOnlyOwnContracts()
    {
        // Role 3 is neither a customer nor staff; such a user used to export every contract
        var (userId, code) = await TestUsers.CreateAsync(_factory, roleId: 3);
        var own = await CreateContractAsync(userId);
        var foreign = await CreateContractAsync(126);
        var client = await TestUsers.LoginAsync(_factory, code);

        var ids = await ExportedIdsAsync(client);

        Assert.Contains(own.ToString(), ids);
        Assert.DoesNotContain(foreign.ToString(), ids);
    }

    [Fact]
    public async Task Export_Customer_GetsOnlyOwnContracts_AndStaffGetsAll()
    {
        var (customerId, customerCode) = await TestUsers.CreateAsync(_factory, roleId: 5);
        var own = await CreateContractAsync(customerId);
        var foreign = await CreateContractAsync(126);

        var customerIds = await ExportedIdsAsync(await TestUsers.LoginAsync(_factory, customerCode));
        Assert.Contains(own.ToString(), customerIds);
        Assert.DoesNotContain(foreign.ToString(), customerIds);

        var workerIds = await ExportedIdsAsync(await TestUsers.CreateAndLoginAsync(_factory, roleId: 6));
        Assert.Contains(own.ToString(), workerIds);
        Assert.Contains(foreign.ToString(), workerIds);
    }

    [Fact]
    public async Task Export_CustomerNameStartingWithAFormula_IsWrittenAsText()
    {
        var (customerId, _) = await TestUsers.CreateAsync(_factory, roleId: 5);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var user = await db.AxUsers.FindAsync(customerId);
            user!.FirstName = "=HYPERLINK(\"http://evil.example\")";
            user.LastName = "X";
            await db.SaveChangesAsync();
        }
        await CreateContractAsync(customerId);
        var worker = await TestUsers.CreateAndLoginAsync(_factory, roleId: 6);

        var csv = await (await worker.GetAsync("/api/contracts/export")).Content.ReadAsStringAsync();

        Assert.Contains("\"'=HYPERLINK(\"\"http://evil.example\"\") X\"", csv);
        Assert.DoesNotContain(",=HYPERLINK", csv);
        Assert.DoesNotContain(",\"=HYPERLINK", csv);
    }
}

public class ProcessLogPagingTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;

    public ProcessLogPagingTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    [Fact]
    public async Task Get_WithPageAndPageSizeZero_ReturnsTheFirstPageInsteadOfNothing()
    {
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Tasks.Add(new TaskItem
            {
                Subject = "EOM Report Generation",
                Comments = "Finished",
                InputDt = DateTime.Now,
                AssignedToUserId = 2,
                InitiatedByUserId = 2,
                Priority = (int)TaskPriority.Low,
                Status = (int)OnlineContract.Helpers.TaskStatus.Successful,
                Stamp = 0
            });
            await db.SaveChangesAsync();
        }
        var (admin, cookie) = await _factory.CreateAuthenticatedClientAsync("admin", "Password1");
        if (!string.IsNullOrEmpty(cookie)) admin.DefaultRequestHeaders.Add("Cookie", cookie);

        var response = await admin.GetAsync("/api/processlog?page=0&pageSize=0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("items").GetArrayLength() > 0);
        Assert.True(body.GetProperty("totalPages").GetInt32() >= 1);
    }
}
