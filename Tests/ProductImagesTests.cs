using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace OnlineContract.Tests;

public class ProductImagesWebAppFactory : WebAppFactory
{
    // A folder that does not exist yet: the app must create it instead of failing at startup.
    public string ImagesPath { get; } = Path.Combine(Path.GetTempPath(), "oc-product-images-" + Guid.NewGuid().ToString("N"));

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureAppConfiguration((_, config) =>
            config.AddInMemoryCollection(new Dictionary<string, string?> { ["ProductImages:Path"] = ImagesPath }));
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { if (Directory.Exists(ImagesPath)) Directory.Delete(ImagesPath, recursive: true); } catch { }
    }
}

/// <summary>
/// The product image folder used to be hard-coded (and the app crashed at startup when it was missing).
/// </summary>
public class ProductImagesTests : IClassFixture<ProductImagesWebAppFactory>
{
    private readonly ProductImagesWebAppFactory _factory;
    public ProductImagesTests(ProductImagesWebAppFactory factory) { _factory = factory; }

    [Fact]
    public async Task ConfiguredFolder_IsCreated_AndServedUnderProductImages()
    {
        var client = _factory.CreateClientNoRedirect();
        Assert.True(Directory.Exists(_factory.ImagesPath));

        await File.WriteAllBytesAsync(Path.Combine(_factory.ImagesPath, "served.png"), new byte[] { 1, 2, 3 });
        var resp = await client.GetAsync("/product-images/served.png");

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal(new byte[] { 1, 2, 3 }, await resp.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task UploadPhoto_SavesIntoTheConfiguredFolder()
    {
        var client = await TestUsers.LoginAsync(_factory, "admin");
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[] { 9, 8, 7 });
        file.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(file, "file", "upload-test.png");

        var resp = await client.PostAsync("/api/products/upload-photo", form);
        var body = await resp.Content.ReadFromJsonAsync<JsonObject>();

        Assert.True((bool)body!["success"]!, body.ToJsonString());
        Assert.Equal(_factory.ImagesPath, (string?)body["uploadPath"]);
        Assert.True(File.Exists(Path.Combine(_factory.ImagesPath, (string)body["fileName"]!)));
    }
}
