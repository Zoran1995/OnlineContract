using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Bug 1: Approval Rules and Processes are for Managers and Administrators only. Workers used to get both pages and could
/// read, change and run everything through the APIs (only the menu was meant to be role-dependent). The pages, the route
/// shells and every API action are checked here, not only the menu.
/// </summary>
public class ApprovalRulesAndProcessesAccessTests : IClassFixture<WebAppFactory>
{
    private const int Customer = 5;
    private const int Worker = 6;
    private const int Manager = 7;
    private const int Administrator = 8;

    // The rewritten route, the file itself and the route shell ("/approvalrules/" is not rewritten and reaches the MapGet in Program.cs)
    private static readonly string[] PageUrls =
        { "/approvalrules", "/approvalrules.html", "/approvalrules/", "/processes", "/processes.html", "/processes/" };

    private readonly WebAppFactory _factory;

    public ApprovalRulesAndProcessesAccessTests(WebAppFactory factory)
    {
        _factory = factory;
    }

    public static TheoryData<int, string> DeniedPages() => PagesFor(Worker, Customer);
    public static TheoryData<int, string> AllowedPages() => PagesFor(Manager, Administrator);

    public static TheoryData<string> AllPages()
    {
        var data = new TheoryData<string>();
        foreach (var url in PageUrls) data.Add(url);
        return data;
    }

    private static TheoryData<int, string> PagesFor(params int[] roles)
    {
        var data = new TheoryData<int, string>();
        foreach (var role in roles)
            foreach (var url in PageUrls) data.Add(role, url);
        return data;
    }

    #region Pages

