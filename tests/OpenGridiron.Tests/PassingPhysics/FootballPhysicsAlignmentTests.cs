// SPDX-License-Identifier: Apache-2.0

using System.Numerics;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingPhysics;

/// <summary>Ball orientation alignment maps the local +X long axis to a proper world rotation.</summary>
public sealed class FootballPhysicsAlignmentTests
{
    public static TheoryData<Vector3> Directions => new()
    {
        Vector3.UnitX,
        -Vector3.UnitX,
        Vector3.UnitY,
        -Vector3.UnitY,
        Vector3.UnitZ,
        -Vector3.UnitZ,
        Vector3.Normalize(new Vector3(1, 2, 3)),
        Vector3.Normalize(new Vector3(-1, 0.5f, -0.25f)),
        Vector3.Normalize(new Vector3(0.01f, -1, 0.02f))
    };

    [Theory]
    [MemberData(nameof(Directions))]
    public void Align_MapsLongAxisAndProducesAProperBasis(Vector3 direction)
    {
        Quaternion orientation = FootballPhysics.Align(direction);
        Assert.Equal(1f, orientation.Length(), 5);

        Vector3 expected = Vector3.Normalize(direction);
        Vector3 longAxis = Vector3.Transform(Vector3.UnitX, orientation);
        Vector3 localY = Vector3.Transform(Vector3.UnitY, orientation);
        Vector3 localZ = Vector3.Transform(Vector3.UnitZ, orientation);
        PhysicsCases.AssertNear(expected, longAxis, 0.00001f);
        PhysicsCases.AssertNear(1, localY.Length(), 0.00001f);
        PhysicsCases.AssertNear(1, localZ.Length(), 0.00001f);
        PhysicsCases.AssertNear(0, Vector3.Dot(longAxis, localY), 0.00001f);
        PhysicsCases.AssertNear(0, Vector3.Dot(longAxis, localZ), 0.00001f);
        PhysicsCases.AssertNear(0, Vector3.Dot(localY, localZ), 0.00001f);
        PhysicsCases.AssertNear(localZ, Vector3.Cross(longAxis, localY), 0.00001f);
    }

    [Fact]
    public void Align_ZeroDirectionIsIdentity()
    {
        Assert.Equal(Quaternion.Identity, FootballPhysics.Align(Vector3.Zero));
    }

    [Fact]
    public void Align_RejectsNonFiniteDirection()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Align(new Vector3(float.NaN, 0, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Align(new Vector3(0, float.PositiveInfinity, 0)));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => FootballPhysics.Align(new Vector3(1e30f, 1e30f, 1e30f)));
    }
}
