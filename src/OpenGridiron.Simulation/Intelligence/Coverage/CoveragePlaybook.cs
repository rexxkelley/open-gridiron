// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Rules;

namespace OpenGridiron.Simulation.Intelligence.Coverage;

/// <summary>Built-in Coverage v2 calls for the existing scrimmage play menus.</summary>
public static class CoveragePlaybook
{
    private const string ResourcePrefix = "CoverageV2.";
    private const string IdPrefix = "v2-";

    private static readonly PositionRole[] Roles =
    [
        PositionRole.End, PositionRole.DefensiveTackle, PositionRole.DefensiveTackle, PositionRole.End,
        PositionRole.Linebacker, PositionRole.Linebacker, PositionRole.Cornerback, PositionRole.Cornerback,
        PositionRole.Cornerback, PositionRole.Safety, PositionRole.Safety
    ];

    internal static CoverageRuleset Rules { get; } = new(
        FieldDimensions.Reference.GoalLineDistanceMeters, FieldDimensions.Reference.EndZoneDepthMeters,
        FieldDimensions.Reference.WidthMeters, 70 * FootballUnits.MetersPerFoot + 9 * FootballUnits.MetersPerInch,
        11, 7, EligibleNumbering.Standard, 60);

    internal sealed record Install(CoverageDocument Document, PlayDefinition Call, string Digest);
    private static readonly Lazy<ImmutableDictionary<string, Install>> Installs = new(Load);
    private static readonly Lazy<ImmutableDictionary<string, Install>> CollegeInstalls =
        new(() => WithFieldFormat(ScrimmageFieldFormat.College, CoverageFormat.College11));
    private static readonly Lazy<ImmutableDictionary<string, Install>> HighSchoolInstalls =
        new(() => WithFieldFormat(ScrimmageFieldFormat.HighSchool, CoverageFormat.HighSchool11));

    public static ImmutableArray<PlayDefinition> Calls =>
        [.. Installs.Value.Values.OrderBy(static install => install.Call.Id, StringComparer.Ordinal).Select(static install => install.Call)];

    public static PlayDefinition? Find(string id) => Resolve(id)?.Call;

    internal static Install? Resolve(string id, ScrimmageFieldFormat format = ScrimmageFieldFormat.Professional)
    {
        if (!id.StartsWith(IdPrefix, StringComparison.Ordinal)) return null;
        ImmutableDictionary<string, Install> catalog = format switch
        {
            ScrimmageFieldFormat.Professional => Installs.Value,
            ScrimmageFieldFormat.College => CollegeInstalls.Value,
            ScrimmageFieldFormat.HighSchool => HighSchoolInstalls.Value,
            _ => throw new ArgumentOutOfRangeException(nameof(format))
        };
        return catalog.GetValueOrDefault(id);
    }

    private static ImmutableDictionary<string, Install> WithFieldFormat(ScrimmageFieldFormat format, CoverageFormat coverageFormat)
    {
        var rules = Rules with { HashInsetFromSidelineMeters = FieldLayout.ForScrimmage(format).HashInsetFromSidelineMeters };
        var installs = ImmutableDictionary.CreateBuilder<string, Install>(StringComparer.Ordinal);
        foreach ((string id, Install install) in Installs.Value)
        {
            CoverageDocument document = install.Document with
            {
                Applicability = install.Document.Applicability with { Ruleset = rules, Format = coverageFormat }
            };
            CoverageLoader.Validate(document);
            installs.Add(id, install with { Document = document });
        }
        return installs.ToImmutable();
    }

