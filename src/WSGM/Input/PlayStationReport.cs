using System;
using System.Buffers.Binary;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using CanonicalControllerSample = LibHandheld.Contracts.CanonicalControllerSample;
using MotionSample = LibHandheld.Contracts.MotionSample;

namespace WSGM.Input;

/// <summary>Packs the fields shared by VIIPER's PlayStation input protocols.</summary>
internal static class PlayStationReport
{
    private const ushort Square = 0x0010;
    private const ushort Cross = 0x0020;
    private const ushort Circle = 0x0040;
    private const ushort Triangle = 0x0080;
    private const ushort L1 = 0x0100;
    private const ushort R1 = 0x0200;
    private const ushort L2 = 0x0400;
    private const ushort R2 = 0x0800;
    private const ushort ShareOrCreate = 0x1000;
    private const ushort Options = 0x2000;
    private const ushort L3 = 0x4000;
    private const ushort R3 = 0x8000;

    private const byte DPadUp = 0x01;
    private const byte DPadDown = 0x02;
    private const byte DPadLeft = 0x04;
    private const byte DPadRight = 0x08;
    private const float AccelCountsPerG = 8192f;

    internal static void WriteSticks(CanonicalControllerSample sample, Span<byte> destination)
    {
        destination[0] = unchecked((byte)Axis(sample.LeftStickX));
        destination[1] = unchecked((byte)Axis(-sample.LeftStickY));
        destination[2] = unchecked((byte)Axis(sample.RightStickX));
        destination[3] = unchecked((byte)Axis(-sample.RightStickY));
    }

    internal static ushort StandardButtons(CanonicalControllerSample sample)
    {
        var buttons = sample.Buttons;
        return (ushort)(((buttons & CanonicalButtons.X) != 0 ? Square : 0)
                                   | ((buttons & CanonicalButtons.A) != 0 ? Cross : 0)
                                   | ((buttons & CanonicalButtons.B) != 0 ? Circle : 0)
                                   | ((buttons & CanonicalButtons.Y) != 0 ? Triangle : 0)
                                   | ((buttons & CanonicalButtons.LeftShoulder) != 0 ? L1 : 0)
                                   | ((buttons & CanonicalButtons.RightShoulder) != 0 ? R1 : 0)
                                   // The digital bit rises with the first analogue movement, as on Sony controllers.
                                   // A mid-travel threshold splits the press into two Steam Input activations; the same
                                   // split double-clicked and broke drags on the Deck target (device-observed 2026-09-02).
                                   | (sample.LeftTrigger > 0 ? L2 : 0)
                                   | (sample.RightTrigger > 0 ? R2 : 0)
                                   | ((buttons & CanonicalButtons.View) != 0 ? ShareOrCreate : 0)
                                   | ((buttons & CanonicalButtons.Menu) != 0 ? Options : 0)
                                   | ((buttons & CanonicalButtons.LeftStick) != 0 ? L3 : 0)
                                   | ((buttons & CanonicalButtons.RightStick) != 0 ? R3 : 0));
    }

    internal static byte DPad(CanonicalButtons buttons)
    {
        return (byte)(((buttons & CanonicalButtons.DPadUp) != 0 ? DPadUp : 0)
                                | ((buttons & CanonicalButtons.DPadDown) != 0 ? DPadDown : 0)
                                | ((buttons & CanonicalButtons.DPadLeft) != 0 ? DPadLeft : 0)
                                | ((buttons & CanonicalButtons.DPadRight) != 0 ? DPadRight : 0));
    }

    internal static void WriteTouch(CanonicalControllerSample sample, Span<byte> destination, ushort maximumY)
    {
        var buttons = sample.Buttons;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[0..2], Touch(sample.LeftPadX, 1920));
        BinaryPrimitives.WriteUInt16LittleEndian(destination[2..4], Touch(-sample.LeftPadY, maximumY));
        destination[4] = (buttons & CanonicalButtons.LeftPadTouch) != 0 ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteUInt16LittleEndian(destination[5..7], Touch(sample.RightPadX, 1920));
        BinaryPrimitives.WriteUInt16LittleEndian(destination[7..9], Touch(-sample.RightPadY, maximumY));
        destination[9] = (buttons & CanonicalButtons.RightPadTouch) != 0 ? (byte)1 : (byte)0;
    }

    internal static void WriteMotion(MotionSample? motion, Span<byte> destination, float gyroCountsPerDegreePerSecond)
    {
        destination.Clear();
        if (motion is not { } sample)
        {
            return;
        }

        if (sample.HasGyro)
        {
            BinaryPrimitives.WriteInt16LittleEndian(destination[0..2],
                WireScale.Motion16(sample.GyroX, gyroCountsPerDegreePerSecond));
            BinaryPrimitives.WriteInt16LittleEndian(destination[2..4],
                WireScale.Motion16(sample.GyroY, gyroCountsPerDegreePerSecond));
            BinaryPrimitives.WriteInt16LittleEndian(destination[4..6],
                WireScale.Motion16(sample.GyroZ, gyroCountsPerDegreePerSecond));
        }

        if (!sample.HasAccelerometer)
        {
            return;
        }

        BinaryPrimitives.WriteInt16LittleEndian(destination[6..8],
            WireScale.Motion16(sample.AccelX, AccelCountsPerG));
        BinaryPrimitives.WriteInt16LittleEndian(destination[8..10],
            WireScale.Motion16(sample.AccelY, AccelCountsPerG));
        BinaryPrimitives.WriteInt16LittleEndian(destination[10..12],
            WireScale.Motion16(sample.AccelZ, AccelCountsPerG));
    }

    private static sbyte Axis(float value)
    {
        return (sbyte)Math.Clamp(MathF.Round(value * sbyte.MaxValue), -sbyte.MaxValue, sbyte.MaxValue);
    }

    private static ushort Touch(float value, ushort maximum)
    {
        return (ushort)Math.Clamp(
            MathF.Round((Math.Clamp(value, -1f, 1f) + 1f) / 2f * maximum),
            0,
            maximum);
    }
}
