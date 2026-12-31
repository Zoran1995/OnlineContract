using Microsoft.Extensions.Configuration;

namespace OnlineContract.Infrastructure
{
    /// <summary>
    /// Location of uploaded product images (served under /product-images).
    /// </summary>
    public static class ProductImagesOptions
    {
        public const string ConfigKey = "ProductImages:Path";
        public const string DefaultPath = @"C:\Projects\Build\InstallDocs";

        public static string ResolvePath(IConfiguration configuration)
        {
            var configured = configuration[ConfigKey];
            return string.IsNullOrWhiteSpace(configured) ? DefaultPath : configured.Trim();
        }
    }
}
