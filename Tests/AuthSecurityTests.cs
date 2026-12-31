using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Registration role assignment, login responses that do not reveal which accounts exist,
/// and upgrading legacy password hashes on login.
/// </summary>
public class AuthSecurityTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public AuthSecurityTests(WebAppFactory factory) { _factory = factory; }

    private static object RegisterPayload(string username, int? roleId = null, string firstName = "Ana") => new
    {
        firstName,
        lastName = "Test",
        email = $"{username}@example.com",
        phone = "+381641234567",
        username,
        password = "Password1",
        city = "Belgrade",
        streetAddress = "Street 1",
        postalCode = "11000",
        roleId
    };

    private static string NewUsername() => $"reg{Guid.NewGuid():N}".Substring(0, 20);

    private async Task<int?> RoleOfAsync(string code)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return await db.AxUsers.AsNoTracking().Where(u => u.Code == code).Select(u => (int?)u.RoleId).FirstOrDefaultAsync();
    }

    [Theory]
    [InlineData(8)]
    [InlineData(7)]
    [InlineData(6)]
    public async Task AnonymousRegistration_WithPrivilegedRole_IsRejected_AndNoUserCreated(int requestedRole)
    {
        var client = _factory.CreateClientNoRedirect();
        var username = NewUsername();

        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username, requestedRole));

        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Null(await RoleOfAsync(username));
    }

    [Fact]
    public async Task AnonymousRegistration_WithoutRole_CreatesCustomer()
    {
        var client = _factory.CreateClientNoRedirect();
        var username = NewUsername();

        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!);
        Assert.Equal(5, (int)body["roleId"]!);
        Assert.Equal(5, await RoleOfAsync(username));
    }

    [Fact]
    public async Task AnonymousRegistration_WithExplicitCustomerRole_IsAllowed()
    {
        var client = _factory.CreateClientNoRedirect();
        var username = NewUsername();

        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username, 5));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!);
        Assert.Equal(5, await RoleOfAsync(username));
    }

    [Fact]
    public async Task Administrator_CanRegisterWorker()
    {
        var client = await TestUsers.LoginAsync(_factory, "admin");
        var username = NewUsername();

        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username, 6));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!);
        Assert.Equal(6, await RoleOfAsync(username));
    }

    [Fact]
    public async Task Manager_CannotRegisterAdministrator_ButCanRegisterWorker()
    {
        var manager = await TestUsers.CreateAsync(_factory, 7);

        var client1 = await TestUsers.LoginAsync(_factory, manager.Code);
        var adminAttempt = NewUsername();
        var resp1 = await client1.PostAsJsonAsync("/api/register", RegisterPayload(adminAttempt, 8));
        Assert.Equal(HttpStatusCode.Forbidden, resp1.StatusCode);
        Assert.Null(await RoleOfAsync(adminAttempt));

        // Registration signs in as the new account, so use a fresh manager session.
        var client2 = await TestUsers.LoginAsync(_factory, manager.Code);
        var workerAttempt = NewUsername();
        var resp2 = await client2.PostAsJsonAsync("/api/register", RegisterPayload(workerAttempt, 6));
        var body2 = await resp2.Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)body2!["success"]!);
        Assert.Equal(6, await RoleOfAsync(workerAttempt));
    }

    [Fact]
    public async Task Registration_WithUnknownRole_IsRejectedEvenForAdmin()
    {
        var client = await TestUsers.LoginAsync(_factory, "admin");
        var username = NewUsername();
        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username, 99));
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Null(await RoleOfAsync(username));
    }

    [Fact]
    public async Task Registration_WithTooLongFirstName_ReturnsValidationMessage()
    {
        var client = _factory.CreateClientNoRedirect();
        var username = NewUsername();

        var resp = await client.PostAsJsonAsync("/api/register", RegisterPayload(username, firstName: new string('a', 51)));
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)body!["success"]!);
        Assert.Contains("First name must be at most 50 characters", (string?)body["message"]);
        Assert.Null(await RoleOfAsync(username));
    }

    [Fact]
    public async Task Login_UnknownUserAndWrongPassword_ReturnTheSameMessage()
    {
        var client = _factory.CreateClientNoRedirect();

        var unknown = await (await client.PostAsJsonAsync("/api/login", new { Code = "no-such-user-xyz", Password = "Password1" }))
            .Content.ReadFromJsonAsync<JsonObject>();
        var wrongPassword = await (await client.PostAsJsonAsync("/api/login", new { Code = "testuser", Password = "WrongPassword9" }))
            .Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)unknown!["success"]!);
        Assert.False((bool)wrongPassword!["success"]!);
        Assert.Equal((string?)unknown["message"], (string?)wrongPassword["message"]);
        Assert.DoesNotContain("user code", (string?)unknown["message"], StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Login_WithLegacySha256Hash_Succeeds_AndUpgradesHashToPbkdf2()
    {
        var legacyHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("Legacy1Pass")));
        var (userId, code) = await TestUsers.CreateAsync(_factory, 5, legacyHash);
        var client = _factory.CreateClientNoRedirect();

        var first = await (await client.PostAsJsonAsync("/api/login", new { Code = code, Password = "Legacy1Pass" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)first!["success"]!);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var stored = await db.AxUsers.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Password).SingleAsync();
            Assert.StartsWith("pbkdf2$", stored);
        }

        // The same password keeps working with the upgraded hash; a wrong one is still rejected.
        var second = await (await client.PostAsJsonAsync("/api/login", new { Code = code, Password = "Legacy1Pass" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)second!["success"]!);
        var wrong = await (await client.PostAsJsonAsync("/api/login", new { Code = code, Password = "Other1Pass" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.False((bool)wrong!["success"]!);
    }

    [Fact]
    public async Task Login_WithWrongPassword_DoesNotUpgradeLegacyHash()
    {
        var legacyHash = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes("Legacy1Pass")));
        var (userId, code) = await TestUsers.CreateAsync(_factory, 5, legacyHash);
        var client = _factory.CreateClientNoRedirect();

        await client.PostAsJsonAsync("/api/login", new { Code = code, Password = "Wrong1Pass" });

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stored = await db.AxUsers.AsNoTracking().Where(u => u.Id == userId).Select(u => u.Password).SingleAsync();
        Assert.Equal(legacyHash, stored);
    }

    private async Task<string> CreateResetTokenAsync(int userId, bool isGroup = false, bool isActive = true)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var user = await db.AxUsers.SingleAsync(u => u.Id == userId);
        user.IsGroup = isGroup;
        user.IsActive = isActive;
        var token = Guid.NewGuid().ToString("N");
        db.PasswordResetTokens.Add(new OnlineContract.Models.PasswordResetToken
        {
            Token = token, UserId = userId, Code = user.Code, Email = user.Email,
            CreatedDt = DateTime.Now, ExpiryDt = DateTime.Now.AddMinutes(15), IsUsed = false
        });
        await db.SaveChangesAsync();
        return token;
    }

    private static bool SetsAuthCookie(HttpResponseMessage resp) =>
        resp.Headers.TryGetValues("Set-Cookie", out var cookies) && cookies.Any(c => c.StartsWith(".OnlineContract.Auth="));

    [Fact]
    public async Task ResetPassword_ForActiveUser_ChangesPasswordAndSignsIn()
    {
        var (userId, code) = await TestUsers.CreateAsync(_factory, 5);
        var token = await CreateResetTokenAsync(userId);
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/auth/reset-password", new { token, newPassword = "Brandnew1", confirmPassword = "Brandnew1" });
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!);
        Assert.True(SetsAuthCookie(resp));
        var login = await (await client.PostAsJsonAsync("/api/login", new { Code = code, Password = "Brandnew1" })).Content.ReadFromJsonAsync<JsonObject>();
        Assert.True((bool)login!["success"]!);
    }

    [Theory]
    [InlineData(true, true)]   // team account
    [InlineData(false, false)] // deactivated account
    public async Task ResetPassword_ForTeamOrDeactivatedAccount_DoesNotSignIn(bool isGroup, bool isActive)
    {
        var (userId, _) = await TestUsers.CreateAsync(_factory, 8);
        var token = await CreateResetTokenAsync(userId, isGroup, isActive);
        var client = _factory.CreateClientNoRedirect();

        var resp = await client.PostAsJsonAsync("/api/auth/reset-password", new { token, newPassword = "Takeover9", confirmPassword = "Takeover9" });
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.False((bool)body!["success"]!);
        Assert.False(SetsAuthCookie(resp));
    }

    [Fact]
    public async Task ForgotPassword_ForTeamEmail_DoesNotIssueResetToken()
    {
        var (teamId, code) = await TestUsers.CreateAsync(_factory, 6, isGroup: true);
        using var scope = _factory.Services.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<OnlineContract.Services.IForgotPasswordService>();

        var (status, _) = await service.HandleAsync($"{code}@example.com", "10.9.8.7");

        Assert.Equal(404, status);
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        Assert.False(await db.PasswordResetTokens.AnyAsync(t => t.UserId == teamId));
    }
}
