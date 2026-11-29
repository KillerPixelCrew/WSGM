using System;
using System.Buffers.Binary;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;

namespace WSGM.Input;

/// <summary>Packs a canonical sample into VIIPER's DualShock 4 input-state wire format.</summary>
internal static class DualShock4Report
{
    /// <summary>Length of one VIIPER DualShock 4 input state.</summary>
    internal const int Length = 31;

    private const ushort Ps = 0x0001;
    private const ushort TouchpadClick = 0x0002;

    /// <summary>Writes one canonical sample into a DualShock 4 input state.</summary>
    /// <param name="sample">Validated canonical sample in application coordinates.</param>
    /// <param name="destination">Writable buffer of exactly Length bytes; the encoder initializes the complete report.</param>
    internal static void Write(CanonicalControllerSample sample, Span<byte> destination)
    {
        if (destination.Length != Length)
        {
            throw new ArgumentException(
                $"A VIIPER DualShock 4 input state is exactly {Length} bytes.",
                nameof(destination));
        }

        var buttons = sample.Buttons;
        PlayStationReport.WriteSticks(sample, destination[..4]);
        var wireButtons = (ushort)(PlayStationReport.StandardButtons(sample)
                                   | ((buttons & CanonicalButtons.Guide) != 0 ? Ps : 0)
                                   | ((buttons & (CanonicalButtons.LeftPadClick | CanonicalButtons.RightPadClick)) != 0
                                       ? TouchpadClick
                                       : 0));
        BinaryPrimitives.WriteUInt16LittleEndian(destination[4..6], wireButtons);
        destination[6] = PlayStationReport.DPad(buttons);
        destination[7] = WireScale.Trigger8(sample.LeftTrigger);
        destination[8] = WireScale.Trigger8(sample.RightTrigger);
        PlayStationReport.WriteTouch(sample, destination[9..19], maximumY: 942);
        PlayStationReport.WriteMotion(sample.Motion, destination[19..], gyroCountsPerDegreePerSecond: 16f);
    }
}
