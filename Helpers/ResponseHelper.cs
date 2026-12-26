using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Hosting;
using OnlineContract.Infrastructure;

namespace OnlineContract.Helpers
{
    /// <summary>
    /// Helper for generating standardized API responses.
    /// </summary>
    public static class ResponseHelper
    {
        /// <summary>
        /// Standard date format used across the application.
        /// </summary>
        public const string DateTimeFormat = "yyyy-MM-dd HH:mm:ss";
        public const string DateOnlyFormat = "yyyy-MM-dd";

        /// <summary>
        /// Formats a nullable DateTime to the standard format.
        /// </summary>
        public static string FormatDateTime(DateTime? dt) => dt?.ToString(DateTimeFormat) ?? "";

        /// <summary>
        /// Formats a DateTime to the standard format.
        /// </summary>
        public static string FormatDateTime(DateTime dt) => dt.ToString(DateTimeFormat);

        /// <summary>
        /// Generates a conflict response for stamp mismatch (optimistic concurrency).
        /// </summary>
        public static IActionResult StampConflict(IHostEnvironment env, string entityName)
        {
            var message = $"Your changes to {entityName} cannot be saved because another user has changed it. Please reload and try again.";
            return JsonResultHelper.StableJson(env, new { success = false, message }, StatusCodes.Status409Conflict);
        }

        /// <summary>
        /// Generates a not found response.
        /// </summary>
        public static IActionResult NotFound(IHostEnvironment env, string entityName)
        {
            return JsonResultHelper.StableJson(env, new { success = false, message = $"{entityName} not found." }, StatusCodes.Status404NotFound);
        }

        /// <summary>
        /// Generates an empty list response (used when fetch fails).
        /// </summary>
        public static IActionResult EmptyList(IHostEnvironment env)
        {
            return JsonResultHelper.StableJson(env, new { items = Array.Empty<object>(), totalPages = 0, totalCount = 0 });
        }

        /// <summary>
        /// Generates a success response with message.
        /// </summary>
        public static IActionResult Success(IHostEnvironment env, string message, object? data = null)
        {
            if (data != null)
            {
                return JsonResultHelper.StableJson(env, new { success = true, message, data });
            }
            return JsonResultHelper.StableJson(env, new { success = true, message });
        }

        /// <summary>
        /// Generates an error response.
        /// </summary>
        public static IActionResult Error(IHostEnvironment env, string message, int statusCode = StatusCodes.Status400BadRequest)
        {
            return JsonResultHelper.StableJson(env, new { success = false, message }, statusCode);
        }

        /// <summary>
        /// Generates an access denied response.
        /// </summary>
        public static IActionResult AccessDenied(IHostEnvironment env)
        {
            return JsonResultHelper.StableJson(env, new { success = false, message = "Access denied." }, StatusCodes.Status403Forbidden);
        }
    }
}
