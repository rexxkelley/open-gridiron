// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using OpenGridiron.Contracts;
using OpenGridiron.Simulation.Kernel;
using OpenGridiron.Simulation.Kicking;
using OpenGridiron.Simulation.Rules;
using OpenGridiron.Simulation.Teams;
using FieldPosition = System.Numerics.Vector3;

namespace OpenGridiron.Client;

/// <summary>
/// Live kicks in the lab, played by the same authority the game uses: <c>--kick kickoff|onside|punt|fg|xp</c> with
/// <c>--moment snap|strike|flight|signal|catch|muff|ground|tackle|end</c>, <c>--focus kicker|holder|snapper|returner|blocker</c>,
/// <c>--power</c>, <c>--aim</c> and <c>--loft</c> (radians), <c>--yards</c> from the kicking team's goal line, <c>--foot left</c>,
/// <c>--snap</c>, <c>--muff yes|no</c>, <c>--return left|middle|right|faircatch</c> and <c>--rush</c> (metres a second the
/// men coming for it run). Seeds are tried in turn until one has the moment.
/// </summary>
internal sealed record KickLab(KickKind Kind, string Moment, string Focus, float Power, float Aim, float Loft, float Yards,
    bool LeftFoot, SnapKind? Snap, bool? Muff, ReturnVariant? Return, float? Rush)
{
    private const int HoldTicks = 150;

    public static KickLab? Parse(Func<string, string?> option)
    {
        if (option("--kick") is not { } name)
        {
            return null;
        }

        KickKind kind = name switch
        {
            "onside" => KickKind.OnsideKick,
            "punt" => KickKind.Punt,
            "fg" => KickKind.FieldGoal,
            "xp" => KickKind.ExtraPoint,
            _ => KickKind.Kickoff
        };
        float Number(string key, float otherwise) => float.TryParse(option(key), CultureInfo.InvariantCulture, out float value) ? value : otherwise;
        (float power, float loft, float yards) = kind switch
        {
            KickKind.Punt => (0.84f, 0.92f, 32f),
            KickKind.FieldGoal => (0.95f, 0.60f, 72f),
            KickKind.ExtraPoint => (0.85f, 0.62f, 85f),
            KickKind.OnsideKick => (0.40f, 0.15f, 35f),
            _ => (0.82f, 0.76f, 35f)
        };
        return new KickLab(kind, option("--moment") ?? "strike", option("--focus") ?? (option("--moment") is "catch" or "signal" or "muff" or "ground" or "pickup" or "flight" or "tackle" or "down" or "Juke" or "Spin" or "StiffArm" or "Truck" or "Hurdle" or "Dive" ? "returner" : "kicker"),
            Number("--power", power), Number("--aim", 0f), Number("--loft", loft), Number("--yards", yards), option("--foot") == "left",
            Enum.TryParse(option("--snap"), ignoreCase: true, out SnapKind snap) ? snap : null,
            option("--muff") is { } muff ? muff == "yes" : null,
            Enum.TryParse(option("--return"), ignoreCase: true, out ReturnVariant call) ? call : null,
            option("--rush") is not null ? Number("--rush", 8f) : null);
    }

    public IEnumerable<TackleLabTape> Tapes(int count, int seed)
    {
        for (int i = 0, made = 0; made < count && i < 400; i++)
        {
            if (Tape((ulong)(seed + i)) is { } tape)
            {
                made++;
                yield return tape;
            }
        }
    }

    private KickLiveStart Start(ulong seed)
    {
        TeamCatalog teams = TeamCatalog.LoadDefaultTeams();
        int pair = (int)(seed % (ulong)teams.Teams.Length);
        TeamDefinition kicking = teams.Teams[pair], receiving = teams.Teams[(pair + 1) % teams.Teams.Length];
        kicking = kicking with
        {
            Roster = [.. kicking.Roster.Select(player => player with
            {
                LeftFooted = player.Kicker is not null && LeftFoot,
                // Nobody stops a rush this was asked for.
                Contact = Rush is null ? player.Contact : player.Contact with { BlockTechnique = 0.05f, Strength = 0.1f }
            })]
        };
        if (Rush is { } speed)
        {
            receiving = receiving with
            {
                Roster = [.. receiving.Roster.Select(player => player with
                {
                    Physical = new PlayerPhysicalProperties(player.Physical.MassKilograms, speed, speed + 1f, MathF.Max(12f, 3f * speed), MathF.Max(12f, 3f * speed), 9f, player.Physical.HeightMeters),
                    Contact = player.Contact with { ShedTechnique = 0.95f, Strength = 0.95f }
                })]
            };
        }

        float yard = (float)FootballUnits.MetersPerYard, line = (Yards - 50f) * yard;
        float spot = line - yard * (Kind == KickKind.Punt ? 14 : Kind is KickKind.FieldGoal or KickKind.ExtraPoint ? 7 : 0);
        return new KickLiveStart(new MatchId(1), Kind, TeamSide.Home, kicking, receiving, 1, spot, line,
            new KickIntent(Kind, Power, Aim, Loft), RulesetCatalog.Pro2025, seed * 31 + 7, 0, ReturnCall: Return)
        {
            SkilledMovement = true, Snap = Snap, Muff = Muff
        };
    }

    private TackleLabTape? Tape(ulong seed)
    {
        KickLiveStart start = Start(seed);
        using var play = new LiveKickPlay(start);
        var kicks = new List<KickLiveSnapshot> { play.Snapshot };
        while (!play.Complete)
        {
            play.Advance();
            kicks.Add(play.Snapshot);
        }

        int at = Moment switch
        {
            "snap" => 0,
            "strike" => kicks.FindIndex(static now => now.Phase != KickLivePhase.Setup),
            "flight" => kicks.FindIndex(static now => now is { Ball.InFlight: true, Fielding.TicksToBall: < 100 }),
            "signal" => kicks.FindIndex(static now => now.Fielding?.SignalTick is not null),
            "catch" => kicks.FindIndex(now => now.Phase == KickLivePhase.Return || now.Outcome?.ResultKind == KickResultKind.FairCatch),
            "muff" => kicks.FindIndex(static now => now.Fielding?.MuffedTick is not null),
            "ground" => kicks.FindIndex(static now => now is { Phase: KickLivePhase.Flight, Ball.InFlight: false }),
            "pickup" => kicks.FindIndex(now => now.Ball.Carrier is not null && now.Fielding?.Plan == KickFieldingPlan.PickUp),
            "block" => kicks[^1].Operation?.BlockedBy is null ? -1 : kicks.FindIndex(static now => now.Phase != KickLivePhase.Setup),
            "abort" => kicks[^1].Operation is { DropTick: > 0, BlockedBy: not null } && kicks[^2].Phase == KickLivePhase.Setup ? kicks.Count - 1 : -1,
            "down" => kicks[^1].Players.Contact?.Diagnostics?.LastTackleOutcome == TackleOutcome.Completed ? kicks.Count - 1 : -1,
            _ when Enum.TryParse(Moment, out ContactActionKind move) => kicks.FindIndex(now =>
                now.Players.Contact?.CarrierMove is { } made && made.Move == move && made.StartedTick == now.Players.Tick),
            "tackle" => kicks.FindIndex(static now => now.Players.Contact?.Diagnostics?.LastTackler is not null),
            _ => kicks.Count - 1
        };
        if (at < 0)
        {
            return null;
        }

        var playback = new KickPlayback();
        MatchSnapshot initial = playback.Read(kicks[0]).Snapshot;
        var steps = new List<StepResult>();
        for (int i = 1; i < kicks.Count; i++)
        {
            steps.Add(playback.Read(kicks[i]));
        }

        for (int i = 0; i < HoldTicks; i++)
        {
            kicks.Add(kicks[^1]);
            steps.Add(playback.Read(kicks[^1]));
        }

        KickLiveSnapshot moment = kicks[at];
        KickOperationSnapshot operation = moment.Operation!;
        PlayerId? focus = Focus switch
        {
            "holder" => operation.Holder,
            "snapper" => operation.Snapper,
            "returner" => moment.Fielding?.Returner ?? kicks.Select(static now => now.Fielding?.Returner).FirstOrDefault(static id => id is not null),
            "blocker" => kicks[^1].Operation!.BlockedBy,
            "carrier" => steps[Math.Max(0, at - 1)].Snapshot.Passing?.Ball.Owner,
            _ => operation.Kicker
        };
        if (focus is not { } man)
        {
            return null;
        }

        PlayerSnapshot self = moment.Players.Players.First(player => player.PlayerId == man);
        PlayerId other = moment.Players.Players.Where(player => player.TeamId != self.TeamId)
            .MinBy(player => FieldPosition.DistanceSquared(player.PositionMeters, self.PositionMeters))!.PlayerId;
        var profiles = new Dictionary<PlayerId, ContactPresentationProfile>();
        var physical = new Dictionary<PlayerId, PlayerPhysicalProperties>();
        foreach (PlayerSnapshot player in initial.Players)
        {
            RosterPlayerDefinition? row = (player.TeamId.Value == 1 ? start.KickingTeamDefinition : start.ReceivingTeamDefinition)
                .Roster.FirstOrDefault(row => row.PlayerId == player.PlayerId);
            physical[player.PlayerId] = row?.Physical ?? LocomotionProfiles.WideReceiver;
            profiles[player.PlayerId] = new ContactPresentationProfile(row is null ? "S" : PlayVisuals.RoleLabel(row.PrimaryRole),
                physical[player.PlayerId].HeightMeters, 0.31f, physical[player.PlayerId].MassKilograms);
        }

        int down = steps.FindIndex(static step => step.Events.Any(static e => e.Kind == SimulationEventKind.CarrierDowned));
        return new TackleLabTape
        {
            Name = FormattableString.Invariant($"{Kind}-{Moment}-{seed}"),
            Initial = initial,
            Kicks = kicks,
            Steps = steps,
            Configuration = new SimulationConfiguration(SimulationConfiguration.CurrentSchemaVersion, 60, FieldDimensions.Reference,
                SimulationConfiguration.DefaultPracticeRunoffMeters),
            Profiles = profiles,
            Physical = physical,
            Carrier = man,
            Tackler = other,
            AttemptStep = Math.Max(0, at - 1),
            DownStep = down
        };
    }
}
