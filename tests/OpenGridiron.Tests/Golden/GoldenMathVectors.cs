// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using Xunit;

namespace OpenGridiron.Tests.Golden;

public sealed partial class GoldenVectorTests
{
    private static object NumericsVectors()
    {
        var inputs = new List<(string Branch, Vector3 A, Vector3 B, float T)>
        {
            ("zero-norm", Vector3.Zero, new Vector3(1, -2, 3), 0),
            ("signed-zero", new Vector3(-0f, 0, -0f), new Vector3(0, -0f, 0), 0.5f),
            ("subnormal", new Vector3(float.Epsilon, -float.Epsilon, 0), Vector3.One, 0.99f),
            ("large-finite", new Vector3(1e19f, -1e19f, 3), new Vector3(-1e19f, 3, -1e19f), 0.143f),
            ("exact-endpoint", new Vector3(-89, 3, -5), new Vector3(11, -19, 3), 1),
            ("extrapolation", new Vector3(-0.2f, 4, -1), new Vector3(2, 0.6f, 0), 1.5f),
            ("non-finite", new Vector3(float.NaN, float.NegativeInfinity, float.PositiveInfinity), Vector3.One, 0.7f)
        };
        for (int i = 0; i < 80; i++)
        {
            var a = new Vector3((i % 17 - 8) * 0.37f, (i % 7 - 3) * 21.17f, (i % 24 - 12) / 0.91f);
            var b = new Vector3((i % 23 - 12) * 13.73f, (i % 9 - 4) * 4.61f, (i % 22 - 11) / 0.398f);
            inputs.Add(("mixed-sign-and-magnitude", a, b, (i + 1) / 81f));
        }

        var cases = inputs.Select(static input => new
        {
            input.Branch, input.A, input.B, input.T,
            vector2 = Vector2Results(new Vector2(input.A.X, input.A.Y), new Vector2(input.B.X, input.B.Y), input.T),
            vector3 = Vector3Results(input.A, input.B, input.T),
            lerpAlternatives = LerpAlternatives(input.A, input.B, input.T)
        }).ToArray();
        var allLerp = cases.Select(static entry => (entry.vector3.Lerp, entry.lerpAlternatives)).ToArray();
        var finiteLerp = cases.Where(static entry => entry.Branch != "non-finite")
            .Select(static entry => (entry.vector3.Lerp, entry.lerpAlternatives)).ToArray();
        LerpMatchCounts finiteMatches = CountLerpMatches(finiteLerp);
        Assert.NotEqual(finiteMatches.Weighted, finiteMatches.Difference);
        Assert.True(Array.Exists(cases, static entry => float.IsNaN(entry.vector3.Normalize.X)));
        Assert.True(Array.Exists(cases, static entry => entry.vector2.Clamp == new Vector2(-2, 3)));

        var rotations = new (string Branch, Matrix4x4 Matrix)[]
        {
            ("matrix-positive-trace", Matrix4x4.Identity),
            ("matrix-largest-x", Matrix4x4.CreateScale(1, -1, -1)),
            ("matrix-largest-y", Matrix4x4.CreateScale(-1, 1, -1)),
            ("matrix-largest-z", Matrix4x4.CreateScale(-1, -1, 1)),
            ("matrix-general-axis", Matrix4x4.CreateFromYawPitchRoll(0.6f, -0.8f, 2.2f))
        };
        Assert.Equal(Quaternion.Identity, Quaternion.CreateFromRotationMatrix(rotations[0].Matrix));
        Assert.Equal(new Quaternion(1, 0, 0, 0), Quaternion.CreateFromRotationMatrix(rotations[1].Matrix));
        Assert.Equal(new Quaternion(0, 1, 0, 0), Quaternion.CreateFromRotationMatrix(rotations[2].Matrix));
        Assert.Equal(new Quaternion(0, 0, 1, 0), Quaternion.CreateFromRotationMatrix(rotations[3].Matrix));

