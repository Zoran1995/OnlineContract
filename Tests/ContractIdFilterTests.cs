using OnlineContract.Helpers;
using Xunit;

namespace OnlineContract.Tests;

/// <summary>
/// Bug 9: the Contract ID filter of the Contracts grid. contract_id is an int identity, so only whole numbers from 1 to
/// int.MaxValue can match; anything else must be rejected instead of being dropped (which would search all contracts).
/// </summary>
public class ContractIdFilterTests
{
    [Theory]
    [InlineData("31", 31)]
    [InlineData(" 42 ", 42)]
    [InlineData("007", 7)]
    [InlineData("2147483647", int.MaxValue)]
    public void TryParse_AcceptsAPositiveWholeNumber(string value, int expected)
    {
        Assert.True(ContractIdFilter.TryParse(value, out var contractId));
        Assert.Equal(expected, contractId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TryParse_EmptyValue_IsValid_AndDoesNotRestrict(string? value)
    {
        Assert.True(ContractIdFilter.TryParse(value, out var contractId));
        Assert.Null(contractId);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("12a")]
    [InlineData("1.5")]
    [InlineData("1,000")]
    [InlineData("-3")]
    [InlineData("+3")]
    [InlineData("0")]
    [InlineData("1e3")]
    [InlineData("0x1F")]
    [InlineData("2147483648")]
    [InlineData("99999999999")]
    [InlineData("1 2")]
    [InlineData("١٢")]
    [InlineData("1 OR 1=1")]
    [InlineData("1; DROP TABLE dbo.contract")]
    public void TryParse_RejectsAnythingElse(string value)
    {
        Assert.False(ContractIdFilter.TryParse(value, out var contractId));
        Assert.Null(contractId);
    }
}
