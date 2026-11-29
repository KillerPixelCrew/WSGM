using System;
using System.Buffers.Binary;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;

namespace WSGM.Input;

/// <summary>Packs VIIPER's dualsense input state shared by the HID and full USB variants.</summary>
internal static class DualSenseReport
{
    // device/dualsense/state.go keeps this input layout for every variant.
    internal const int Length = 33;

    private const uint Ps = 0x00010000;
    private const uint TouchpadClick = 0x00020000;
    private const uint EdgeLeftPaddle = 0x00400000;
    private const uint EdgeRightPaddle = 0x00800000;

    internal static void Write(CanonicalControllerSample sample, Span<byte> destination, bool edge)
    {
        if (destination.Length != Length)
        {
            throw new ArgumentException(
                $"A VIIPER DualSense input state is exactly {Length} bytes.",
                nameof(destination));
        }

        var buttons = sample.Buttons;
        PlayStationReport.WriteSticks(sample, destination[..4]);
        uint wireButtons = PlayStationReport.StandardButtons(sample);
        wireButtons |= (buttons & CanonicalButtons.Guide) != 0 ? Ps : 0;
        wireButtons |= (buttons & (CanonicalButtons.LeftPadClick | CanonicalButtons.RightPadClick)) != 0
            ? TouchpadClick
            : 0;

        if (edge)
        {
            wireButtons |= (buttons & CanonicalButtons.RearPaddle1) != 0 ? EdgeLeftPaddle : 0;
            wireButtons |= (buttons & CanonicalButtons.RearPaddle2) != 0 ? EdgeRightPaddle : 0;
        }

        BinaryPrimitives.WriteUInt32LittleEndian(destination[4..8], wireButtons);
        destination[8] = PlayStationReport.DPad(buttons);
        destination[9] = WireScale.Trigger8(sample.LeftTrigger);
        destination[10] = WireScale.Trigger8(sample.RightTrigger);
        PlayStationReport.WriteTouch(sample, destination[11..21], maximumY: 1080);
        PlayStationReport.WriteMotion(sample.Motion, destination[21..], gyroCountsPerDegreePerSecond: 16.384f);
    }
}