    private static ImmutableDictionary<string, Install> Load()
    {
        var assembly = typeof(CoveragePlaybook).Assembly;
        var installs = ImmutableDictionary.CreateBuilder<string, Install>(StringComparer.Ordinal);
        foreach (string name in assembly.GetManifestResourceNames().Order(StringComparer.Ordinal))
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal)) continue;
            using Stream stream = assembly.GetManifestResourceStream(name)!;
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            byte[] bytes = copy.ToArray();
            CoverageDocument doc = CoverageLoader.Load(bytes);
            if (doc.Applicability.Format != CoverageFormat.Pro11 || doc.Applicability.Ruleset != Rules)
                throw new InvalidDataException($"Coverage install '{doc.Id}' does not use the game field rules.");

            var field = new CoverageField(doc, new SnapGeometry(0, 0, -3, 3, AttackDirection.PositiveX), OffenseSide.Right);
            var slots = ImmutableArray.CreateBuilder<PlaySlot>(11);
            var assignments = ImmutableArray.CreateBuilder<PlayAssignment>(11);
            foreach (DefenderAssignment authored in doc.Checks[0].Assignments)
            {
                int slot = authored.Slot;
                Vector2 spot = InitialSpot(field, authored.Job, slot, null);
                slots.Add(new PlaySlot(slot, Roles[slot], spot, false));
                assignments.Add(ProjectAssignment(authored.Job, field, slot, spot, null));
            }
            var call = new PlayDefinition(IdPrefix + doc.Id, PlayDefinition.CurrentSchemaVersion, doc.Name + " (v2)",
                false, slots.MoveToImmutable(), assignments.MoveToImmutable());
            call.Validate();
            installs.Add(call.Id, new Install(doc, call, Convert.ToHexStringLower(SHA256.HashData(bytes))));
        }
        return installs.ToImmutable();
    }

    internal static CoverageFormation? BindFormation(Install install, PlayOptions options, ReadOnlySpan<CoveragePlayer> poses,
        ReadOnlySpan<PlaySlot> offenseSlots, ReadOnlySpan<DefenderBinding> defenders, out SnapGeometry geometry)
    {
        float los = options.LineOfScrimmageXMeters;
        float ball = 0, lo = float.PositiveInfinity, hi = float.NegativeInfinity;
        Span<EligibleReceiver> eligible = stackalloc EligibleReceiver[11];
        int count = 0;
        for (int i = 0; i < offenseSlots.Length; i++)
        {
            PlaySlot slot = offenseSlots[i];
            CoveragePlayer player = poses[i];
            float y = player.Position.Y;
            if (slot.Role == PositionRole.Center) ball = y;
            if (slot.Role == PositionRole.Tackle)
            {
                lo = MathF.Min(lo, y);
                hi = MathF.Max(hi, y);
            }
            if (slot.Eligible && i != 0)
            {
                bool onLine = MathF.Abs(player.Position.X - los) <= AlignmentValidator.LineToleranceMeters;
                eligible[count++] = new EligibleReceiver(player.Snapshot.EntityId, onLine, slot.Role);
            }
        }

        float side = (float)Rules.Sideline;
        lo = MathF.Max(-side, MathF.Min(lo - 0.4f, ball - 2.6f));
        hi = MathF.Min(side, MathF.Max(hi + 0.4f, ball + 2.6f));
        geometry = new SnapGeometry(los, ball, lo, hi, (AttackDirection)options.AttackSign);
        return count is > 0 and < 11
            ? CoverageFormation.Bind(install.Document, geometry, poses, poses[0].Snapshot.EntityId, eligible[..count],
                defenders, options.DefensiveStrengthCall == DefensiveStrengthCall.Flip)
            : null;
    }

    internal static PlayDefinition? Align(Install install, PlayOptions options, out CoverageFormation? formation)
    {
        var frame = ScrimmageFrame.For(options);
        PlaySlot[] offense = [.. PlayDrill.OffenseForField(options).Slots.OrderBy(static slot => slot.Slot)];
        formation = null;
        if (offense.Length != 11) return null;
        var poses = new CoveragePlayer[22];
        Span<DefenderBinding> defenders = stackalloc DefenderBinding[11];
        for (int i = 0; i < poses.Length; i++)
        {
            bool onOffense = i < 11;
            PlaySlot slot = onOffense ? offense[i] : install.Call.Slots[i - 11];
            Vector3 p = ScrimmageFrame.ClampInsideField(frame.ToWorld(new Vector3(slot.AlignmentMeters, 0)));
            var player = new PlayerSnapshot(new EntityId(i + 1), new PlayerId(i + 1), new TeamId(onOffense ? 1 : 2),
                p, Vector3.Zero, 0);
            poses[i] = new CoveragePlayer(player, 1);
            if (!onOffense) defenders[i - 11] = new DefenderBinding(player.EntityId, 1);
        }

        formation = BindFormation(install, options, poses, offense, defenders, out SnapGeometry snap);
        Distribution? distribution = formation?.Distribution;
        CoverageCheck? check = install.Document.Checks.FirstOrDefault(c => c.Distribution == distribution);
        if (formation is null || check is null) return null;

        var field = new CoverageField(install.Document, snap, formation.Call);
        var slots = ImmutableArray.CreateBuilder<PlaySlot>(11);
        var assignments = ImmutableArray.CreateBuilder<PlayAssignment>(11);
        foreach (DefenderAssignment authored in check.Assignments)
        {
            int slot = authored.Slot;
            int? receiver = authored.Job is ManJob man
                ? formation.Receivers[formation.Distribution.Index(man.Target)].Player : null;
            Vector2? target = receiver is { } index ? poses[index].Position : null;
            Vector2 point = Separate(InitialSpot(field, authored.Job, slot, target), slots, frame, field);
            Vector2 local = Planar(frame.ToPlay(new Vector3(point, 0)));
            slots.Add(install.Call.Slots[slot] with { AlignmentMeters = local });
            PlayAssignment assignment = ProjectAssignment(authored.Job, field, slot, point, receiver);
            assignments.Add(assignment with { ZoneCenter = Planar(frame.ToPlay(new Vector3(assignment.ZoneCenter, 0))) });
        }
        return install.Call with { Slots = slots.MoveToImmutable(), Assignments = assignments.MoveToImmutable() };
    }

    private static Vector2 Separate(Vector2 point, ImmutableArray<PlaySlot>.Builder slots, ScrimmageFrame frame, CoverageField field)
    {
        const float separation = DefensiveStrength.MinimumDefenderSpacingMeters;
        for (int attempt = 0; attempt < 11; attempt++)
        {
            bool crowded = false;
            foreach (PlaySlot slot in slots)
            {
                Vector2 at = Planar(frame.ToWorld(new Vector3(slot.AlignmentMeters, 0)));
                if (Vector2.DistanceSquared(at, point) >= separation * separation) continue;
                crowded = true;
                break;
            }
            if (!crowded) break;
            point = field.Clamp(field.AtDepth(field.Depth(point) + 1, point.Y));
        }
        return point;
    }

    private static Vector2 InitialSpot(CoverageField field, Job job, int slot, Vector2? target) => job switch
    {
        RushLane rush => field.AtDepth(slot < 4 ? 0.9f : 3.5f, field.Landmark(rush.Path[0], false).Y),
        ZoneJob zone => field.ZoneSpot(zone),
        SpyJob spy => field.Landmark(spy.Landmark, true),
        ManJob man when target is { } point => field.Clamp(field.AtDepth(
            MathF.Max(0.8f, field.Depth(point) + (float)man.CushionMeters), point.Y)),
        _ => field.AtDepth(slot is 6 or 7 ? 4 : 5, slot switch
        {
            4 => 4, 5 => -3, 6 => 15, 7 => -15, 8 => -7, 9 => 2, _ => -6
        })
    };

    private static PlayAssignment ProjectAssignment(Job job, CoverageField field, int slot, Vector2 spot, int? target) =>
        job switch
        {
            RushLane rush => new PlayAssignment(slot, AssignmentKind.Rush, ZoneCenter: field.Landmark(rush.Path[0], false)),
            SpyJob => new PlayAssignment(slot, AssignmentKind.Contain, ZoneCenter: spot),
            ManJob when target.HasValue => new PlayAssignment(slot, AssignmentKind.ManCover,
                TargetSlot: target.Value, ZoneCenter: spot, DepthMeters: Math.Clamp(field.Depth(spot), 0, 40)),
            _ => new PlayAssignment(slot, AssignmentKind.ZoneCover,
                ZoneCenter: spot, DepthMeters: Math.Clamp(field.Depth(spot), 0, 40))
        };

    private static Vector2 Planar(Vector3 point) => new(point.X, point.Y);
}
