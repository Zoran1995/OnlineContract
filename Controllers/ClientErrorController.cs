using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using OnlineContract.Data;
using OnlineContract.Dtos;
using OnlineContract.Helpers;
using OnlineContract.Infrastructure;

namespace OnlineContract.Controllers
{
    /// <summary>
    /// Receives errors reported by the browser scripts (shared.js, eventlog.js, ...) and writes them to the event log.
    /// </summary>
    [ApiController]
    [Route("api/log-client-error")]
    public class ClientErrorController : ControllerBase
    {
        internal const int MaxDescriptionLength = 1000;
        internal const int MaxStackTraceLength = 8000;
        internal const int MaxRequestsPerMinutePerIp = 30;

        private readonly AppDbContext _db;
        private readonly IMemoryCache _cache;

        public ClientErrorController(AppDbContext db, IMemoryCache cache)
        {
            _db = db;
            _cache = cache;
        }

        [HttpPost]
        [AllowAnonymous]
        public async Task<IActionResult> Log([FromBody] ClientErrorDto? dto)
        {
            if (dto == null || string.IsNullOrWhiteSpace(dto.Description))
                return BadRequest(new { success = false, message = "Description is required." });

            // The endpoint is public, so limit how fast a single client can write to the event log.
            var ip = HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var key = $"client-error:{ip}";
            var count = _cache.TryGetValue(key, out int current) ? current : 0;
            if (count >= MaxRequestsPerMinutePerIp)
                return StatusCode(StatusCodes.Status429TooManyRequests);
            _cache.Set(key, count + 1, TimeSpan.FromMinutes(1));

            var type = dto.EventTypeOverride?.ToLowerInvariant() switch
            {
                "warning" => EventType.Warning,
                "information" => EventType.Information,
                _ => EventType.Error
            };

            // Never trust the user id sent by the browser: use the signed-in user, or the system user for visitors.
            var uid = UserContextHelper.GetCurrentUserId(HttpContext);
            var userId = uid > 0 ? uid : 2;

            await LoggerHelper.LogEventAsync(_db, type, Truncate(dto.Description.Trim(), MaxDescriptionLength), Truncate(dto.StackTrace, MaxStackTraceLength), userId);
            return Ok(new { success = true });
        }

        private static string Truncate(string? value, int max)
        {
            var s = value ?? string.Empty;
            return s.Length <= max ? s : s.Substring(0, max);
        }
    }
}
