// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Simulation.Kernel;
using Xunit;

namespace OpenGridiron.Tests.Golden;

public sealed class SimMathTests
{
    [Fact]
    public void ScalarCallsPreservePlatformBitsAndRecordArgumentsInCallOrder()
    {
        List<MathCall> tape = [];
        List<MathCall> expected = [];
        List<MathCall>? previous = SimMath.Recorder;
        try
        {
            SimMath.Recorder = tape;
            Check32(MathFn.Sin, -0f, MathF.Sin(-0f), SimMath.Sin(-0f));
            Check64(MathFn.Sin, -0d, Math.Sin(-0d), SimMath.Sin(-0d));
            Check32(MathFn.Cos, 0.9f, MathF.Cos(0.9f), SimMath.Cos(0.9f));
            Check64(MathFn.Cos, 0.9d, Math.Cos(0.9d), SimMath.Cos(0.9d));
            Check32(MathFn.Tan, -0.9f, MathF.Tan(-0.9f), SimMath.Tan(-0.9f));
            Check64(MathFn.Tan, -0.9d, Math.Tan(-0.9d), SimMath.Tan(-0.9d));
            Check32(MathFn.Atan2, -0f, MathF.Atan2(-0f, -1f), SimMath.Atan2(-0f, -1f), -1f);
            Check64(MathFn.Atan2, -0d, Math.Atan2(-0d, -1d), SimMath.Atan2(-0d, -1d), -1d);
            Check32(MathFn.Acos, 0.3f, MathF.Acos(0.3f), SimMath.Acos(0.3f));
            Check64(MathFn.Acos, 0.3d, Math.Acos(0.3d), SimMath.Acos(0.3d));
            Check32(MathFn.Asin, 0.3f, MathF.Asin(0.3f), SimMath.Asin(0.3f));
            Check64(MathFn.Asin, 0.3d, Math.Asin(0.3d), SimMath.Asin(0.3d));
            Check32(MathFn.Exp, 1.5f, MathF.Exp(1.5f), SimMath.Exp(1.5f));
            Check64(MathFn.Exp, 1.5d, Math.Exp(1.5d), SimMath.Exp(1.5d));
            Check32(MathFn.Pow, 0.2f, MathF.Pow(0.2f, 0.35f), SimMath.Pow(0.2f, 0.35f), 0.35f);
            Check64(MathFn.Pow, 0.2d, Math.Pow(0.2d, 0.35d), SimMath.Pow(0.2d, 0.35d), 0.35d);
            Check32(MathFn.Log, 0f, MathF.Log(0f), SimMath.Log(0f));
            Check64(MathFn.Log, 0d, Math.Log(0d), SimMath.Log(0d));
            Assert.Equal(expected, tape);
        }
        finally
        {
            SimMath.Recorder = previous;
        }

        void Check32(MathFn function, float arg0, float reference, float actual, float? arg1 = null)
        {
            Assert.Equal(BitConverter.SingleToUInt32Bits(reference), BitConverter.SingleToUInt32Bits(actual));
            expected.Add(new MathCall(MathStage.Other, function, MathWidth.F32, BitConverter.SingleToUInt32Bits(arg0),
                arg1.HasValue ? BitConverter.SingleToUInt32Bits(arg1.Value) : null, BitConverter.SingleToUInt32Bits(reference)));
        }

        void Check64(MathFn function, double arg0, double reference, double actual, double? arg1 = null)
        {
            Assert.Equal(BitConverter.DoubleToUInt64Bits(reference), BitConverter.DoubleToUInt64Bits(actual));
            expected.Add(new MathCall(MathStage.Other, function, MathWidth.F64, BitConverter.DoubleToUInt64Bits(arg0),
                arg1.HasValue ? BitConverter.DoubleToUInt64Bits(arg1.Value) : null, BitConverter.DoubleToUInt64Bits(reference)));
        }
    }

    [Fact]
    public void AxisAngleRecordsPairedHalfAngleResultsAndPreservesQuaternionBits()
    {
        List<MathCall>? previous = SimMath.Recorder;
        MathStage? previousStage = SimMath.CurrentStage;
        try
        {
            List<MathCall> tape = [];
            SimMath.Recorder = tape;
            SimMath.CurrentStage = MathStage.Contact;
            Vector3[] axes = [Vector3.UnitZ, Vector3.UnitX, Vector3.Normalize(new Vector3(2f, -3f, 4f))];
            float[] angles = [0f, -0f, float.Epsilon, 0.002f, -0.7f, MathF.PI, -MathF.Tau, float.MaxValue];
            foreach (Vector3 axis in axes)
            {
                foreach (float angle in angles)
                {
                    tape.Clear();
                    Quaternion expected = Quaternion.CreateFromAxisAngle(axis, angle);
                    using (new SimMath.StageScope(MathStage.Ball))
                    {
                        Quaternion actual = SimMath.CreateFromAxisAngle(axis, angle);
                        Assert.Equal(Bits(expected), Bits(actual));
                    }

                    Assert.Equal(MathStage.Contact, SimMath.CurrentStage);
                    float halfAngle = angle * 0.5f;
                    ulong argument = BitConverter.SingleToUInt32Bits(halfAngle);
                    (float sine, float cosine) = MathF.SinCos(halfAngle);
                    Assert.Equal(new[]
                    {
                        new MathCall(MathStage.Ball, MathFn.Sin, MathWidth.F32, argument, null, BitConverter.SingleToUInt32Bits(sine)),
                        new MathCall(MathStage.Ball, MathFn.Cos, MathWidth.F32, argument, null, BitConverter.SingleToUInt32Bits(cosine))
                    }, tape);
                }
            }
        }
        finally
        {
            SimMath.Recorder = previous;
            SimMath.CurrentStage = previousStage;
        }

        static (uint, uint, uint, uint) Bits(Quaternion quaternion) =>
            (BitConverter.SingleToUInt32Bits(quaternion.X), BitConverter.SingleToUInt32Bits(quaternion.Y),
                BitConverter.SingleToUInt32Bits(quaternion.Z), BitConverter.SingleToUInt32Bits(quaternion.W));
    }
}
