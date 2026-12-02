// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using System.Runtime.CompilerServices;

namespace OpenGridiron.Simulation.Kernel;

// Stable wire IDs shared with the PlayLab TapeMath reader.
internal enum MathFn : byte
{
    Sin = 0,
    Cos = 1,
    Tan = 2,
    Atan2 = 3,
    Acos = 4,
    Asin = 5,
    Exp = 6,
    Pow = 7,
    Log = 8,
}

internal enum MathWidth : byte
{
    F32 = 0,
    F64 = 1
}

internal enum MathStage : byte
{
    Plan = 0,
    Locomotion = 1,
    Contact = 2,
    Ball = 3,
    Other = 4,

    // D-080: defense planning inside the Plan stage, so offense planning (stage 0) replays in isolation.
    PlanDefense = 5
}

internal readonly record struct MathCall(MathStage Stage, MathFn Function, MathWidth Width,
    ulong Arg0Bits, ulong? Arg1Bits, ulong ResultBits);

internal static class SimMath
{
    [ThreadStatic]
    internal static List<MathCall>? Recorder;

    [ThreadStatic]
    internal static MathStage? CurrentStage;

    internal static float Sin(float value) => Record(MathFn.Sin, value, MathF.Sin(value));
    internal static double Sin(double value) => Record(MathFn.Sin, value, Math.Sin(value));

    internal static float Cos(float value) => Record(MathFn.Cos, value, MathF.Cos(value));
    internal static double Cos(double value) => Record(MathFn.Cos, value, Math.Cos(value));

    internal static float Tan(float value) => Record(MathFn.Tan, value, MathF.Tan(value));
    internal static double Tan(double value) => Record(MathFn.Tan, value, Math.Tan(value));

    internal static float Atan2(float y, float x) => Record(MathFn.Atan2, y, x, MathF.Atan2(y, x));
    internal static double Atan2(double y, double x) => Record(MathFn.Atan2, y, x, Math.Atan2(y, x));

    internal static float Acos(float value) => Record(MathFn.Acos, value, MathF.Acos(value));
    internal static double Acos(double value) => Record(MathFn.Acos, value, Math.Acos(value));

    internal static float Asin(float value) => Record(MathFn.Asin, value, MathF.Asin(value));
    internal static double Asin(double value) => Record(MathFn.Asin, value, Math.Asin(value));

    internal static float Exp(float value) => Record(MathFn.Exp, value, MathF.Exp(value));
    internal static double Exp(double value) => Record(MathFn.Exp, value, Math.Exp(value));

    internal static float Pow(float value, float exponent) => Record(MathFn.Pow, value, exponent, MathF.Pow(value, exponent));
    internal static double Pow(double value, double exponent) => Record(MathFn.Pow, value, exponent, Math.Pow(value, exponent));

    internal static float Log(float value) => Record(MathFn.Log, value, MathF.Log(value));
    internal static double Log(double value) => Record(MathFn.Log, value, Math.Log(value));

    internal static Quaternion CreateFromAxisAngle(Vector3 axis, float angle)
    {
        if (Recorder is not { } tape)
        {
            return Quaternion.CreateFromAxisAngle(axis, angle);
        }

        // System.Numerics uses SinCos on the f32 half-angle. Keep that paired operation and record
        // both scalar results in sine-then-cosine order for the matching Rust construction.
        float halfAngle = angle * 0.5f;
        (float sine, float cosine) = MathF.SinCos(halfAngle);
        ulong angleBits = BitConverter.SingleToUInt32Bits(halfAngle);
        MathStage stage = CurrentStage ?? MathStage.Other;
        tape.Add(new MathCall(stage, MathFn.Sin, MathWidth.F32, angleBits, null, BitConverter.SingleToUInt32Bits(sine)));
        tape.Add(new MathCall(stage, MathFn.Cos, MathWidth.F32, angleBits, null, BitConverter.SingleToUInt32Bits(cosine)));
        return new Quaternion(axis * sine, cosine);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Record(MathFn function, float arg0, float result)
    {
        Recorder?.Add(new MathCall(CurrentStage ?? MathStage.Other, function, MathWidth.F32,
            BitConverter.SingleToUInt32Bits(arg0), null, BitConverter.SingleToUInt32Bits(result)));
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static float Record(MathFn function, float arg0, float arg1, float result)
    {
        Recorder?.Add(new MathCall(CurrentStage ?? MathStage.Other, function, MathWidth.F32,
            BitConverter.SingleToUInt32Bits(arg0), BitConverter.SingleToUInt32Bits(arg1), BitConverter.SingleToUInt32Bits(result)));
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Record(MathFn function, double arg0, double result)
    {
        Recorder?.Add(new MathCall(CurrentStage ?? MathStage.Other, function, MathWidth.F64,
            BitConverter.DoubleToUInt64Bits(arg0), null, BitConverter.DoubleToUInt64Bits(result)));
        return result;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Record(MathFn function, double arg0, double arg1, double result)
    {
        Recorder?.Add(new MathCall(CurrentStage ?? MathStage.Other, function, MathWidth.F64,
            BitConverter.DoubleToUInt64Bits(arg0), BitConverter.DoubleToUInt64Bits(arg1), BitConverter.DoubleToUInt64Bits(result)));
        return result;
    }

    internal readonly struct StageScope : IDisposable
    {
        private readonly bool _active;
        private readonly MathStage? _previous;

        internal StageScope(MathStage stage)
        {
            _active = Recorder is not null;
            if (_active)
            {
                _previous = CurrentStage;
                CurrentStage = stage;
            }
        }

        public void Dispose()
        {
            if (_active)
            {
                CurrentStage = _previous;
            }
        }
    }
}
