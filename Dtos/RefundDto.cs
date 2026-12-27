namespace OnlineContract.Dtos
{
    /// <summary>
    /// Request DTO for processing a payment refund.
    /// Either Amount or Percentage must be specified, not both.
    /// </summary>
    public class RefundRequestDto
    {
        /// <summary>
        /// Fixed amount to refund (in payment currency). If null, Percentage must be provided.
        /// </summary>
        public decimal? Amount { get; set; }

        /// <summary>
        /// Percentage of the original payment to refund (0-100). If null, Amount must be provided.
        /// </summary>
        public decimal? Percentage { get; set; }

        /// <summary>
        /// Optional reason for the refund.
        /// </summary>
        public string? Reason { get; set; }
    }

    /// <summary>
    /// Response DTO for refund operations.
    /// </summary>
    public class RefundResponseDto
    {
        /// <summary>
        /// Whether the refund was processed successfully or an approval task was created.
        /// </summary>
        public bool Success { get; set; }

        /// <summary>
        /// Status message describing the outcome.
        /// </summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// If an approval task was created, this contains the task ID.
        /// </summary>
        public int? TaskId { get; set; }

        /// <summary>
        /// If the refund was processed immediately, this contains the refund transaction ID.
        /// </summary>
        public string? RefundTransactionId { get; set; }

        /// <summary>
        /// The amount that was refunded or requested for refund.
        /// </summary>
        public decimal RefundAmount { get; set; }
    }
}
