using Microsoft.Extensions.DependencyInjection;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Models;

namespace OnlineContract.Tests;

/// <summary>
/// Creates isolated users for tests (the SQLite test database is shared between test classes).
/// </summary>
internal static class TestUsers
{
    public const string Password = "Password1";

    public static async Task<(int Id, string Code)> CreateAsync(WebAppFactory factory, int roleId, string? passwordHash = null, bool isGroup = false)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var code = $"t{roleId}{Guid.NewGuid():N}".Substring(0, 24);
        var user = new AxUser
        {
            Code = code,
            Email = $"{code}@example.com",
            Phone = "+381611111111",
            City = "Belgrade",
            StreetAddress = "Test street 1",
            PostalCode = "11000",
            RoleId = roleId,
            IsActive = true,
            IsDeleted = false,
            IsGroup = isGroup,
            Password = passwordHash ?? PasswordHelper.HashPassword(Password),
            FirstName = "Test",
            LastName = "User",
            OwnerId = 124,
            CreatedDt = DateTime.Now,
            PasswordDt = DateTime.Now,
            Stamp = 0
        };
        db.AxUsers.Add(user);
        await db.SaveChangesAsync();
        return (user.Id, code);
    }

    public static async Task<HttpClient> LoginAsync(WebAppFactory factory, string code, string password = Password)
    {
        var (client, authCookie) = await factory.CreateAuthenticatedClientAsync(code, password);
        if (!string.IsNullOrEmpty(authCookie)) client.DefaultRequestHeaders.Add("Cookie", authCookie);
        return client;
    }

    public static async Task<HttpClient> CreateAndLoginAsync(WebAppFactory factory, int roleId)
    {
        var (_, code) = await CreateAsync(factory, roleId);
        return await LoginAsync(factory, code);
    }
}
