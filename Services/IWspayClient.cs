using System.Threading.Tasks;

namespace OnlineContract.Services
{
    /// <summary>
    /// Result of a refund operation.
    /// </summary>
    public record RefundResult(bool Success, string? RefundTransactionId, string? Error);

    public interface IWspayClient
    {
        Task<(bool ok, string redirectUrl, string externalOrderId, string? error)> CreateHostedPaymentAsync(int contractId, decimal amount, string currency, string customerEmail, string customerName);

        /// <summary>
        /// Redirect URL for an already created hosted payment (used when a pending payment request is reused).
        /// </summary>
        string BuildRedirectUrl(int contractId, string externalOrderId);
        
        /// <summary>
        /// Process a refund for a previous payment transaction.
        /// </summary>
        /// <param name="originalTransactionId">The original payment transaction ID.</param>
        /// <param name="originalExternalOrderId">The original external order ID.</param>
        /// <param name="amount">The amount to refund.</param>
        /// <param name="currency">The currency code.</param>
        /// <returns>Result indicating success/failure and the refund transaction ID.</returns>
        Task<RefundResult> RefundAsync(string originalTransactionId, string originalExternalOrderId, decimal amount, string currency);
        
        bool VerifyWebhookSignature(string signature, string canonical, string secret);
        string BuildCanonicalStringForWebhook(IDictionary<string, string?> fields);
    }
}