        var axes = new (Vector3 Axis, float Angle)[]
        {
            (Vector3.UnitZ, 0), (Vector3.UnitX, -0f), (Vector3.UnitY, MathF.PI),
            (Vector3.UnitZ, -MathF.PI), (Vector3.Normalize(new Vector3(1, 2, -3)), 0.031f),
            (Vector3.Normalize(new Vector3(-4, 7, 9)), -2.75f)
        };
        var quaternions = axes.Select(static input =>
        {
            Quaternion axisAngle = Quaternion.CreateFromAxisAngle(input.Axis, input.Angle);
            Quaternion other = new(-0.25f, 0.5f, 0.125f, 0.75f);
            Quaternion product = Quaternion.Multiply(axisAngle, other);
            return new { input.Axis, input.Angle, axisAngle, other, product, normalized = Quaternion.Normalize(product) };
        });
        return new
        {
            branches = inputs.Select(static input => input.Branch).Distinct(StringComparer.Ordinal)
                .Concat(rotations.Select(static row => row.Branch))
                .Concat(["clamp-low", "clamp-high", "clamp-inside", "quaternion-identity", "quaternion-mixed-axis"]),
            clampMinimum = new Vector3(-2, -3, -4),
            clampMaximum = new Vector3(2, 3, 4),
            cases,
            vector3Lerp = new { all = CountLerpMatches(allLerp), finite = finiteMatches },
            rotations = rotations.Select(static row => new
            {
                row.Branch,
                row.Matrix,
                output = Quaternion.CreateFromRotationMatrix(row.Matrix)
            }),
            quaternions
        };
    }

    private static Results2 Vector2Results(Vector2 a, Vector2 b, float t) => new(
        a.Length(), a.LengthSquared(), Vector2.Normalize(a), Vector2.Dot(a, b), Vector2.Distance(a, b),
        Vector2.Lerp(a, b, t), Vector2.Clamp(a, new Vector2(-2, -3), new Vector2(2, 3)));

    private static Results3 Vector3Results(Vector3 a, Vector3 b, float t) => new(
        a.Length(), a.LengthSquared(), Vector3.Normalize(a), Vector3.Dot(a, b), Vector3.Distance(a, b),
        Vector3.Lerp(a, b, t), Vector3.Clamp(a, new Vector3(-2, -3, -4), new Vector3(2, 3, 4)));

    private static LerpResults LerpAlternatives(Vector3 a, Vector3 b, float t)
    {
        float oneMinusT = 1f - t;
        return new LerpResults(a * oneMinusT + b * t, a + (b - a) * t,
            new Vector3(
                MathF.FusedMultiplyAdd(a.X, oneMinusT, b.X * t),
                MathF.FusedMultiplyAdd(a.Y, oneMinusT, b.Y * t),
                MathF.FusedMultiplyAdd(a.Z, oneMinusT, b.Z * t)),
            new Vector3(
                MathF.FusedMultiplyAdd(b.X, t, a.X * oneMinusT),
                MathF.FusedMultiplyAdd(b.Y, t, a.Y * oneMinusT),
                MathF.FusedMultiplyAdd(b.Z, t, a.Z * oneMinusT)));
    }

    private static bool BitwiseEqual(Vector3 a, Vector3 b) =>
        BitConverter.SingleToUInt32Bits(a.X) == BitConverter.SingleToUInt32Bits(b.X) &&
        BitConverter.SingleToUInt32Bits(a.Y) == BitConverter.SingleToUInt32Bits(b.Y) &&
        BitConverter.SingleToUInt32Bits(a.Z) == BitConverter.SingleToUInt32Bits(b.Z);

    private static LerpMatchCounts CountLerpMatches((Vector3 Result, LerpResults Alternatives)[] rows) =>
        new(rows.Length,
            rows.Count(static row => BitwiseEqual(row.Result, row.Alternatives.Weighted)),
            rows.Count(static row => BitwiseEqual(row.Result, row.Alternatives.Difference)),
            rows.Count(static row => BitwiseEqual(row.Result, row.Alternatives.FusedWeightedA)),
            rows.Count(static row => BitwiseEqual(row.Result, row.Alternatives.FusedWeightedB)));

