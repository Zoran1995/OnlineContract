using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Server-side protection of HTML pages (bug: URL rewrites and direct *.html requests bypassed the role checks)
/// and the /login redirect for already signed-in users.
/// </summary>
public class PageAccessGuardTests : IClassFixture<WebAppFactory>
{
    private readonly WebAppFactory _factory;
    public PageAccessGuardTests(WebAppFactory factory) { _factory = factory; }

    private async Task<HttpClient> ClientAs(string? user)
    {
        if (user == null) return _factory.CreateClientNoRedirect();
        var (client, cookie) = await _factory.CreateAuthenticatedClientAsync(user, "Password1");
        if (!string.IsNullOrEmpty(cookie)) client.DefaultRequestHeaders.Add("Cookie", cookie);
        return client;
    }

    /// <summary>
    /// True when the web root has the page that <paramref name="requestPath"/> names on Windows (case-insensitive names,
    /// '\' as a separator) but cannot resolve the path itself, as on Linux: static files cannot serve it, so it must end in 404.
    /// </summary>
    private bool IsUnresolvableVariantOfExistingPage(string requestPath)
    {
        var webRoot = _factory.Services.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;
        var page = "/" + requestPath.TrimStart('/', '\\').ToLowerInvariant();
        return !webRoot.GetFileInfo(requestPath).Exists && webRoot.GetFileInfo(page).Exists;
    }

    [Theory]
    [InlineData("/contracts")]
    [InlineData("/contracts.html")]
    [InlineData("/users")]
    [InlineData("/users.html")]
    [InlineData("/eventlog")]
    [InlineData("/approvalrules")]
    [InlineData("/processes")]
    [InlineData("/processlog")]
    [InlineData("/changestore")]
    [InlineData("/notes.html")]
    [InlineData("/product-details.html")]
    [InlineData("/contractshistory")]
    [InlineData("/contract-details.html")]
    [InlineData("/profile.html")]
    [InlineData("/tasks")]
    public async Task Anonymous_IsSentToLogin(string path)
    {
        var client = await ClientAs(null);
        var resp = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/login", resp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/contracts")]
    [InlineData("/contracts.html")]
    [InlineData("/CONTRACTS.HTML")]
    [InlineData("/users")]
    [InlineData("/eventlog.html")]
    [InlineData("/approvalrules")]
    [InlineData("/processes.html")]
    [InlineData("/notes.html")]
    [InlineData("/products.html")]
    public async Task Customer_CannotOpenStaffPages(string path)
    {
        var client = await ClientAs("testuser");
        var resp = await client.GetAsync(path);
        if (IsUnresolvableVariantOfExistingPage(path))
        {
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            return;
        }
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("/home", resp.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("/users")]
    [InlineData("/eventlog")]
    [InlineData("/changestore")]
    [InlineData("/processlog")]
    [InlineData("/contractshistory")]
    [InlineData("/approvalrules")]
    [InlineData("/processes")]
    public async Task Worker_CannotOpenManagerOrCustomerPages(string path)
    {
        var client = await ClientAs("worker");
        var resp = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("/home", resp.Headers.Location!.ToString());
    }

    [Theory]
    [InlineData("worker", "/contracts")]
    [InlineData("worker", "/notes.html")]
    [InlineData("admin", "/approvalrules")]
    [InlineData("admin", "/users")]
    [InlineData("admin", "/eventlog")]
    [InlineData("admin", "/processlog.html")]
    [InlineData("testuser", "/contractshistory")]
    [InlineData("testuser", "/profile.html")]
    [InlineData("testuser", "/tasks")]
    public async Task AllowedRole_GetsThePage(string user, string path)
    {
        var client = await ClientAs(user);
        var resp = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("<html", await resp.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("/home")]
    [InlineData("/about")]
    [InlineData("/collections")]
    [InlineData("/login")]
    public async Task PublicPages_StayPublic(string path)
    {
        var client = await ClientAs(null);
        var resp = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task ApiStyleRequest_ForProtectedPage_Gets401InsteadOfRedirect()
    {
        var client = await ClientAs(null);
        var req = new HttpRequestMessage(HttpMethod.Get, "/users.html");
        req.Headers.Add("X-Requested-With", "XMLHttpRequest");
        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Theory]
    [InlineData("http://localhost//users.html")]
    [InlineData("http://localhost///eventlog.html")]
    [InlineData("http://localhost//contracts.html")]
    [InlineData("http://localhost/%5Cusers.html")]
    [InlineData("http://localhost/%5C%5Cprocesslog.html")]
    public async Task PathVariants_ThatStaticFilesWouldServe_AreAlsoProtected(string url)
    {
        // Static files ignore extra leading '/' characters (and '\' on Windows), so the guard must resolve paths the same way.
        var client = await ClientAs(null);
        var resp = await client.GetAsync(new Uri(url));
        if (IsUnresolvableVariantOfExistingPage(PathString.FromUriComponent(new Uri(url)).Value!))
        {
            Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
            return;
        }
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Contains("/login", resp.Headers.Location!.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task NotesRoute_IsStaffOnly()
    {
        var customer = await ClientAs("testuser");
        var denied = await customer.GetAsync("/notes");
        Assert.Equal(HttpStatusCode.Redirect, denied.StatusCode);
        Assert.Equal("/home", denied.Headers.Location!.ToString());

        var worker = await ClientAs("worker");
        var allowed = await worker.GetAsync("/notes");
        Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
    }

    [Fact]
    public async Task Login_WithValidSession_RedirectsHome()
    {
        var client = await ClientAs("testuser");
        var resp = await client.GetAsync("/login");
        Assert.Equal(HttpStatusCode.Redirect, resp.StatusCode);
        Assert.Equal("/home", resp.Headers.Location!.ToString());
    }

    [Fact]
    public async Task Login_WithStaleOrInvalidAuthCookie_ShowsLoginPage()
    {
        // Previously any cookie named .OnlineContract.Auth (expired, or unreadable after a key change)
        // redirected /login to /home, locking the user out of the login form.
        var client = _factory.CreateClientNoRedirect();
        client.DefaultRequestHeaders.Add("Cookie", ".OnlineContract.Auth=not-a-valid-ticket");
        var resp = await client.GetAsync("/login");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("loginForm", await resp.Content.ReadAsStringAsync());
    }
}
