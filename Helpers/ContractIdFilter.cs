using System.Globalization;

namespace OnlineContract.Helpers
{
    /// <summary>
    /// Contract ID filter of the Contracts grid and its export. Empty means no restriction; otherwise the value must be an
    /// exact contract_id (an int identity, so 1 to int.MaxValue). Anything else is invalid and is rejected rather than
    /// turned into a different search.
    /// </summary>
    public static class ContractIdFilter
    {
        public const string InvalidMessage = "Contract ID must be a positive whole number.";

        public static bool TryParse(string? value, out int? contractId)
        {
            contractId = null;
            if (string.IsNullOrWhiteSpace(value)) return true;
            // NumberStyles.None: digits only (no sign, decimal point, exponent or thousands separator)
            if (!int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var id) || id <= 0) return false;
            contractId = id;
            return true;
        }
    }
}
