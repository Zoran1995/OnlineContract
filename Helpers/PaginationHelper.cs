namespace OnlineContract.Helpers
{
    /// <summary>
    /// Helper methods for pagination normalization and calculation.
    /// </summary>
    public static class PaginationHelper
    {
        /// <summary>
        /// Normalizes pagination parameters to valid ranges.
        /// </summary>
        /// <param name="page">Page number (1-based)</param>
        /// <param name="pageSize">Items per page</param>
        /// <param name="maxPageSize">Maximum allowed page size (default 100)</param>
        /// <returns>Tuple of normalized (page, pageSize)</returns>
        public static (int Page, int PageSize) Normalize(int page, int pageSize, int maxPageSize = 100)
        {
            var normalizedPage = page < 1 ? 1 : page;
            var normalizedPageSize = pageSize < 1 ? 10 : (pageSize > maxPageSize ? maxPageSize : pageSize);
            return (normalizedPage, normalizedPageSize);
        }

        /// <summary>
        /// Calculates total pages from total count and page size.
        /// </summary>
        public static int CalculateTotalPages(int totalCount, int pageSize)
        {
            if (pageSize <= 0) return 0;
            return (int)Math.Ceiling(totalCount / (double)pageSize);
        }

        /// <summary>
        /// Calculates the skip count for pagination.
        /// </summary>
        public static int CalculateSkip(int page, int pageSize)
        {
            return (page - 1) * pageSize;
        }
    }
}
