// SPDX-License-Identifier: Apache-2.0

using System.Collections.Immutable;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using OpenGridiron.Simulation.Intelligence;
using OpenGridiron.Simulation.Kernel;

[assembly: InternalsVisibleTo("OpenGridiron.Tests")]

namespace OpenGridiron.Cli;

internal static class GoldenJson
{
    internal static JsonSerializerOptions Compact { get; } = Create(indented: false);
    internal static JsonSerializerOptions Indented { get; } = Create(indented: true);

    internal static string Bits(float value) => BitConverter.SingleToUInt32Bits(value).ToString("x8", CultureInfo.InvariantCulture);
    internal static string Bits(double value) => BitConverter.DoubleToUInt64Bits(value).ToString("x16", CultureInfo.InvariantCulture);

    private static JsonSerializerOptions Create(bool indented)
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            IncludeFields = true,
            WriteIndented = indented,
            NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { AddBits } },
            Converters =
            {
                new JsonStringEnumConverter(allowIntegerValues: false),
                new FloatArrayConverter(),
                new MathCallConverter()
            }
        };
        options.MakeReadOnly();
        return options;
    }

    private static void AddBits(JsonTypeInfo info)
    {
        if (info.Kind != JsonTypeInfoKind.Object)
        {
            return;
        }

        bool componentsOnly = info.Type == typeof(Vector2) || info.Type == typeof(Vector3) ||
            info.Type == typeof(Vector4) || info.Type == typeof(Quaternion) || info.Type == typeof(Matrix4x4);
        var properties = info.Properties.ToArray();
        info.Properties.Clear();
        foreach (JsonPropertyInfo property in properties)
        {
            // Contact is emitted separately as latent.contact, including for a play runner.
            if ((componentsOnly && property.AttributeProvider is not FieldInfo) ||
                (info.Type == typeof(PlayState) && property.Name is "contact" or "committedSnapshot"))
            {
                continue;
            }

            info.Properties.Add(property);
            Type type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (property.Get is not { } getter || (type != typeof(float) && type != typeof(double)))
            {
                continue;
            }

            JsonPropertyInfo bits = info.CreateJsonPropertyInfo(typeof(string), property.Name + "b");
            bits.Get = instance => getter(instance) switch
            {
                float single => Bits(single),
                double wide => Bits(wide),
                _ => null
            };
            bits.ShouldSerialize = (instance, value) =>
                property.ShouldSerialize?.Invoke(instance, getter(instance)) ?? true;
            info.Properties.Add(bits);
        }
    }

    private sealed class MathCallConverter : JsonConverter<MathCall>
    {
        public override MathCall Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, MathCall value, JsonSerializerOptions options)
        {
            string format = value.Width == MathWidth.F32 ? "x8" : "x16";
            writer.WriteStartArray();
            writer.WriteNumberValue((byte)value.Stage);
            writer.WriteNumberValue((byte)value.Function);
            writer.WriteNumberValue((byte)value.Width);
            WriteBits(writer, value.Arg0Bits, format);
            if (value.Arg1Bits is { } arg1)
            {
                WriteBits(writer, arg1, format);
            }
            else
            {
                writer.WriteNullValue();
            }
            WriteBits(writer, value.ResultBits, format);
            writer.WriteEndArray();
        }

        private static void WriteBits(Utf8JsonWriter writer, ulong bits, string format)
        {
            Span<char> buffer = stackalloc char[16];
            _ = bits.TryFormat(buffer, out int length, format, CultureInfo.InvariantCulture);
            writer.WriteStringValue(buffer[..length]);
        }
    }

    private sealed class FloatArrayConverter : JsonConverter<ImmutableArray<float>>
    {
        public override ImmutableArray<float> Read(ref Utf8JsonReader reader, Type typeToConvert,
            JsonSerializerOptions options) => throw new NotSupportedException();

        public override void Write(Utf8JsonWriter writer, ImmutableArray<float> value, JsonSerializerOptions options)
        {
            writer.WriteStartArray();
            if (!value.IsDefault)
            {
                foreach (float item in value)
                {
                    JsonSerializer.Serialize(writer, new { value = item }, options);
                }
            }
            writer.WriteEndArray();
        }
    }
}
