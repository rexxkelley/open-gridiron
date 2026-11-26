// SPDX-License-Identifier: Apache-2.0

using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using OpenGridiron.Contracts;

namespace OpenGridiron.Simulation.Kernel;

internal static class KernelCheckpoint
{
    private const uint LegacyMagic = 0x314B474F; // OGK1
    private const uint LocomotionMagic = 0x324B474F; // OGK2
    private const int HeaderSize = sizeof(uint) + 32 + sizeof(long) + 3 * sizeof(ulong) + sizeof(int);
    private const int PlayerSize = 4 * sizeof(int) + 12 * sizeof(float) + sizeof(double);

    internal static byte[] Encode(
        ReplayMetadata metadata, MatchSnapshot snapshot, PlayerInitialization[] roster, RandomStreamState randomState)
    {
        bool locomotion = metadata.BackendId == MatchRunner.LocomotionBackendId;
        int playerSize = locomotion ? PlayerSize + 2 * sizeof(float) : PlayerSize;
        var bytes = new byte[checked(HeaderSize + playerSize * roster.Length)];
        using var stream = new MemoryStream(bytes, writable: true);
        using var writer = new BinaryWriter(stream);
        writer.Write(locomotion ? LocomotionMagic : LegacyMagic);
        writer.Write(MetadataDigest(metadata));
        writer.Write(snapshot.Tick.Value);
        writer.Write(randomState.Outcomes);
        writer.Write(randomState.Intelligence);
        writer.Write(randomState.WorldGeneration);
        writer.Write(roster.Length);
        for (int i = 0; i < roster.Length; i++)
        {
            PlayerSnapshot pose = snapshot.Players[i];
            writer.Write(pose.EntityId.Value);
            writer.Write(pose.PlayerId.Value);
            writer.Write(pose.TeamId.Value);
            writer.Write(roster[i].ControllerId?.Value ?? 0);
            WriteVector(writer, pose.PositionMeters);
            WriteVector(writer, pose.VelocityMetersPerSecond);
            writer.Write(pose.HeadingRadians);

            PlayerPhysicalProperties physical = roster[i].PhysicalProperties;
            writer.Write(physical.MassKilograms);
            writer.Write(physical.MaxSpeedMetersPerSecond);
            writer.Write(physical.MaxSprintSpeedMetersPerSecond);
            writer.Write(physical.AccelerationMetersPerSecondSquared);
            writer.Write(physical.BrakingMetersPerSecondSquared);
            writer.Write(physical.TurnRateRadiansPerSecond);
            if (locomotion)
            {
                writer.Write(physical.HeightMeters);
                writer.Write(physical.GroundTraction);
            }
        }

        return bytes;
    }

    internal static (SimulationTick Tick, PlayerInitialization[] Players, RandomStreamState RandomState) Decode(
        ReplayMetadata metadata, ReadOnlySpan<byte> bytes)
    {
        bool locomotion = metadata.BackendId == MatchRunner.LocomotionBackendId;
        uint magic = locomotion ? LocomotionMagic : LegacyMagic;
        int playerSize = locomotion ? PlayerSize + 2 * sizeof(float) : PlayerSize;
        if (bytes.Length < HeaderSize || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != magic)
        {
            throw new InvalidDataException("Unsupported or truncated kernel checkpoint header.");
        }

        if (!bytes.Slice(sizeof(uint), 32).SequenceEqual(MetadataDigest(metadata)))
        {
            throw new InvalidDataException("Kernel checkpoint metadata does not match.");
        }

        var reader = new CheckpointReader(bytes[(sizeof(uint) + 32)..]);
        long tickValue = reader.ReadInt64();
        var randomState = new RandomStreamState(reader.ReadUInt64(), reader.ReadUInt64(), reader.ReadUInt64());
        int count = reader.ReadInt32();
        if (tickValue < 0 || count < 0 || (long)playerSize * count != bytes.Length - HeaderSize)
        {
            throw new InvalidDataException("Invalid kernel checkpoint tick, roster size or length.");
        }

        DeterministicSeeds seeds = metadata.Seeds;
        bool validWorldState = randomState.WorldGeneration == seeds.WorldGeneration ||
            (count <= MatchRunner.MaximumDrillPlayers &&
                randomState.WorldGeneration == SplitMix64.StateAfter(seeds.WorldGeneration, 2UL * (ulong)count));
        if (randomState.Outcomes != seeds.Outcomes || randomState.Intelligence != seeds.Intelligence || !validWorldState)
        {
            throw new InvalidDataException("Kernel checkpoint contains an invalid M0-04 random stream state.");
        }

        var players = new PlayerInitialization[count];
        var entityIds = new HashSet<EntityId>();
        int lastPlayerId = 0;
        try
        {
            for (int i = 0; i < players.Length; i++)
            {
                var entity = new EntityId(reader.ReadInt32());
                var player = new PlayerId(reader.ReadInt32());
                var team = new TeamId(reader.ReadInt32());
                int controller = reader.ReadInt32();
                Vector3 position = reader.ReadVector();
                Vector3 velocity = reader.ReadVector();
                long headingBits = reader.ReadInt64();
                if (player.Value <= lastPlayerId || !entityIds.Add(entity) || headingBits == long.MinValue)
                {
                    throw new InvalidDataException("Kernel checkpoint contains noncanonical player state.");
                }

                lastPlayerId = player.Value;
                var pose = new PlayerSnapshot(entity, player, team, position, velocity, BitConverter.Int64BitsToDouble(headingBits));
                var physical = new PlayerPhysicalProperties(
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                    locomotion ? reader.ReadSingle() : PlayerPhysicalProperties.DefaultHeightMeters,
                    locomotion ? reader.ReadSingle() : PlayerPhysicalProperties.DefaultGroundTraction);
                players[i] = new PlayerInitialization(pose, physical, controller == 0 ? null : new ControllerId(controller));
            }
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException("Kernel checkpoint contains invalid player state.", exception);
        }

        return (new SimulationTick(tickValue), players, randomState);
    }

