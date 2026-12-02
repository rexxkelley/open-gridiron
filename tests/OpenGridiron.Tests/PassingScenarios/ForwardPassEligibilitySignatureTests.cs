// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Passing;
using Xunit;

namespace OpenGridiron.Tests.PassingScenarios;

/// <summary>
/// D-058(f): the public eligibility entry points keep their shipped <c>bool</c> signatures, so a binary compiled
/// against the earlier SDK still binds. The authority's crossing latch uses an internal entry point instead.
/// </summary>
public sealed class ForwardPassEligibilitySignatureTests
{
    [Theory]
    [InlineData(nameof(ForwardPassEligibility.Evaluate), false)]
    [InlineData(nameof(ForwardPassEligibility.CanThrowForwardPass), false)]
    [InlineData(nameof(ForwardPassEligibility.EvaluateThrowaway), true)]
    public void PublicEntryPointsKeepTheirBoolSignatures(string name, bool takesIntent)
    {
        Type[] parameters = takesIntent
            ? [typeof(PlayOptions), typeof(MatchSnapshot), typeof(BallIntent), typeof(bool), typeof(bool)]
            : [typeof(PlayOptions), typeof(MatchSnapshot), typeof(bool), typeof(bool)];

        MethodInfo? method = typeof(ForwardPassEligibility).GetMethod(name,
            BindingFlags.Public | BindingFlags.Static, parameters);

        Assert.NotNull(method);
        Assert.All(typeof(ForwardPassEligibility).GetMethods(BindingFlags.Public | BindingFlags.Static)
                .Where(candidate => candidate.Name == name),
            candidate => Assert.DoesNotContain(candidate.GetParameters(),
                parameter => parameter.ParameterType == typeof(bool?)));
    }
}
