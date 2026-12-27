using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;
using OnlineContract.Data;
using OnlineContract.Helpers;
using OnlineContract.Infrastructure;

namespace OnlineContract.Controllers
{
    [ApiController]
    [Route("api/groups")]
    public class GroupsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly IHostEnvironment _env;
        public GroupsController(AppDbContext db, IHostEnvironment env) { _db = db; _env = env; }

        [HttpGet]
        public async Task<IActionResult> List([FromQuery] string? q, [FromQuery] int page, [FromQuery] int pageSize)
        {
            try
            {
                var rc = HttpContext.User?.Claims.FirstOrDefault(c => c.Type == ClaimTypes.Role || c.Type.EndsWith("/role", StringComparison.OrdinalIgnoreCase))?.Value;
                if (!int.TryParse(rc, out var roleId) || (roleId != 7 && roleId != 8))
                {
                    return StatusCode(StatusCodes.Status403Forbidden);
                }
            }
            catch
            {
                return StatusCode(StatusCodes.Status403Forbidden);
            }

            try
            {
                // users.js loads every group in one request (pageSize=1000), so the cap stays at 1000.
                (page, pageSize) = PaginationHelper.Normalize(page, pageSize, maxPageSize: 1000);
                var query = _db.AxUsers.Where(x => x.IsGroup && !x.IsDeleted && x.IsActive);
                if (!string.IsNullOrWhiteSpace(q))
                {
                    var s = q.Trim().ToLower();
                    query = query.Where(x =>
                        (x.Code ?? "").ToLower().Contains(s) ||
                        (x.FirstName ?? "").ToLower().Contains(s) ||
                        (x.LastName ?? "").ToLower().Contains(s));
                }

                var totalCount = await query.CountAsync();
                var items = await query.OrderBy(x => x.Id)
                    .Skip(PaginationHelper.CalculateSkip(page, pageSize))
                    .Take(pageSize)
                    .Select(x => new { id = x.Id, code = x.Code, fullName = ((x.FirstName ?? "") + " " + (x.LastName ?? "")).Trim() })
                    .ToListAsync();

                return JsonResultHelper.StableJson(_env, new { items, totalCount, totalPages = PaginationHelper.CalculateTotalPages(totalCount, pageSize) });
            }
            catch (Exception ex)
            {
                await LoggerHelper.LogEventAsync(_db, OnlineContract.Helpers.EventType.Error, "Groups fetch failed", ex.ToString(), 2);
                return JsonResultHelper.StableJson(_env, new { items = Array.Empty<object>(), totalCount = 0, totalPages = 0 });
            }
        }
    }
}