    private static byte[] MetadataDigest(ReplayMetadata metadata)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        writer.Write(metadata.ContractVersion);
        writer.Write(metadata.MatchId.Value);
        writer.Write(metadata.Configuration.SchemaVersion);
        writer.Write(metadata.Configuration.TickRateHz);
        writer.Write(metadata.Configuration.Field.GoalLineDistanceMeters);
        writer.Write(metadata.Configuration.Field.EndZoneDepthMeters);
        writer.Write(metadata.Configuration.Field.WidthMeters);
        if (metadata.BackendId == MatchRunner.LocomotionBackendId)
        {
            writer.Write(metadata.Configuration.PracticeRunoffMeters);
        }
        WriteOrdinalString(writer, metadata.ContentSha256);
        WriteOrdinalString(writer, metadata.RulesId);
        WriteOrdinalString(writer, metadata.BackendId);
        WriteOrdinalString(writer, metadata.BuildId);
        WriteOrdinalString(writer, metadata.EnvironmentId);
        WriteOrdinalString(writer, metadata.RandomAlgorithmId);
        writer.Write(metadata.Seeds.Outcomes);
        writer.Write(metadata.Seeds.Intelligence);
        writer.Write(metadata.Seeds.WorldGeneration);
        return SHA256.HashData(stream.GetBuffer().AsSpan(0, checked((int)stream.Length)));
    }

    private static void WriteOrdinalString(BinaryWriter writer, string value)
    {
        writer.Write(value.Length);
        foreach (char codeUnit in value)
        {
            writer.Write((ushort)codeUnit);
        }
    }

    private static void WriteVector(BinaryWriter writer, Vector3 vector)
    {
        writer.Write(vector.X);
        writer.Write(vector.Y);
        writer.Write(vector.Z);
    }

    private ref struct CheckpointReader(ReadOnlySpan<byte> remaining)
    {
        private ReadOnlySpan<byte> _remaining = remaining;

        internal int ReadInt32() => BinaryPrimitives.ReadInt32LittleEndian(Take(sizeof(int)));
        internal long ReadInt64() => BinaryPrimitives.ReadInt64LittleEndian(Take(sizeof(long)));
        internal ulong ReadUInt64() => BinaryPrimitives.ReadUInt64LittleEndian(Take(sizeof(ulong)));
        internal float ReadSingle() => BinaryPrimitives.ReadSingleLittleEndian(Take(sizeof(float)));
        internal Vector3 ReadVector() => new(ReadSingle(), ReadSingle(), ReadSingle());

        private ReadOnlySpan<byte> Take(int count)
        {
            ReadOnlySpan<byte> value = _remaining[..count];
            _remaining = _remaining[count..];
            return value;
        }
    }
}
