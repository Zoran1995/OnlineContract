using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.EntityFrameworkCore;
using OnlineContract.Data;
using OnlineContract.Dtos;
using OnlineContract.Infrastructure;
using OnlineContract.Helpers;
using OnlineContract.Services;

namespace OnlineContract.Controllers
{
    [ApiController]
    [Route("api/payments")]
    public class PaymentsController : ControllerBase
    {
        private readonly AppDbContext _db;
        private readonly IHostEnvironment _env;
        private readonly IConfiguration _cfg;
        private readonly IWspayClient _wspClient;
        private readonly IPaymentService _paymentSvc;
        private readonly IRefundService _refundSvc;

        internal const int WebhookMaxClockSkewSeconds = 300;

        public PaymentsController(AppDbContext db, IHostEnvironment env, IConfiguration cfg, IWspayClient wspClient, IPaymentService paymentSvc, IRefundService refundSvc)
        {
            _db = db; _env = env; _cfg = cfg; _wspClient = wspClient; _paymentSvc = paymentSvc; _refundSvc = refundSvc;
        }

        /// <summary>
        /// Legacy generic payment webhook. Because it marks a contract as paid, the caller must sign
        /// "contractId|status|timestamp" with HMAC-SHA256 using Payments:WSPay:WebhookSecret, and the
        /// Unix timestamp must be within <see cref="WebhookMaxClockSkewSeconds"/> of server time (replay protection).
        /// </summary>
        [HttpPost("webhook")]
        public async Task<IActionResult> Webhook()
        {
            try
            {
                var payload = await Request.ReadFromJsonAsync<Dictionary<string, object?>>();
                if (payload == null) return StatusCode(StatusCodes.Status400BadRequest);
                string Field(string key) => payload.TryGetValue(key, out var v) ? (v?.ToString() ?? "").Trim() : "";

                var secret = _cfg["Payments:WSPay:WebhookSecret"] ?? string.Empty;
                if (string.IsNullOrEmpty(secret))
                {
                    await LoggerHelper.LogEventAsync(_db, EventType.Warning, "Payment webhook rejected - webhook secret is not configured", string.Empty, 2);
                    return StatusCode(StatusCodes.Status503ServiceUnavailable);
                }

                var cidRaw = Field("contractId");
                var statusRaw = Field("status");
                var tsRaw = Field("timestamp");
                var canonical = $"{cidRaw}|{statusRaw}|{tsRaw}";
                var freshTimestamp = long.TryParse(tsRaw, out var ts)
                    && Math.Abs(DateTimeOffset.UtcNow.ToUnixTimeSeconds() - ts) <= WebhookMaxClockSkewSeconds;
                if (!freshTimestamp || !WspayClient.VerifyHmacSignature(Field("signature"), canonical, secret))
                {
                    await LoggerHelper.LogEventAsync(_db, EventType.Warning, "Payment webhook rejected - invalid signature or timestamp", $"ContractId={cidRaw}", 2);
                    return StatusCode(StatusCodes.Status401Unauthorized);
                }

                var status = statusRaw.ToLowerInvariant();
                if (status != "success") return Ok(new { ignored = true });
                if (!int.TryParse(cidRaw, out var contractId) || contractId <= 0) return StatusCode(StatusCodes.Status400BadRequest);

                var contract = await _db.Contracts.FirstOrDefaultAsync(c => c.Id == contractId && !c.IsDeleted);
                if (contract == null) return StatusCode(StatusCodes.Status404NotFound);
                if (contract.AmtMatched < contract.Amount)
                {
                    contract.AmtMatched = contract.Amount;
                    contract.LastUpdatedDt = DateTime.Now;
                    contract.Stamp = contract.Stamp + 1;
                    await _db.SaveChangesAsync();
                    await LoggerHelper.LogEventAsync(_db, EventType.Information, "Payment matched", $"ContractId={contractId}; AmtMatched={contract.AmtMatched}", 2);
                }
                return Ok(new { success = true });
            }
            catch (Exception ex)
            {
                await LoggerHelper.LogEventAsync(_db, EventType.Error, "Payment webhook failed", ex.ToString(), 2);
                return StatusCode(500);
            }
        }

