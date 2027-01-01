using System.Net.Http.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OnlineContract.Data;
using Xunit;

namespace OnlineContract.Tests.SqlServer;

/// <summary>
/// A [Fact] that runs only when the SQL Server used by the integration tests is reachable
/// (default: localhost with Windows authentication; override with ONLINECONTRACT_TEST_SQLSERVER).
/// With ONLINECONTRACT_REQUIRE_SQLSERVER=true (CI) it is never skipped: the tests fail when SQL Server is unavailable.
/// </summary>
public sealed class SqlServerFactAttribute : FactAttribute
{
    public SqlServerFactAttribute()
    {
        if (!SqlServerTestDatabase.IsRequired && !SqlServerTestDatabase.IsAvailable) Skip = SqlServerTestDatabase.UnavailableReason;
    }
}

/// <summary>A [Theory] with the same rule as <see cref="SqlServerFactAttribute"/>.</summary>
public sealed class SqlServerTheoryAttribute : TheoryAttribute
{
    public SqlServerTheoryAttribute()
    {
        if (!SqlServerTestDatabase.IsRequired && !SqlServerTestDatabase.IsAvailable) Skip = SqlServerTestDatabase.UnavailableReason;
    }
}

/// <summary>
/// Creates a throw-away database from Database/schema.sql and Database/seed.sql and drops it afterwards.
/// The scripts run on a session with QUOTED_IDENTIFIER OFF, like sqlcmd without -I.
/// </summary>
public sealed class SqlServerTestDatabase : IAsyncLifetime
{
    private const string RequireVariable = "ONLINECONTRACT_REQUIRE_SQLSERVER";

    private static readonly Lazy<string?> ConnectionError = new(CheckAvailability);
    private static readonly Regex GoSeparator = new(@"^\s*GO\s*(?:--.*)?$", RegexOptions.Multiline | RegexOptions.IgnoreCase);

    public static bool IsAvailable => ConnectionError.Value == null;
    public static string UnavailableReason =>
        IsAvailable ? string.Empty : "SQL Server for integration tests is not available: " + ConnectionError.Value;

