using Xunit;

namespace OnlineContract.Tests;

public class BranchProtectionVerificationTests
{
    [Fact]
    public void Verify_BranchProtection_Blocks_Failed_Tests()
    {
        Assert.True(false, "Intentional failure to verify GitHub branch protection.");
    }
}
