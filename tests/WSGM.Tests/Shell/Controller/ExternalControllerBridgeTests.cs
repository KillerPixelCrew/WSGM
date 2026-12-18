using WSGM.Shell;

namespace WSGM.Tests.Shell;

public sealed class ExternalControllerBridgeTests
{
    [Fact]
    public void CarriesExternalControllersOnlyWhileAWrapperHoldsSteamInputAndATargetIsDriven()
    {
        Assert.True(ExternalControllerBridge.Wanted(true, ControllerManagementState.Active));
        // Without the lease Steam Input still reads every pad, so carrying them would press each button twice.
        Assert.False(ExternalControllerBridge.Wanted(false, ControllerManagementState.Active));
        foreach (var state in Enum.GetValues<ControllerManagementState>())
        {
            if (state is not ControllerManagementState.Active)
            {
                Assert.False(ExternalControllerBridge.Wanted(true, state));
            }
        }
    }
}
