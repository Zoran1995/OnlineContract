namespace OnlineContract.Services.DraftPurge
{
    /// <summary>
    /// Result model for the Draft Contract Purge process.
    /// </summary>
    public class DraftContractPurgeResult
    {
        /// <summary>
        /// Whether the process completed without fatal errors.
        /// </summary>
        public bool Success { get; set; }

        /// <summary>
        /// Number of contracts successfully deleted.
        /// </summary>
        public int DeletedCount { get; set; }

        /// <summary>
        /// Number of contracts that failed to delete.
        /// </summary>
        public int FailedCount { get; set; }

        /// <summary>
        /// Error message if the process failed.
        /// </summary>
        public string? ErrorMessage { get; set; }

        /// <summary>
        /// Duration of the process.
        /// </summary>
        public TimeSpan Duration { get; set; }

        /// <summary>
        /// True once this run marked the process as started. False when it was rejected before starting
        /// (e.g. another run is in progress), in which case it did not touch the process or create a task.
        /// </summary>
        public bool Started { get; set; }

        /// <summary>
        /// True when a user cancelled the run (Processes or Process Log page); it stopped between batches.
        /// </summary>
        public bool Cancelled { get; set; }

        /// <summary>
        /// Final status of the process.
        /// </summary>
        public DraftPurgeStatus Status
        {
            get
            {
                if (Cancelled) return DraftPurgeStatus.Cancelled;
                if (!Success) return DraftPurgeStatus.Failed;
                if (DeletedCount == 0 && FailedCount == 0) return DraftPurgeStatus.SuccessfulNothingProcessed;
                if (FailedCount > 0 && DeletedCount > 0) return DraftPurgeStatus.Warning;
                if (FailedCount > 0 && DeletedCount == 0) return DraftPurgeStatus.Failed;
                return DraftPurgeStatus.Successful;
            }
        }
    }

    public enum DraftPurgeStatus
    {
        Successful,
        Warning,
        Failed,
        SuccessfulNothingProcessed,
        Cancelled
    }
}
