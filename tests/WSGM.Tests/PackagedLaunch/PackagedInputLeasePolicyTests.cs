extern alias packagedLaunch;
using packagedLaunch::WSGM.PackagedLaunch;

namespace WSGM.Tests.PackagedLaunch;

public sealed class PackagedInputLeasePolicyTests
{
    [Fact]
    public void OnlyAControllerOnlySessionTakesSteamInputFromSteam()
    {
        Assert.True(PackagedInputLeasePolicy.HoldsLease(RequestedInputMode.ControllerOnly));
        // The overlay route's Steam Input arrives through Steam's renderer; a lease would take it away.
        Assert.False(PackagedInputLeasePolicy.HoldsLease(RequestedInputMode.SteamOverlay));
    }
}