        [HttpGet("status")]
        public async Task<IActionResult> Status([FromQuery] string? reference)
        {
            if (string.IsNullOrWhiteSpace(reference)) return JsonResultHelper.StableJson(_env, new { status = "Unknown" });
            var p = await _db.Payments.AsNoTracking().FirstOrDefaultAsync(x => x.ExternalOrderId == reference);
            if (p == null) return JsonResultHelper.StableJson(_env, new { status = "Unknown" });
            return JsonResultHelper.StableJson(_env, new { status = p.Status, contractId = p.ContractId });
        }

        /// <summary>
        /// Get the successful payment for a contract (used for refunds).
        /// </summary>
        [HttpGet("by-contract/{contractId}")]
        public async Task<IActionResult> GetByContract(int contractId)
        {
            var userId = UserContextHelper.TryGetUserId(HttpContext);
            if (!userId.HasValue)
                return StatusCode(StatusCodes.Status401Unauthorized, new { success = false, message = "Unauthorized" });

            var roleId = UserContextHelper.GetRoleId(HttpContext);
            if (roleId < 6 || roleId > 8)
                return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "Only workers, managers, and admins can view payment details" });

            var payment = await _db.Payments.AsNoTracking()
                .Where(p => p.ContractId == contractId && (p.Status == "Succeeded" || p.Status == "Completed" || p.Status == "Success"))
                .OrderByDescending(p => p.PaymentId)
                .FirstOrDefaultAsync();

            if (payment == null)
                return JsonResultHelper.StableJson(_env, new { success = false, message = "No successful payment found for this contract" });

