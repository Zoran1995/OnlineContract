namespace OnlineContract.Helpers
{
    /// <summary>
    /// Maximum text lengths of database columns (see Database/schema.sql).
    /// Used by EF model attributes and by API input validation so values are rejected
    /// with a clear message instead of failing on SQL Server with a truncation error.
    /// </summary>
    public static class FieldLimits
    {
        // ax_user
        public const int UserFirstName = 50;
        public const int UserLastName = 50;
        public const int UserCode = 50;
        public const int UserPassword = 255;
        public const int UserEmail = 100;
        public const int UserPhone = 20;
        public const int UserCity = 100;
        public const int UserStreetAddress = 200;
        public const int UserPostalCode = 20;

        // product_variant
        public const int VariantSize = 20;
        public const int VariantColor = 30;
        public const int VariantPhotoFileName = 180;

        // note
        public const int NoteSubject = 200;

        /// <summary>
        /// Returns an error message for the first value longer than its limit (after trimming), or null when all fit.
        /// </summary>
        public static string? FirstViolation(params (string? Value, int Max, string Label)[] fields)
        {
            foreach (var (value, max, label) in fields)
            {
                if (value != null && value.Trim().Length > max)
                    return $"{label} must be at most {max} characters long.";
            }
            return null;
        }
    }
}
