using Microsoft.Extensions.Configuration;

namespace OnlineContract.Services
{
    public class StubWspayClient : IWspayClient
    {
        private readonly IConfiguration _cfg;
        public StubWspayClient(IConfiguration cfg) { _cfg = cfg; }

        public Task<(bool ok, string redirectUrl, string externalOrderId, string? error)> CreateHostedPaymentAsync(int contractId, decimal amount, string currency, string customerEmail, string customerName)
        {
            var externalOrderId = $"C-{contractId}-{Guid.NewGuid():N}";
            return Task.FromResult((true, BuildRedirectUrl(contractId, externalOrderId), externalOrderId, (string?)null));
        }

        public string BuildRedirectUrl(int contractId, string externalOrderId)
            => $"/payments/wspay/mock?reference={Uri.EscapeDataString(externalOrderId)}&contractId={contractId}";

        public bool VerifyWebhookSignature(string signature, string canonical, string secret)
        {
            // In non-production stub, signature is not required; accept all
            return true;
        }

        public string BuildCanonicalStringForWebhook(IDictionary<string, string?> fields)
        {
            // Minimal canonical for stub; order not critical
            var order = new[] { "merchantId", "externalOrderId", "amount", "currency", "status", "timestamp", "transactionId" };
            return string.Join('|', order.Select(k => fields.TryGetValue(k, out var v) ? (v ?? string.Empty) : string.Empty));
        }

        public Task<RefundResult> RefundAsync(string originalTransactionId, string originalExternalOrderId, decimal amount, string currency)
        {
            // Stub always succeeds with a mock refund transaction ID
            var refundTransactionId = $"REF-{Guid.NewGuid():N}";
            return Task.FromResult(new RefundResult(true, refundTransactionId, null));
        }
    }
}
