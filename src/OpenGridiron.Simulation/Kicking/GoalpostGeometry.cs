// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kicking;

internal readonly record struct GoalpostCrossing(
    KickResultKind Result, Vector3 Position, float Fraction, Vector3 ContactNormal = default);

internal static class GoalpostGeometry
{
    internal const float PostRadiusMeters = 0.055f;
    private const float UprightHeightMeters = 35 * (float)FootballUnits.MetersPerFoot;

    // The rules give the clear opening and the top of the crossbar. Collision uses the
    // centerlines of the tubes, expanded by the same spherical ball radius as ground contact.
    internal static GoalpostCrossing EvaluateCrossing(
        Vector3 prev, Vector3 next, float ballRadius, int attackSign, RulesetDefinition ruleset)
    {
        float plane = attackSign * (float)FieldDimensions.Reference.EndLineXMeters;
        float radius = PostRadiusMeters + ballRadius;
        if (MathF.Min(prev.X, next.X) > plane + radius || MathF.Max(prev.X, next.X) < plane - radius)
        {
            return FirstGroundContact(prev, next, ballRadius);
        }

        Vector3 sweep = next - prev;
        float height = ruleset.CrossbarHeightMeters;
        float halfWidth = ruleset.WidthMeters / 2;
        float postY = halfWidth + PostRadiusMeters;
        var left = new Vector3(plane, attackSign * postY, height - PostRadiusMeters);
        var right = left with { Y = -left.Y };

        var result = new GoalpostCrossing(KickResultKind.None, default, float.PositiveInfinity);
        if ((prev.X - plane) * attackSign < 0 && (next.X - plane) * attackSign >= 0)
        {
            float fraction = (plane - prev.X) / sweep.X;
            Vector3 point = Vector3.Lerp(prev, next, fraction) with { X = plane };
            float lateral = point.Y * attackSign;
            KickResultKind ruling = point.Z - ballRadius <= height ? KickResultKind.Short :
                lateral + ballRadius >= halfWidth ? KickResultKind.MissedWideLeft :
                lateral - ballRadius <= -halfWidth ? KickResultKind.MissedWideRight : KickResultKind.Good;
            result = new GoalpostCrossing(ruling, point, fraction);
        }

        Vector3 upright = Vector3.UnitZ * (UprightHeightMeters + PostRadiusMeters);
        CheckTube(prev, sweep, left, right, radius, KickResultKind.Short, ref result);
        CheckTube(prev, sweep, left, left + upright, radius, KickResultKind.MissedWideLeft, ref result);
        CheckTube(prev, sweep, right, right + upright, radius, KickResultKind.MissedWideRight, ref result);
        return result.Result == KickResultKind.None ? FirstGroundContact(prev, next, ballRadius) : result;
    }

    private static GoalpostCrossing FirstGroundContact(Vector3 prev, Vector3 next, float radius) =>
        prev.Z > radius && next.Z <= radius
            ? new GoalpostCrossing(KickResultKind.Short, next, 1)
            : default;

    private static void CheckTube(Vector3 start, Vector3 sweep, Vector3 a, Vector3 b,
        float radius, KickResultKind miss, ref GoalpostCrossing result)
    {
        Vector3 axis = Vector3.Normalize(b - a);
        float length = Vector3.Distance(a, b);
        Vector3 offset = start - a;
        float alongStart = Vector3.Dot(offset, axis);
        float alongSweep = Vector3.Dot(sweep, axis);
        float distance = EntryFraction(offset - axis * alongStart, sweep - axis * alongSweep, radius);
        float along = alongStart + distance * alongSweep;
        if (along >= 0 && along <= length)
        {
            SetContact(start, sweep, a + along * axis, distance, miss, ref result);
        }

        SetContact(start, sweep, a, EntryFraction(offset, sweep, radius), miss, ref result);
        SetContact(start, sweep, b, EntryFraction(start - b, sweep, radius), miss, ref result);
    }

    private static float EntryFraction(Vector3 offset, Vector3 sweep, float radius)
    {
        float speedSquared = sweep.LengthSquared();
        float approach = Vector3.Dot(offset, sweep);
        float separation = offset.LengthSquared() - radius * radius;
        float discriminant = approach * approach - speedSquared * separation;
        if (approach >= 0 || discriminant < 0)
        {
            return float.PositiveInfinity;
        }

        // The rationalized near root retains precision for a ball already close to a tube.
        return MathF.Max(0, separation / (-approach + MathF.Sqrt(discriminant)));
    }

    private static void SetContact(Vector3 start, Vector3 sweep, Vector3 axisPoint, float fraction,
        KickResultKind miss, ref GoalpostCrossing result)
    {
        if (fraction > 1 || fraction > result.Fraction ||
            (fraction == result.Fraction && result.ContactNormal != Vector3.Zero))
        {
            return;
        }

        Vector3 point = start + fraction * sweep;
        Vector3 normal = Vector3.Normalize(point - axisPoint);
        result = new GoalpostCrossing(miss, point, fraction, normal);
    }
}