    [Theory]
    [MemberData(nameof(DeniedPages))]
    public async Task WorkerAndCustomer_AreSentHome_FromEveryApprovalRulesAndProcessesUrl(int roleId, string url)
    {
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal("/home", response.Headers.Location!.ToString());
        Assert.DoesNotContain("<html", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [MemberData(nameof(AllowedPages))]
    public async Task ManagerAndAdministrator_GetTheApprovalRulesAndProcessesPages(int roleId, string url)
    {
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var expectedScript = url.StartsWith("/approvalrules", StringComparison.Ordinal) ? "/js/approvalrules.js" : "/js/processes.js";
        Assert.Contains(expectedScript, await response.Content.ReadAsStringAsync());
        // Never stored: a browser must not show the page from its cache to the next user (e.g. a Worker after a Manager)
        Assert.True(response.Headers.CacheControl?.NoStore, $"Cache-Control of {url}: {response.Headers.CacheControl}");
    }

    [Theory]
    [MemberData(nameof(AllPages))]
    public async Task Anonymous_IsSentToLogin(string url)
    {
        var client = _factory.CreateClientNoRedirect();

        var response = await client.GetAsync(url);

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Contains("/login", response.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    #endregion

    #region Approval Rules API

    [Theory]
    [InlineData(Worker)]
    [InlineData(Customer)]
    public async Task WorkerAndCustomer_CannotReadApprovalRules_AndGetNoRuleData(int roleId)
    {
        var (ruleId, _, name) = await CreateApprovalRuleAsync();
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);

        foreach (var url in new[] { "/api/approval-rules?page=1&pageSize=200", $"/api/approval-rules/{ruleId}" })
        {
            var response = await client.GetAsync(url);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(name, body);
            Assert.DoesNotContain("Refund Payment", body);
        }
    }

    [Theory]
    [InlineData(Worker)]
    [InlineData(Customer)]
    public async Task WorkerAndCustomer_CannotChangeApprovalRules(int roleId)
    {
        var (ruleId, stamp, name) = await CreateApprovalRuleAsync();
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);
        var update = new { name = "Changed by " + roleId, description = "Changed", assignedToId = 124, amtThreshold = 5m, pctThreshold = 0m, stamp };

        var responses = new[]
        {
            await client.PutAsJsonAsync($"/api/approval-rules/{ruleId}", update),
            await client.PostAsync($"/api/approval-rules/{ruleId}/deactivate?stamp={stamp}", null),
            await client.PostAsync($"/api/approval-rules/{ruleId}/activate?stamp={stamp}", null),
            await client.PostAsync($"/api/approval-rules/{ruleId}/delete?stamp={stamp}", null)
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        var rule = await ReadApprovalRuleAsync(ruleId);
        Assert.Equal(name, rule.Name);
        Assert.Equal(stamp, rule.Stamp);
        Assert.True(rule.IsActive);
        Assert.False(rule.IsDeleted);
    }

    [Fact]
    public async Task Anonymous_CannotReadOrChangeApprovalRules()
    {
        var (ruleId, stamp, name) = await CreateApprovalRuleAsync();
        var client = _factory.CreateClientNoRedirect();
        var update = new { name = "Changed anonymously", description = "Changed", assignedToId = 124, amtThreshold = 5m, pctThreshold = 0m, stamp };

        var list = await client.GetAsync("/api/approval-rules?page=1&pageSize=200");
        var get = await client.GetAsync($"/api/approval-rules/{ruleId}");
        var changes = new[]
        {
            await client.PutAsJsonAsync($"/api/approval-rules/{ruleId}", update),
            await client.PostAsync($"/api/approval-rules/{ruleId}/deactivate?stamp={stamp}", null),
            await client.PostAsync($"/api/approval-rules/{ruleId}/activate?stamp={stamp}", null),
            await client.PostAsync($"/api/approval-rules/{ruleId}/delete?stamp={stamp}", null)
        };

        // These endpoints have no [Authorize]; like before, a request without a session is refused with 403
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.DoesNotContain(name, await list.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Forbidden, get.StatusCode);
        Assert.DoesNotContain(name, await get.Content.ReadAsStringAsync());
        Assert.All(changes, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        var rule = await ReadApprovalRuleAsync(ruleId);
        Assert.Equal(name, rule.Name);
        Assert.Equal(stamp, rule.Stamp);
        Assert.True(rule.IsActive);
        Assert.False(rule.IsDeleted);
    }

    #endregion

    #region Processes API

    [Theory]
    [InlineData(Worker)]
    [InlineData(Customer)]
    public async Task WorkerAndCustomer_CannotListChangeRunOrCancelProcesses(int roleId)
    {
        var (processId, name) = await CreateProcessAsync();
        var before = await ReadProcessAsync(processId);
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);

        var list = await client.GetAsync("/api/processes?page=1&pageSize=200");
        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.DoesNotContain(name, await list.Content.ReadAsStringAsync());

        var responses = new[]
        {
            await client.PostAsync($"/api/processes/{processId}/deactivate", null),
            await client.PostAsync($"/api/processes/{processId}/activate", null),
            await client.PostAsync($"/api/processes/{processId}/run", null),
            await client.PostAsync($"/api/processes/{processId}/cancel", null),
            await client.DeleteAsync($"/api/processes/{processId}")
        };

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        var after = await ReadProcessAsync(processId);
        Assert.True(after.IsActive);
        Assert.False(after.IsDeleted);
        Assert.Equal(before.Stamp, after.Stamp);
        Assert.Equal(before.LastStartDt, after.LastStartDt);
        Assert.Equal(before.LastEndDt, after.LastEndDt);
    }

    [Fact]
    public async Task Anonymous_CannotListOrChangeProcesses()
    {
        var (processId, name) = await CreateProcessAsync();
        var before = await ReadProcessAsync(processId);
        var client = _factory.CreateClientNoRedirect();

        var list = await client.GetAsync("/api/processes?page=1&pageSize=200");
        var changes = new[]
        {
            await client.PostAsync($"/api/processes/{processId}/deactivate", null),
            await client.PostAsync($"/api/processes/{processId}/activate", null),
            await client.PostAsync($"/api/processes/{processId}/run", null),
            await client.PostAsync($"/api/processes/{processId}/cancel", null),
            await client.DeleteAsync($"/api/processes/{processId}")
        };

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.DoesNotContain(name, await list.Content.ReadAsStringAsync());
        Assert.All(changes, r => Assert.Equal(HttpStatusCode.Forbidden, r.StatusCode));
        var after = await ReadProcessAsync(processId);
        Assert.True(after.IsActive);
        Assert.False(after.IsDeleted);
        Assert.Equal(before.Stamp, after.Stamp);
        Assert.Equal(before.LastStartDt, after.LastStartDt);
        Assert.Equal(before.LastEndDt, after.LastEndDt);
    }

    #endregion

    [Theory]
    [InlineData(Manager)]
    [InlineData(Administrator)]
    public async Task ManagerAndAdministrator_CanReadAndChangeApprovalRulesAndProcesses(int roleId)
    {
        var (ruleId, stamp, ruleName) = await CreateApprovalRuleAsync();
        var (processId, processName) = await CreateProcessAsync();
        var client = await TestUsers.CreateAndLoginAsync(_factory, roleId);

        var rules = await client.GetFromJsonAsync<JsonElement>("/api/approval-rules?page=1&pageSize=200");
        Assert.Contains(rules.GetProperty("items").EnumerateArray(), r => r.GetProperty("name").GetString() == ruleName);
        var rule = await client.GetFromJsonAsync<JsonElement>($"/api/approval-rules/{ruleId}");
        Assert.Equal(ruleName, rule.GetProperty("name").GetString());
        var processes = await client.GetFromJsonAsync<JsonElement>("/api/processes?page=1&pageSize=200");
        Assert.Contains(processes.GetProperty("items").EnumerateArray(), p => p.GetProperty("name").GetString() == processName);

        var deactivateRule = await client.PostAsync($"/api/approval-rules/{ruleId}/deactivate?stamp={stamp}", null);
        var deactivateProcess = await client.PostAsync($"/api/processes/{processId}/deactivate", null);

        Assert.Equal(HttpStatusCode.OK, deactivateRule.StatusCode);
        Assert.True((await deactivateRule.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("success").GetBoolean());
        Assert.Equal(HttpStatusCode.OK, deactivateProcess.StatusCode);
        Assert.False((await ReadApprovalRuleAsync(ruleId)).IsActive);
        Assert.False((await ReadProcessAsync(processId)).IsActive);
    }

    #region Helpers

    private async Task<(int Id, int Stamp, string Name)> CreateApprovalRuleAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rule = new ApprovalRule
        {
            Name = "Access test rule " + Guid.NewGuid().ToString("N")[..8],
            Description = "Bug 1 access test",
            IsActive = true,
            IsDeleted = false,
            TaskAssignedToId = 124,
            AmtThreshold = 1000m,
            PctThreshold = 0m,
            ApprovalRuleContextId = (int)ApprovalRuleContext.RefundPayment,
            Stamp = 3
        };
        db.ApprovalRules.Add(rule);
        await db.SaveChangesAsync();
        return (rule.Id, rule.Stamp, rule.Name);
    }

    private async Task<ApprovalRule> ReadApprovalRuleAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.ApprovalRules.AsNoTracking().SingleAsync(r => r.Id == id);
    }

    private async Task<(int Id, string Name)> CreateProcessAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var process = new SchedulerProcess
        {
            Name = "Access test process " + Guid.NewGuid().ToString("N")[..8],
            Description = "Bug 1 access test",
            LastStartDt = new DateTime(2026, 1, 1, 3, 0, 0),
            LastEndDt = new DateTime(2026, 1, 1, 3, 0, 5),
            NextRunDt = DateTime.Now.AddDays(1),
            IsActive = true,
            IsDeleted = false,
            Stamp = 2
        };
        db.SchedulerProcesses.Add(process);
        await db.SaveChangesAsync();
        return (process.Id, process.Name);
    }

    private async Task<SchedulerProcess> ReadProcessAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.SchedulerProcesses.AsNoTracking().SingleAsync(p => p.Id == id);
    }

    #endregion
}
