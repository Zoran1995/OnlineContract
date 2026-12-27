using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Infrastructure;
using OnlineContract.Services;

namespace OnlineContract.Controllers
{
    [ApiController]
    [Route("api/contracts/items")]
    public class ContractItemsWorkflowController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly IHostEnvironment _env;

        public ContractItemsWorkflowController(AppDbContext db, IHostEnvironment env)
        {
            _db = db;
            _env = env;
        }

        /// <summary>
        /// Returns whether the active item exists and who owns its parent contract.
        /// </summary>
        private async Task<(bool Found, int? ContractOwnerId)> GetItemOwnerAsync(int contractDetId, CancellationToken ct)
        {
            var row = await (from d in _db.ContractDets.AsNoTracking()
                             join c in _db.Contracts.AsNoTracking() on d.ContractId equals c.Id
                             where d.Id == contractDetId && d.IsActive && !d.IsDeleted
                             select new { c.InputUserId }).FirstOrDefaultAsync(ct);
            return row == null ? (false, null) : (true, row.InputUserId);
        }

        [HttpGet("{contractDetId:int}/state/modal-data")]
        [Authorize]
        public async Task<IActionResult> GetModalData(int contractDetId, CancellationToken ct)
        {
            try
            {
                var (found, ownerId) = await GetItemOwnerAsync(contractDetId, ct);
                if (!found) return StatusCode(StatusCodes.Status404NotFound);
                if (!UserContextHelper.CanAccessContract(HttpContext, ownerId)) return StatusCode(StatusCodes.Status403Forbidden);

                var svc = new ContractItemWorkflowService(_db);
                var dto = await svc.GetModalDataAsync(contractDetId, ct);
                return JsonResultHelper.StableJson(_env, dto);
            }
            catch (KeyNotFoundException)
            {
                return StatusCode(StatusCodes.Status404NotFound);
            }
            catch (Exception ex)
            {
                await Helpers.LoggerHelper.LogEventAsync(_db, Helpers.EventType.Error, "Contract item modal data failed", ex.ToString(), Infrastructure.UserContextHelper.GetCurrentUserId(HttpContext));
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }

        [HttpPost("{contractDetId:int}/state/set")]
        [Authorize]
        public async Task<IActionResult> SetState(int contractDetId, [FromBody] Dtos.SetStateDto bodyDto, CancellationToken ct)
        {
            // Item state decisions (accept/reject) are made by staff, like contract state changes.
            if (!UserContextHelper.IsStaff(HttpContext)) return StatusCode(StatusCodes.Status403Forbidden);
            try
            {
                if (bodyDto == null) return StatusCode(StatusCodes.Status400BadRequest);
                var claimUid = Infrastructure.UserContextHelper.GetCurrentUserId(HttpContext);
                var svc = new ContractItemWorkflowService(_db);
                var (newId, newName) = await svc.SetStateAsync(contractDetId, bodyDto.NextStateId, claimUid, ct);
                return JsonResultHelper.StableJson(_env, new { updated = true, contractDetId, newStateId = newId, newStateName = newName });
            }
            catch (InvalidOperationException)
            {
                return StatusCode(StatusCodes.Status400BadRequest);
            }
            catch (KeyNotFoundException)
            {
                return StatusCode(StatusCodes.Status404NotFound);
            }
            catch (Exception ex)
            {
                await Helpers.LoggerHelper.LogEventAsync(_db, Helpers.EventType.Error, "Contract item set state failed", ex.ToString(), Infrastructure.UserContextHelper.GetCurrentUserId(HttpContext));
                return StatusCode(StatusCodes.Status500InternalServerError);
            }
        }
    }
}
