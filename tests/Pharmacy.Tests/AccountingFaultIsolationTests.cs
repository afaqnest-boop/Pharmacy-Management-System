using Pharmacy.Data.Accounting;

namespace Pharmacy.Tests;

public sealed class AccountingFaultIsolationTests
{
    /// <summary>A fault planted by one test must not reach a sale made by another test running at the same time.</summary>
    [Fact]
    public async Task PlantedFault_StaysInsideTheTestThatPlantedIt()
    {
        using var planted = new ManualResetEventSlim();
        using var checkedOther = new ManualResetEventSlim();
        string? seenByOther = "not read";
        var other = OwnThread.Run(() =>
        {
            planted.Wait(TimeSpan.FromSeconds(20));
            seenByOther = AccountingPoster.FaultForTests;
            checkedOther.Set();
        });
        await OwnThread.Run(() =>
        {
            // No operation uses this name, so tests running beside this one are not disturbed.
            AccountingPoster.FaultForTests = "isolation-check";
            try
            {
                planted.Set();
                checkedOther.Wait(TimeSpan.FromSeconds(20));
                Assert.Equal("isolation-check", AccountingPoster.FaultForTests);
            }
            finally
            {
                AccountingPoster.FaultForTests = null;
            }
        });
        await other;
        Assert.Null(seenByOther);
    }
}
