using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using OnlineContract.Data;

namespace OnlineContract.Tests;

public class WebAppFactory : WebApplicationFactory<OnlineContract.Controllers.Program>
{
    private SqliteConnection? _connection;
    private readonly string _productImagesPath = Path.Combine(Path.GetTempPath(), "oc-tests-product-images-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting(Microsoft.AspNetCore.Hosting.WebHostDefaults.EnvironmentKey, "Testing");
        // appsettings.json points ProductImages:Path at a Windows folder. On Linux that is a relative folder name, which the app
        // would create in the working directory (the test output folder), where its backslashes break later MSBuild globbing.
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ProductImages:Path"] = _productImagesPath }));
        builder.ConfigureServices(services =>
        {
            // Remove existing DbContext registrations
            var existingDb = services.Where(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>) || d.ServiceType == typeof(AppDbContext)).ToList();
            foreach (var d in existingDb) services.Remove(d);

            // Initialize persistent SQLite in-memory connection
            _connection = new SqliteConnection("DataSource=:memory:;Cache=Shared");
            _connection.Open();

            services.AddDbContext<AppDbContext>(opts => opts.UseSqlite(_connection));

            // Build provider and seed test data
            var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.EnsureDeleted();
            db.Database.EnsureCreated();
            TestDataSeeder.Seed(db);
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing)
        {
            _connection?.Dispose();
            _connection = null;
            try { if (Directory.Exists(_productImagesPath)) Directory.Delete(_productImagesPath, recursive: true); } catch { }
        }
    }

    public HttpClient CreateClientNoRedirect()
    {
        return this.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
    }

    public async Task<(HttpClient client, string? authCookie)> CreateAuthenticatedClientAsync(string username, string password)
    {
        var client = CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var loginResp = await client.PostAsJsonAsync("/api/login", new { Code = username, Password = password });
        if (!loginResp.IsSuccessStatusCode)
        {
            throw new Exception("Login failed in test setup");
        }

        string? authPair = null;
        if (loginResp.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var sc in setCookies)
            {
                // Take only the name=value part before the first ';'
                var nv = (sc ?? string.Empty).Split(';')[0].Trim();
                if (nv.StartsWith(".OnlineContract.Auth="))
                {
                    authPair = nv;
                    break;
                }
            }
        }

        return (client, authPair);
    }

    /// <summary>
    /// Creates an authenticated HttpClient for a customer user.
    /// Returns the client with auth cookie already set, the auth cookie string, and the user ID.
    /// </summary>
    public async Task<(HttpClient client, string? authCookie, int userId)> CreateCustomerClientAsync()
    {
        var (client, authCookie) = await CreateAuthenticatedClientAsync("testuser", "Password1");
        // Set the cookie on the client for subsequent requests
        if (!string.IsNullOrEmpty(authCookie))
        {
            client.DefaultRequestHeaders.Add("Cookie", authCookie);
        }
        // testuser has ID 123 from TestDataSeeder
        return (client, authCookie, 123);
    }
}
