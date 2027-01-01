using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;

namespace OnlineContract.Infrastructure
{
    /// <summary>
    /// Server-side access control for protected static HTML shells.
    /// Runs after URL rewriting and before StaticFiles. The request path is resolved with the same
    /// web-root file provider that StaticFiles uses, so variants such as "/contracts", "/contracts.html",
    /// "//contracts.html" or "/\contracts.html" all map to the same protected file.
    /// </summary>
    public static class PageAccessGuard
    {
        private static readonly int[] Staff = { 6, 7, 8 };
        private static readonly int[] ManagerOrAdmin = { 7, 8 };
        private static readonly int[] Customer = { 5 };
        // Empty array = any authenticated user.
        private static readonly int[] AnyAuthenticated = Array.Empty<int>();

        private static readonly Dictionary<string, int[]> PageRules = new(StringComparer.OrdinalIgnoreCase)
        {
            ["contracts.html"] = Staff,
            ["contract-details.html"] = AnyAuthenticated,
            ["approvalrules.html"] = ManagerOrAdmin,
            ["processes.html"] = ManagerOrAdmin,
            ["products.html"] = Staff,
            ["product-details.html"] = Staff,
            ["notes.html"] = Staff,
            ["users.html"] = ManagerOrAdmin,
            ["eventlog.html"] = ManagerOrAdmin,
            ["changestore.html"] = ManagerOrAdmin,
            ["processlog.html"] = ManagerOrAdmin,
            ["contractshistory.html"] = Customer,
            ["contractshistory-details.html"] = Customer,
            ["profile.html"] = AnyAuthenticated,
            ["tasks.html"] = AnyAuthenticated,
        };

        /// <summary>
        /// Returns null when access is allowed; otherwise the reason (401 = not signed in, 403 = wrong role).
        /// </summary>
        public static int? Evaluate(int[]? requiredRoles, bool isAuthenticated, int roleId)
        {
            if (requiredRoles == null) return null;
            if (!isAuthenticated) return StatusCodes.Status401Unauthorized;
            if (requiredRoles.Length > 0 && Array.IndexOf(requiredRoles, roleId) < 0) return StatusCodes.Status403Forbidden;
            return null;
        }

        public static IApplicationBuilder UsePageAccessGuard(this IApplicationBuilder app)
        {
            var fileProvider = app.ApplicationServices.GetRequiredService<IWebHostEnvironment>().WebRootFileProvider;

            // Protected pages keyed by their full physical path.
            var protectedFiles = new Dictionary<string, int[]>(StringComparer.OrdinalIgnoreCase);
            foreach (var (page, roles) in PageRules)
            {
                var physical = fileProvider.GetFileInfo(page).PhysicalPath;
                if (physical != null) protectedFiles[Path.GetFullPath(physical)] = roles;
            }

            return app.Use(async (ctx, next) =>
            {
                int[]? requiredRoles = null;
                var path = ctx.Request.Path.Value;
                if (!string.IsNullOrEmpty(path) && path != "/")
                {
                    var file = fileProvider.GetFileInfo(path);
                    if (file.Exists && file.PhysicalPath != null)
                        protectedFiles.TryGetValue(Path.GetFullPath(file.PhysicalPath), out requiredRoles);
                }

                var isAuthenticated = ctx.User?.Identity?.IsAuthenticated ?? false;
                var decision = Evaluate(requiredRoles, isAuthenticated, UserContextHelper.GetRoleId(ctx));
                if (decision == StatusCodes.Status401Unauthorized)
                {
                    // Lets the cookie handler decide: redirect to /login for pages, 401 for API-style requests.
                    await ctx.ChallengeAsync();
                    return;
                }
                if (decision == StatusCodes.Status403Forbidden)
                {
                    // Same behavior as the role-guarded page endpoints.
                    ctx.Response.Redirect("/home");
                    return;
                }
                await next();
            });
        }
    }
}