    /// <summary>
    /// True when ONLINECONTRACT_REQUIRE_SQLSERVER has any value except "false" or "0",
    /// so a mistyped value cannot bring back silent skipping.
    /// </summary>
    public static bool IsRequired
    {
        get
        {
            var value = Environment.GetEnvironmentVariable(RequireVariable)?.Trim();
            return !string.IsNullOrEmpty(value) && value != "0" && !value.Equals("false", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("ONLINECONTRACT_TEST_SQLSERVER")
        ?? "Server=localhost;Trusted_Connection=True;TrustServerCertificate=True;Connect Timeout=5";

    public string DatabaseName { get; } = "OnlineContract_IT_" + Guid.NewGuid().ToString("N");

    public string ConnectionString => new SqlConnectionStringBuilder(ServerConnectionString)
    {
        InitialCatalog = DatabaseName,
        ConnectTimeout = 30
    }.ConnectionString;

    private static string? CheckAvailability()
    {
        try
        {
            using var connection = new SqlConnection(ServerConnectionString);
            connection.Open();
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    public async Task InitializeAsync()
    {
        if (!IsAvailable)
        {
            // Required tests are not skipped, so a failing class fixture fails each of them with this reason.
            if (IsRequired) throw new InvalidOperationException(RequiredButUnavailableMessage());
            return;
        }
        await RunScriptFileAsync("schema.sql");
        await RunScriptFileAsync("seed.sql");
    }

    private static string RequiredButUnavailableMessage()
    {
        string server;
        try { server = new SqlConnectionStringBuilder(ServerConnectionString).DataSource; }
        catch (ArgumentException) { server = "(invalid connection string)"; }
        return $"SQL Server is unavailable at '{server}': {ConnectionError.Value} " +
               $"The SQL Server integration tests are required ({RequireVariable}={Environment.GetEnvironmentVariable(RequireVariable)}), " +
               "so they fail instead of being skipped. Check the ONLINECONTRACT_TEST_SQLSERVER connection string.";
    }

    public async Task DisposeAsync()
    {
        if (!IsAvailable) return;
        SqlConnection.ClearAllPools();
        await using var connection = new SqlConnection(ServerConnectionString);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $@"
            IF DB_ID(N'{DatabaseName}') IS NOT NULL
            BEGIN
                ALTER DATABASE [{DatabaseName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE;
                DROP DATABASE [{DatabaseName}];
            END";
        await command.ExecuteNonQueryAsync();
    }

    public static string ReadScript(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "Database", fileName)))
            dir = dir.Parent;
        if (dir == null) throw new FileNotFoundException($"Database/{fileName} was not found above {AppContext.BaseDirectory}.");
        return File.ReadAllText(Path.Combine(dir.FullName, "Database", fileName));
    }

    public static IEnumerable<string> SplitBatches(string script) =>
        GoSeparator.Split(script).Where(b => !string.IsNullOrWhiteSpace(b));

    /// <summary>Runs a script file against the test database, starting like sqlcmd: QUOTED_IDENTIFIER OFF.</summary>
    public async Task RunScriptFileAsync(string fileName)
    {
        var script = ReadScript(fileName)
            .Replace("[OnlineContract]", $"[{DatabaseName}]")
            .Replace("N'OnlineContract'", $"N'{DatabaseName}'");
        await using var connection = new SqlConnection(ServerConnectionString);
        await connection.OpenAsync();
        await ExecuteOnAsync(connection, "SET QUOTED_IDENTIFIER OFF;");
        foreach (var batch in SplitBatches(script))
            await ExecuteOnAsync(connection, batch);
    }

    /// <summary>Runs one batch in the test database with the given QUOTED_IDENTIFIER setting.</summary>
    public async Task ExecuteBatchAsync(string sql, bool quotedIdentifier = true)
    {
        await using var connection = await OpenAsync();
        await ExecuteOnAsync(connection, quotedIdentifier ? "SET QUOTED_IDENTIFIER ON;" : "SET QUOTED_IDENTIFIER OFF;");
        await ExecuteOnAsync(connection, sql);
    }

    public async Task<SqlConnection> OpenAsync()
    {
        var connection = new SqlConnection(ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    public async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        var result = await command.ExecuteScalarAsync();
        if (result == null || result == DBNull.Value) return default;
        return (T)Convert.ChangeType(result, Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T));
    }

    public async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = await OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        return await command.ExecuteNonQueryAsync();
    }

    private static async Task ExecuteOnAsync(SqlConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.CommandTimeout = 120;
        await command.ExecuteNonQueryAsync();
    }

    public AppDbContext CreateDbContext() =>
        new(new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(ConnectionString).Options);

    /// <summary>Adds an active user with the test password; returns its id and its unique code.</summary>
    public async Task<(int Id, string Code)> CreateUserAsync(int roleId, string firstName = "Test", string lastName = "User", string codePrefix = "it")
    {
        var code = codePrefix + Guid.NewGuid().ToString("N")[..12];
        var id = await ScalarAsync<int>(@"
            INSERT dbo.ax_user (first_name, last_name, code, password, is_active, is_deleted, email, stamp, phone_number,
                                is_group, owner_id, created_dt, password_dt, city, street_address, postal_code, role_id,
                                input_user_id, is_temp_password)
            OUTPUT INSERTED.ax_user_id
            VALUES (@first, @last, @code, @password, 1, 0, @email, 0, N'+381611111111',
                    0, 0, GETDATE(), GETDATE(), N'Belgrade', N'Test street 1', N'11000', @role, 0, 0);",
            ("@first", firstName), ("@last", lastName), ("@code", code), ("@password", TestPasswordHash.Value),
            ("@email", code + "@example.com"), ("@role", roleId));
        return (id, code);
    }

    // Hashing is deliberately slow; one hash (with its salt) serves every test user
    private static readonly Lazy<string> TestPasswordHash = new(() => OnlineContract.Helpers.PasswordHelper.HashPassword(TestUsers.Password));

    /// <summary>Signs in through /api/login and returns a client that sends the auth cookie.</summary>
    public static async Task<HttpClient> LoginAsync(WebApplicationFactory<OnlineContract.Controllers.Program> factory, string code)
    {
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });
        var login = await client.PostAsJsonAsync("/api/login", new { Code = code, Password = TestUsers.Password });
        login.EnsureSuccessStatusCode();
        var cookie = login.Headers.GetValues("Set-Cookie")
            .Select(c => c.Split(';')[0].Trim())
            .First(c => c.StartsWith(".OnlineContract.Auth=", StringComparison.Ordinal));
        client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }
}

/// <summary>
/// Hosts the application against the SQL Server test database ("Testing" environment: no hosted schedulers).
/// </summary>
public sealed class SqlServerWebAppFactory : WebApplicationFactory<OnlineContract.Controllers.Program>
{
    private readonly string _connectionString;
    private readonly Action<string>? _commandLog;
    private readonly string _productImagesPath = Path.Combine(Path.GetTempPath(), "oc-tests-product-images-" + Guid.NewGuid().ToString("N"));

    /// <param name="commandLog">Receives the SQL commands that EF Core executes (parameter values are not logged).</param>
    public SqlServerWebAppFactory(string connectionString, Action<string>? commandLog = null)
    {
        _connectionString = connectionString;
        _commandLog = commandLog;
    }

    protected override void ConfigureWebHost(Microsoft.AspNetCore.Hosting.IWebHostBuilder builder)
    {
        builder.UseSetting(Microsoft.AspNetCore.Hosting.WebHostDefaults.EnvironmentKey, "Testing");
        // Same reason as in WebAppFactory: keep the product image folder out of the working directory.
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ProductImages:Path"] = _productImagesPath }));
        builder.ConfigureServices(services =>
        {
            // Program registers SQLite for "Testing"; replace every piece of that registration
            // (EF Core 9 also keeps the configuration callback in IDbContextOptionsConfiguration<AppDbContext>).
            var existing = services.Where(d =>
                d.ServiceType == typeof(DbContextOptions<AppDbContext>) ||
                d.ServiceType == typeof(AppDbContext) ||
                (d.ServiceType.IsGenericType &&
                 d.ServiceType.GetGenericTypeDefinition().Name.StartsWith("IDbContextOptionsConfiguration", StringComparison.Ordinal) &&
                 d.ServiceType.GenericTypeArguments[0] == typeof(AppDbContext))).ToList();
            foreach (var descriptor in existing) services.Remove(descriptor);
            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseSqlServer(_connectionString);
                if (_commandLog != null)
                    options.LogTo(_commandLog, new[] { DbLoggerCategory.Database.Command.Name }, LogLevel.Information);
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { if (Directory.Exists(_productImagesPath)) Directory.Delete(_productImagesPath, recursive: true); } catch { }
    }
}
