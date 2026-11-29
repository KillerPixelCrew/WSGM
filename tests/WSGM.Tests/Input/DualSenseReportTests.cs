using System.Buffers.Binary;
using WSGM.Input;
using static WSGM.Tests.Builders.ControllerSamples;
using CanonicalButtons = LibHandheld.Contracts.CanonicalButtons;
using MotionSample = LibHandheld.Contracts.MotionSample;

namespace WSGM.Tests.Input;

public sealed class DualSenseReportTests
{
    [Theory]
    [InlineData(false, CanonicalButtons.RearPaddle1 | CanonicalButtons.RearPaddle2, 0u)]
    [InlineData(true, CanonicalButtons.RearPaddle1, 0x00400000u)]
    [InlineData(true, CanonicalButtons.RearPaddle2, 0x00800000u)]
    [InlineData(true, CanonicalButtons.RearPaddle1 | CanonicalButtons.RearPaddle2, 0x00C00000u)]
    [InlineData(true, CanonicalButtons.None, 0u)]
    public void OnlyEdgeMapsTheTwoCanonicalRearPaddles(bool edge, CanonicalButtons paddles, uint expected)
    {
        Span<byte> frame = stackalloc byte[DualSenseReport.Length];
        frame.Fill(byte.MaxValue);
        DualSenseReport.Write(Sample(paddles | CanonicalButtons.RearPaddle3 | CanonicalButtons.RearPaddle4
                                            | CanonicalButtons.QuickAccess | CanonicalButtons.LeftStickTouch),
            frame, edge);

        Assert.Equal(expected, BinaryPrimitives.ReadUInt32LittleEndian(frame[4..8]));
        Assert.Equal(0, frame[15]);
        Assert.Equal(0, frame[20]);
        Assert.Equal(new byte[12], frame[21..].ToArray());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothVariantsPackSonyControlsTouchAndMotion(bool edge)
    {
        var sample = Sample(CanonicalButtons.A | CanonicalButtons.B | CanonicalButtons.X | CanonicalButtons.Y
                            | CanonicalButtons.LeftShoulder | CanonicalButtons.RightShoulder
                            | CanonicalButtons.View | CanonicalButtons.Menu | CanonicalButtons.LeftStick
                            | CanonicalButtons.RightStick | CanonicalButtons.Guide | CanonicalButtons.LeftPadClick
                            | CanonicalButtons.LeftPadTouch | CanonicalButtons.RightPadTouch
                            | CanonicalButtons.DPadUp | CanonicalButtons.DPadRight) with
        {
            LeftStickX = -1f,
            LeftStickY = 1f,
            RightStickX = 0.5f,
            RightStickY = -0.5f,
            LeftTrigger = 0.2f,
            RightTrigger = 1f,
            LeftPadX = -1f,
            LeftPadY = 1f,
            RightPadX = 1f,
            RightPadY = -1f,
            Motion = new MotionSample
            {
                HasGyro = true,
                GyroX = 100f,
                GyroY = -200f,
                GyroZ = 300f,
                HasAccelerometer = true,
                AccelX = 1f,
                AccelY = -0.5f,
                AccelZ = 0.25f
            }
        };
        var frame = new byte[DualSenseReport.Length];
        DualSenseReport.Write(sample, frame, edge);

        Assert.Equal(new byte[] { 129, 129, 64, 64 }, frame[..4]);
        Assert.Equal(0x0003FFF0u, BinaryPrimitives.ReadUInt32LittleEndian(frame.AsSpan(4..8)));
        Assert.Equal(new byte[] { 0x09, 51, 255 }, frame[8..11]);
        Assert.Equal(new byte[] { 0, 0, 0, 0, 1, 0x80, 0x07, 0x38, 0x04, 1 }, frame[11..21]);
        Assert.Equal(1638, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(21..23)));
        Assert.Equal(-3277, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(23..25)));
        Assert.Equal(4915, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(25..27)));
        Assert.Equal(8192, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(27..29)));
        Assert.Equal(-4096, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(29..31)));
        Assert.Equal(2048, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(31..33)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MissingSensorStaysZeroWhenTheOtherIsAvailable(bool hasGyro)
    {
        var sample = Sample(CanonicalButtons.None) with
        {
            Motion = new MotionSample { HasGyro = hasGyro, GyroX = 100f, HasAccelerometer = !hasGyro, AccelX = 1f }
        };
        var frame = new byte[DualSenseReport.Length];
        Array.Fill(frame, byte.MaxValue);
        DualSenseReport.Write(sample, frame, edge: true);

        Assert.Equal(new byte[6], hasGyro ? frame[27..33] : frame[21..27]);
        Assert.Equal(hasGyro ? 1638 : 8192, BinaryPrimitives.ReadInt16LittleEndian(frame.AsSpan(hasGyro ? 21 : 27)));
    }
}