            return JsonResultHelper.StableJson(_env, new
            {
                success = true,
                paymentId = payment.PaymentId,
                amount = payment.AmountGross
            });
        }

        [HttpPost("wspay/callback")]
        public async Task<IActionResult> WspayCallback()
        {
            try
            {
                IDictionary<string, string> fields;
                if (Request.HasJsonContentType())
                {
                    var payload = await Request.ReadFromJsonAsync<Dictionary<string, object?>>();
                    if (payload == null) return StatusCode(StatusCodes.Status400BadRequest);
                    fields = payload.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    var form = await Request.ReadFormAsync();
                    fields = form.ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
                }

                var paymentsEnabled = string.Equals(_cfg["Payments:Enabled"], "true", StringComparison.OrdinalIgnoreCase);
                var wspEnv = _cfg["Payments:WSPay:Environment"] ?? "Sandbox";
                var sig = fields.TryGetValue("signature", out var sv) ? sv : string.Empty;
                var secret = _cfg["Payments:WSPay:WebhookSecret"] ?? string.Empty;
                var fieldsNullable = fields.ToDictionary(kv => kv.Key, kv => (string?)kv.Value, StringComparer.OrdinalIgnoreCase);
                var canonical = _wspClient.BuildCanonicalStringForWebhook(fieldsNullable);

                if (!_env.IsEnvironment("Testing") && paymentsEnabled && !string.Equals(wspEnv, "Testing", StringComparison.OrdinalIgnoreCase))
                {
                    if (string.IsNullOrEmpty(sig) || string.IsNullOrEmpty(secret) || !_wspClient.VerifyWebhookSignature(sig, canonical, secret))
                        return StatusCode(StatusCodes.Status400BadRequest);
                }
                else
                {
                    if (!string.IsNullOrEmpty(sig) && !string.IsNullOrEmpty(secret))
                    {
                        var okSig = _wspClient.VerifyWebhookSignature(sig, canonical, secret);
                        if (!okSig) return StatusCode(StatusCodes.Status400BadRequest);
                    }
                }

                var result = await _paymentSvc.HandleCallbackAsync(fields);
                if (result.Success)
                {
                    if (result.Idempotent)
                        return JsonResultHelper.StableJson(_env, new { success = true, idempotent = true });
                    return JsonResultHelper.StableJson(_env, new { success = true });
                }
                else
                {
                    await LoggerHelper.LogEventAsync(_db, EventType.Warning, "WSPay payment failed", fields.TryGetValue("external_order_id", out var eo) ? $"ExternalOrderId={eo}" : string.Empty, 2);
                    return JsonResultHelper.StableJson(_env, new { success = false, message = result.Message ?? "Payment failed. Please try again." });
                }
            }
            catch (Exception ex)
            {
                await LoggerHelper.LogEventAsync(_db, EventType.Error, "WSPay callback failed", ex.ToString(), 2);
                return StatusCode(500);
            }
        }

        [HttpPost("wspay/mock-callback")]
        public async Task<IActionResult> WspayMockCallback()
        {
            try
            {
                var env = _cfg["Payments:WSPay:Environment"] ?? (_env.IsProduction() ? "Production" : "Testing");
                if (string.Equals(env, "Production", StringComparison.OrdinalIgnoreCase))
                    return StatusCode(StatusCodes.Status403Forbidden);

                IDictionary<string, string> fields;
                if (Request.HasJsonContentType())
                {
                    var payload = await Request.ReadFromJsonAsync<Dictionary<string, object?>>();
                    if (payload == null) return StatusCode(StatusCodes.Status400BadRequest);
                    fields = payload.ToDictionary(kv => kv.Key, kv => kv.Value?.ToString() ?? string.Empty, StringComparer.OrdinalIgnoreCase);
                }
                else
                {
                    var form = await Request.ReadFormAsync();
                    fields = form.ToDictionary(kv => kv.Key, kv => kv.Value.ToString(), StringComparer.OrdinalIgnoreCase);
                }

                var statusRaw = fields.TryGetValue("status", out var st) ? (st ?? "").Trim().ToLowerInvariant() : string.Empty;
                if (statusRaw == "succeeded") fields["status"] = "success";
                else if (statusRaw == "failed" || statusRaw == "failure") fields["status"] = "failure";
                else if (statusRaw == "canceled" || statusRaw == "cancelled") fields["status"] = "failure";

                if (fields.TryGetValue("reference", out var refId) && !string.IsNullOrWhiteSpace(refId))
                    fields["external_order_id"] = refId;

                var result = await _paymentSvc.HandleCallbackAsync(fields);
                if (result.Success)
                    return JsonResultHelper.StableJson(_env, new { success = true });
                return JsonResultHelper.StableJson(_env, new { success = false, message = result.Message ?? "Payment failed. Please try again." });
            }
            catch (Exception ex)
            {
                await LoggerHelper.LogEventAsync(_db, EventType.Error, "Mock WSPay callback failed", ex.ToString(), 2);
                return StatusCode(500);
            }
        }

        /// <summary>
        /// Process a refund for a payment. Workers may require approval based on configured rules.
        /// </summary>
        /// <param name="id">Payment ID</param>
        /// <param name="request">Refund request with amount or percentage</param>
        [HttpPost("{id}/refund")]
        public async Task<IActionResult> Refund(int id, [FromBody] RefundRequestDto request, CancellationToken ct)
        {
            try
            {
                var userId = UserContextHelper.TryGetUserId(HttpContext);
                if (!userId.HasValue)
                    return StatusCode(StatusCodes.Status401Unauthorized, new { success = false, message = "Unauthorized" });

                var roleId = UserContextHelper.GetRoleId(HttpContext);
                
                // roleId 6 = Employee/Worker, 7 = Manager, 8 = Admin
                if (roleId < 6 || roleId > 8)
                {
                    return StatusCode(StatusCodes.Status403Forbidden, new { success = false, message = "Only workers, managers, and admins can process refunds" });
                }

                // Pass the user role for logging purposes - approval rules apply to all users based on thresholds
                var userRole = roleId == 6 ? "worker" : (roleId == 7 ? "manager" : "admin");

                var result = await _refundSvc.ProcessRefundAsync(id, request, userId.Value, userRole, ct);

                if (result.Success)
                {
                    return JsonResultHelper.StableJson(_env, result);
                }
                else
                {
                    return StatusCode(StatusCodes.Status400BadRequest, result);
                }
            }
            catch (Exception ex)
            {
                await LoggerHelper.LogEventAsync(_db, EventType.Error, "Refund processing failed", $"PaymentId={id}; Error={ex}", 2);
                return StatusCode(500, new { success = false, message = "An error occurred while processing the refund" });
            }
        }
    }
}