    private static object LibmVectors()
    {
        const int count = 200;
        double[] angle = Sample(-2 * Math.Tau, 2 * Math.Tau, -0.0, 0.0, Math.PI, -Math.PI, Math.PI / 2);
        double[] tilt = Sample(-1.52, 1.52, -0.0, 0.0, Math.PI / 4, -Math.PI / 4);
        double[] unit = Sample(-1, 1, -1, Math.BitIncrement(-1), -0.0, 0.0, Math.BitDecrement(1), 1);
        double[] decay = Sample(-24, 4, -0.0, 0.0, -1.0 / 60);
        double[] positive = Sample(0.002, 64, 0.0, double.Epsilon, float.Epsilon, 1, 0.086, 9.80665);
        double[] powerBase = Sample(0, 1, -0.0, 0.0, double.Epsilon, float.Epsilon, 1, 0.35);
        double[] powerExponent = Sample(0.2, 3.5, 0.35, 0.5, 1, 2);
        var atanInputs = Enumerable.Range(0, count)
            .Select(static i => ((i % 19 - 9) * 1.13, (i % 23 - 11) * -1.7))
            .ToArray();
        atanInputs[0] = (-0.0, -1);
        atanInputs[1] = (0.0, -1);
        atanInputs[2] = (-0.0, 0.0);
        atanInputs[3] = (1, 0);
        atanInputs[4] = (-1, 0);

        var functions = new object[]
        {
            Unary("sin", angle, MathF.Sin, Math.Sin),
            Unary("cos", angle, MathF.Cos, Math.Cos),
            Binary("atan2", atanInputs, MathF.Atan2, Math.Atan2),
            Unary("tan", tilt, MathF.Tan, Math.Tan),
            Unary("acos", unit, MathF.Acos, Math.Acos),
            Unary("exp", decay, MathF.Exp, Math.Exp),
            Binary("pow", powerBase.Zip(powerExponent).ToArray(), MathF.Pow, Math.Pow),
            Unary("log", positive, MathF.Log, Math.Log),
            Unary("sqrt", positive, MathF.Sqrt, Math.Sqrt)
        };
        Assert.Equal(BitConverter.DoubleToUInt64Bits(-Math.PI), BitConverter.DoubleToUInt64Bits(Math.Atan2(atanInputs[0].Item1, -1)));
        Assert.Equal(Math.PI, Math.Atan2(atanInputs[1].Item1, -1));
        Assert.Equal(Math.PI, Math.Acos(unit[0]));
        Assert.Equal(0, Math.Acos(unit[5]));
        Assert.True(double.IsNegativeInfinity(Math.Log(positive[0])));
        Assert.Equal(0, Math.Sqrt(positive[0]));
        return new
        {
            branches = new[]
            {
                "signed-zero", "atan2-all-quadrants", "atan2-seam", "atan2-axis", "angle-periods",
                "acos-endpoints", "log-zero", "sqrt-zero", "positive-subnormals", "pow-zero-and-one", "decay-and-growth"
            },
            functions
        };

        static double[] Sample(double low, double high, params double[] edges) =>
            edges.Concat(Enumerable.Range(0, count - edges.Length)
                .Select(i => low + (high - low) * i / (count - edges.Length - 1))).ToArray();
    }

    private static object Unary(string name, double[] values, Func<float, float> single, Func<double, double> wide) => new
    {
        name,
        f32 = values.Select(a => new { a = (float)a, result = single((float)a) }),
        f64 = values.Select(a => new { a, result = wide(a) })
    };

    private static object Binary(string name, (double A, double B)[] values,
        Func<float, float, float> single, Func<double, double, double> wide) => new
    {
        name,
        f32 = values.Select(pair => new { a = (float)pair.A, b = (float)pair.B, result = single((float)pair.A, (float)pair.B) }),
        f64 = values.Select(pair => new { a = pair.A, b = pair.B, result = wide(pair.A, pair.B) })
    };

    private sealed record Results2(float Length, float LengthSquared, Vector2 Normalize, float Dot, float Distance,
        Vector2 Lerp, Vector2 Clamp);

    private sealed record Results3(float Length, float LengthSquared, Vector3 Normalize, float Dot, float Distance,
        Vector3 Lerp, Vector3 Clamp);

    private sealed record LerpResults(Vector3 Weighted, Vector3 Difference, Vector3 FusedWeightedA, Vector3 FusedWeightedB);
    private sealed record LerpMatchCounts(int Cases, int Weighted, int Difference, int FusedWeightedA, int FusedWeightedB);
}
