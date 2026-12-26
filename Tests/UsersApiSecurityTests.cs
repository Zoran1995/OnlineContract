using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// /api/users must only be usable by managers and administrators; managers cannot create or change administrators.
/// </summary>
public class UsersApiSecurityTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public UsersApiSecurityTests(WebAppFactory factory) { _factory = factory; }

    private static object NewUserPayload(int roleId, string? lastName = null)
    {
        var code = $"nu{Guid.NewGuid():N}".Substring(0, 20);
        return new
        {
            Code = code,
            FirstName = "New",
            LastName = lastName ?? "User",
            Email = $"{code}@example.com",
            Phone = "+381601234567",
            RoleId = roleId,
            IsGroup = false,
            OwnerId = 0,
            Password = "Password1",
            IsTempPassword = false
        };
    }

    private async Task<(bool IsActive, int Stamp, int RoleId)> ReadUserAsync(int id)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var u = await db.AxUsers.AsNoTracking().SingleAsync(x => x.Id == id);
        return (u.IsActive, u.Stamp, u.RoleId);
    }

    [Fact]
    public async Task Anonymous_GetsUnauthorized_ForListCreateUpdateAndStateChanges()
    {
        var target = await TestUsers.CreateAsync(_factory, 5);
        var client = _factory.CreateClientNoRedirect();
        client.DefaultRequestHeaders.Add("Accept", "application/json");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/users?page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync("/api/users", NewUserPayload(8))).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PutAsJsonAsync($"/api/users/{target.Id}", new { RoleId = 8, Email = "x@example.com", Phone = "+381601234567", Stamp = 0 })).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"/api/users/{target.Id}/deactivate?stamp=0", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync($"/api/users/{target.Id}/delete", null)).StatusCode);

        Assert.True((await ReadUserAsync(target.Id)).IsActive);
    }

    [Theory]
    [InlineData("testuser")]
    [InlineData("worker")]
    public async Task CustomerAndWorker_AreForbidden(string user)
    {
        var target = await TestUsers.CreateAsync(_factory, 5);
        var client = await TestUsers.LoginAsync(_factory, user);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/users?page=1&pageSize=10")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/users", NewUserPayload(8))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/users/{target.Id}/deactivate?stamp=0", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/users/{target.Id}/activate?stamp=0", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/users/{target.Id}/delete", null)).StatusCode);

        Assert.True((await ReadUserAsync(target.Id)).IsActive);
    }

    [Fact]
    public async Task ChangeTempPassword_StaysAvailableWithoutSignIn()
    {
        var client = _factory.CreateClientNoRedirect();
        var resp = await client.PostAsJsonAsync("/api/users/change-temp-password", new { code = "no-such-user-abc", newPassword = "Password2", confirmPassword = "Password2", stamp = 0 });
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)body!["success"]!);
    }

    [Fact]
    public async Task Admin_CreatesUser_AndAuditUserComesFromSession_NotQueryString()
    {
        var client = await TestUsers.LoginAsync(_factory, "admin");
        var resp = await client.PostAsJsonAsync("/api/users?userId=999", NewUserPayload(6));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)body!["success"]!);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var created = await db.AxUsers.AsNoTracking().SingleAsync(u => u.Id == (int)body["id"]!);
        Assert.Equal(124, created.InputUserId);
        Assert.Equal(6, created.RoleId);
    }

    [Fact]
    public async Task Manager_CanManageRegularUsers()
    {
        var target = await TestUsers.CreateAsync(_factory, 6);
        var client = await TestUsers.CreateAndLoginAsync(_factory, 7);

        var list = await client.GetAsync("/api/users?page=1&pageSize=10");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);

        var deactivate = await client.PostAsync($"/api/users/{target.Id}/deactivate?stamp=0", null);
        Assert.Equal(HttpStatusCode.OK, deactivate.StatusCode);
        Assert.False((await ReadUserAsync(target.Id)).IsActive);
    }

    [Fact]
    public async Task Manager_CannotCreateAdministrator_OrPromoteToAdministrator()
    {
        var target = await TestUsers.CreateAsync(_factory, 6);
        var client = await TestUsers.CreateAndLoginAsync(_factory, 7);

        var create = await client.PostAsJsonAsync("/api/users", NewUserPayload(8));
        Assert.Equal(HttpStatusCode.Forbidden, create.StatusCode);

        var promote = await client.PutAsJsonAsync($"/api/users/{target.Id}", new { RoleId = 8, Email = $"p{target.Code}@example.com", Phone = "+381601234567", Stamp = 0 });
        Assert.Equal(HttpStatusCode.Forbidden, promote.StatusCode);
        Assert.Equal(6, (await ReadUserAsync(target.Id)).RoleId);
    }

    [Fact]
    public async Task Manager_CannotChangeAdministratorAccount()
    {
        var adminTarget = await TestUsers.CreateAsync(_factory, 8);
        var client = await TestUsers.CreateAndLoginAsync(_factory, 7);

        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/users/{adminTarget.Id}/deactivate?stamp=0", null)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync($"/api/users/{adminTarget.Id}/delete", null)).StatusCode);
        var update = await client.PutAsJsonAsync($"/api/users/{adminTarget.Id}", new { Password = "Takeover1", Email = $"{adminTarget.Code}@example.com", Phone = "+381601234567", Stamp = 0 });
        Assert.Equal(HttpStatusCode.Forbidden, update.StatusCode);

        Assert.True((await ReadUserAsync(adminTarget.Id)).IsActive);
    }

    [Fact]
    public async Task Manager_CanCreateTeamWithAnyRole()
    {
        // Teams can never sign in (login, temp-password change and password reset all reject them),
        // so their role grants no privileges and the Administrator restriction does not apply (users page allows it).
        var client = await TestUsers.CreateAndLoginAsync(_factory, 7);
        var code = $"team{Guid.NewGuid():N}".Substring(0, 20);
        var resp = await client.PostAsJsonAsync("/api/users", new { Code = code, FirstName = "Team", LastName = "Team", Email = $"{code}@example.com", Phone = "+381601234567", RoleId = 8, IsGroup = true, OwnerId = 0, Password = "" });
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)body!["success"]!);
    }

    [Fact]
    public async Task Manager_CannotGetAdministratorSession_ThroughTeamWithTemporaryPassword()
    {
        var manager = await TestUsers.CreateAndLoginAsync(_factory, 7);
        var code = $"team{Guid.NewGuid():N}".Substring(0, 20);
        var create = await manager.PostAsJsonAsync("/api/users", new { Code = code, FirstName = "Team", LastName = "Team", Email = $"{code}@example.com", Phone = "+381601234567", RoleId = 8, IsGroup = true, OwnerId = 0, Password = "", IsTempPassword = true });
        Assert.True((bool)(await create.Content.ReadFromJsonAsync<JsonObject>())!["success"]!);

        var anonymous = _factory.CreateClientNoRedirect();
        var change = await anonymous.PostAsJsonAsync("/api/users/change-temp-password", new { code, newPassword = "Takeover9", confirmPassword = "Takeover9", stamp = 1 });
        var body = await change.Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)body!["success"]!);
        Assert.False(change.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(".OnlineContract.Auth=")));
    }

    [Fact]
    public async Task DeactivatedUser_WithTemporaryPassword_CannotSignInThroughPasswordChange()
    {
        var (id, code) = await TestUsers.CreateAsync(_factory, 5);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var u = await db.AxUsers.SingleAsync(x => x.Id == id);
            u.IsActive = false;
            u.IsTempPassword = true;
            u.Stamp = 1;
            await db.SaveChangesAsync();
        }
        var client = _factory.CreateClientNoRedirect();

        // Login reports the deactivation instead of offering a password change.
        var login = await (await client.PostAsJsonAsync("/api/login", new { Code = code, Password = TestUsers.Password })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)login!["success"]!);
        Assert.Null(login["mustChangePassword"]);
        Assert.Contains("deactivated", (string?)login["message"]);

        var change = await client.PostAsJsonAsync("/api/users/change-temp-password", new { code, newPassword = "NewPass9x", confirmPassword = "NewPass9x", stamp = 1 });
        var body = await change.Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)body!["success"]!);
        Assert.False(change.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(".OnlineContract.Auth=")));
    }

    [Fact]
    public async Task Create_WithTooLongLastName_ReturnsValidationMessage()
    {
        var client = await TestUsers.LoginAsync(_factory, "admin");
        var resp = await client.PostAsJsonAsync("/api/users", NewUserPayload(5, lastName: new string('b', 51)));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)body!["success"]!);
        Assert.Contains("Last name must be at most 50 characters", (string?)body["message"]);
    }
}
