using System;
using System.Linq;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace OnlineContract.Infrastructure
{
    public static class UserContextHelper
    {
        public static int GetCurrentUserId(HttpContext http)
        {
            var claim = http.User?.FindFirst(ClaimTypes.NameIdentifier)
                ?? http.User?.FindFirst("userId")
                ?? http.User?.FindFirst("sub");
            if (claim == null) return 0;
            return int.TryParse(claim.Value, out var id) ? id : 0;
        }

        public static int? TryGetUserId(HttpContext http)
        {
            var claim = http.User?.FindFirst("sub")
                ?? http.User?.FindFirst("userId")
                ?? http.User?.FindFirst(ClaimTypes.NameIdentifier);
            if (claim == null) return null;
            return int.TryParse(claim.Value, out var id) ? id : (int?)null;
        }

        public static bool IsCustomer(HttpContext http)
        {
            try
            {
                var rc = http.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                return int.TryParse(rc, out var roleId) && roleId == 5;
            }
            catch { return false; }
        }

        public static bool CanManageProducts(HttpContext http)
        {
            try
            {
                var rc = http.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                return int.TryParse(rc, out var roleId) && (roleId == 6 || roleId == 7 || roleId == 8);
            }
            catch { return false; }
        }

        /// <summary>
        /// Returns true for staff users: Worker (6), Manager (7) or Administrator (8).
        /// </summary>
        public static bool IsStaff(HttpContext http) => CanManageProducts(http);

        /// <summary>
        /// Staff can access any contract; everyone else only contracts they own.
        /// </summary>
        public static bool CanAccessContract(HttpContext http, int? contractOwnerId)
        {
            if (IsStaff(http)) return true;
            var uid = GetCurrentUserId(http);
            return uid > 0 && (contractOwnerId ?? 0) == uid;
        }

        /// <summary>
        /// Returns true if the user is an Administrator (roleId = 8).
        /// </summary>
        public static bool IsAdministrator(HttpContext http)
        {
            try
            {
                var rc = http.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                return int.TryParse(rc, out var roleId) && roleId == 8;
            }
            catch { return false; }
        }

        /// <summary>
        /// Returns true if the user is a Manager (roleId = 7) or Administrator (roleId = 8).
        /// </summary>
        public static bool IsManagerOrAdmin(HttpContext http)
        {
            try
            {
                var rc = http.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                return int.TryParse(rc, out var roleId) && (roleId == 7 || roleId == 8);
            }
            catch { return false; }
        }

        /// <summary>
        /// Gets the role ID from the current user's claims.
        /// </summary>
        public static int GetRoleId(HttpContext http)
        {
            try
            {
                var rc = http.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                return int.TryParse(rc, out var roleId) ? roleId : 0;
            }
            catch { return 0; }
        }

        /// <summary>
        /// Gets comprehensive user context information.
        /// </summary>
        public static UserContext GetUserContext(HttpContext http)
        {
            var userId = GetCurrentUserId(http);
            var roleId = GetRoleId(http);
            return new UserContext(userId, roleId);
        }
    }

    /// <summary>
    /// Represents the current user's context.
    /// </summary>
    public record UserContext(int UserId, int RoleId)
    {
        public bool IsCustomer => RoleId == 5;
        public bool IsEmployee => RoleId == 6;
        public bool IsManager => RoleId == 7;
        public bool IsAdministrator => RoleId == 8;
        public bool IsManagerOrAdmin => RoleId == 7 || RoleId == 8;
        public bool CanManageProducts => RoleId >= 6 && RoleId <= 8;
        public bool IsLoggedIn => UserId > 0;
    }
}