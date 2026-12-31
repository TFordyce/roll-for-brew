using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using RollForBrew.Domain.Resolver;

namespace RollForBrew.Domain.Protocols;

/// <summary>Typed internal payloads serialized into <c>spell_casts.cast_inputs</c> and
/// <c>spell_active_effects.effect_params</c> at the snapshot/write seam. Wire keys are
/// snake_case and byte-compatible with existing Postgres jsonb rows and golden fixtures.</summary>

public sealed record RollTransformPayload(
    string Kind,
    int Order,
    IReadOnlyList<RollTransformPlayer>? Players = null,
    string? Op = null,
    bool? Cancelled = null,
    RollTransformCondition? Condition = null,
    IReadOnlyList<int>? Dice = null,
    int? Die = null,
    int? Sign = null,
    int? Rolled = null);

public sealed record RollTransformPlayer(
    string PlayerId,
    decimal? Before,
    decimal? After,
    bool? Warded = null,
    decimal? WouldBeAfter = null,
    string? WardCastId = null,
    string? WardCardName = null);

public sealed record RollTransformCondition(
    int FirstDie,
    string? Branch,
    int AdvantageAtOrAbove,
    int DisadvantageAtOrBelow);

/// <summary>Which end of a <c>roll_swap</c> the players tied for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<SwapEnd>))]
public enum SwapEnd
{
    [JsonStringEnumMemberName("high")] High,
    [JsonStringEnumMemberName("low")] Low,
}

/// <summary>Marks a Layer as a Swap Roll-off (#707).</summary>
public sealed record SwapRolloffLayer(SwapEnd End, int Layer);

public sealed record SwapRolloffInputs(IReadOnlyList<SwapRolloffLayer> SwapRolloffs);

/// <summary>A Swap Roll-off as its Trace step reports it.</summary>
public sealed record SwapRolloffTrace(SwapEnd End, int Layer, IReadOnlyList<CardRolloffRoll> Rolls);

public sealed record CardRolloffRoll(string PlayerId, int Value);

/// <summary>What the players in a Tea-Maker Roll-off tied for.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<OverridePick>))]
public enum OverridePick
{
    [JsonStringEnumMemberName("roll")] Roll,
    [JsonStringEnumMemberName("modifier")] Modifier,

    /// <summary>Lowest roller, for Broken Biscuit's bonus (#716).</summary>
    [JsonStringEnumMemberName("bonus")] Bonus,

    /// <summary>Lowest roller, for who chooses under Tea Party Revolt (#717).</summary>
    [JsonStringEnumMemberName("chooser")] Chooser,

    /// <summary>Rolled Inscribed Saucer's number (#725).</summary>
    [JsonStringEnumMemberName("number")] Number,

    /// <summary>Highest modifier, for who loses it under Wild Brew Surge's 5 (#725).</summary>
    [JsonStringEnumMemberName("swap_highest")] SwapHighest,

    /// <summary>Lowest modifier, for who is given the highest under Wild Brew Surge's 5 (#725).</summary>
    [JsonStringEnumMemberName("swap_lowest")] SwapLowest,
}

/// <summary>Marks a Layer as a Tea-Maker Roll-off (#709).</summary>
public sealed record TeaMakerRolloffLayer(OverridePick Pick, int Layer);

public sealed record TeaMakerRolloffInputs(IReadOnlyList<TeaMakerRolloffLayer> TeaMakerRolloffs);

/// <summary>A Tea-Maker Roll-off as its Trace step reports it.</summary>
public sealed record TeaMakerRolloffTrace(OverridePick Pick, int Layer, IReadOnlyList<CardRolloffRoll> Rolls);

/// <summary>Stamped on a Tea Party Revolt cast once the dice are final: who chooses, and since when.</summary>
public sealed record RevoltPickInputs(string RevoltPicker, DateTimeOffset RevoltPickSince);

public sealed record WardBlockMarker(
    Guid WardBlockedBy,
    string WardCardName,
    string WardTarget,
    decimal? WouldBeBefore,
    decimal? WouldBeAfter);

public sealed record BackfirePayload(
    IReadOnlyList<BackfireTransform>? Transforms = null,
    IReadOnlyDictionary<string, int>? DiceRolls = null);

public sealed record BackfireTransform(
    string Kind,
    int Order,
    IReadOnlyList<int>? ExtraDice = null);

public sealed record CopyInputsPayload(
    IReadOnlyDictionary<string, CopyCastInput> ByCast);

public sealed record CopyCastInput(
    int? DcD20 = null,
    int? Dc = null,
    int? DiceRoll = null,
    RollTransformPayload? RollTransform = null);

public sealed record CompelledEntry(
    string PlayerId,
    Guid CardInstanceId,
    string CastingTime);

public sealed record CompelledSetPayload(
    IReadOnlyList<CompelledEntry> Compelled);

public sealed record CompelledByInputs(Guid CompelledBy);

// ---- Casting effect_params payloads (SpellCasting / ReactionCasting / SpellDice)

public sealed record PairTransformParams(string Op);

public sealed record SetModifierParams(int Value);

public sealed record DeltaModifierParams(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? Delta);

public sealed record PerRoundTransferParams(int PerRoundDelta, string Direction);

public sealed record DeclaredNumberParams(int Number);

public sealed record TeaMakerOverrideParams(string Mode);

public sealed record WildDispatchParams(
    int? Branch = null,
    int? Delta = null,
    string? SwappedWith = null,
    IReadOnlyList<string>? Swapped = null,
    IReadOnlyList<string>? Highest = null,
    IReadOnlyList<string>? Lowest = null);

public sealed record DispelEffectParams(Guid EndedEffectId);

public sealed record DiceSpecParams(string Dice);

// ---- Casting cast_inputs payloads (SpellCasting / ReactionCasting / ActiveEffectPersistence / SpellDice)

public sealed record PairTransformInputs(IReadOnlyList<string> Pair);

/// <summary>Players a flip or a swap for the whole table leaves out, because they turned it back.</summary>
public sealed record SparedInputs(IReadOnlyList<string> Spared);

public sealed record SourceModifierInputs(
    int SourceModifier,
    Guid? WardBlockedBy = null,
    string? WardCardName = null,
    string? WardTarget = null,
    decimal? WouldBeBefore = null,
    decimal? WouldBeAfter = null)
{
    public SourceModifierInputs WithWardBlock(WardBlockMarker? marker) => marker is null ? this : this with
    {
        WardBlockedBy = marker.WardBlockedBy,
        WardCardName = marker.WardCardName,
        WardTarget = marker.WardTarget,
        WouldBeBefore = marker.WouldBeBefore,
        WouldBeAfter = marker.WouldBeAfter,
    };
}

public sealed record StolenModifierInputs(
    int StolenAmount,
    Guid? WardBlockedBy = null,
    string? WardCardName = null,
    string? WardTarget = null,
    decimal? WouldBeBefore = null,
    decimal? WouldBeAfter = null)
{
    public StolenModifierInputs WithWardBlock(WardBlockMarker? marker) => marker is null ? this : this with
    {
        WardBlockedBy = marker.WardBlockedBy,
        WardCardName = marker.WardCardName,
        WardTarget = marker.WardTarget,
        WouldBeBefore = marker.WouldBeBefore,
        WouldBeAfter = marker.WouldBeAfter,
    };
}

public sealed record ModifierSwapInputs(
    int CasterModifier,
    int TargetModifier,
    Guid? WardBlockedBy = null,
    string? WardCardName = null,
    string? WardTarget = null,
    decimal? WouldBeBefore = null,
    decimal? WouldBeAfter = null)
{
    public ModifierSwapInputs WithWardBlock(WardBlockMarker? marker) => marker is null ? this : this with
    {
        WardBlockedBy = marker.WardBlockedBy,
        WardCardName = marker.WardCardName,
        WardTarget = marker.WardTarget,
        WouldBeBefore = marker.WouldBeBefore,
        WouldBeAfter = marker.WouldBeAfter,
    };
}

/// <summary>On a change the resolver writes itself: the <c>seq</c> of the card it's for.</summary>
public sealed record PlayedAtInputs(long PlayedAt);

public sealed record WildSwapPairInputs(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? P1Modifier,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] int? P2Modifier);

public sealed record CardHeistInputs(Guid StolenInstanceId);

public sealed record WildDispatchInputs(int Branch);

public sealed record DiceRollInputs(int DiceRoll);

public sealed record InvokedCardInputs(string InvokedCard);

public sealed record SeizeCastInputs(Guid SeizedCastId);

public sealed record CopyInvocationInputs(Guid CopiedCastId, CopyInputsPayload CopyInputs);

public sealed record SpendModifierInputs(int SpendAmount);

public sealed record ContestedNegateInputs(int DcD20, int Dc, BackfirePayload? Backfire = null);

public sealed record CourageTokenSpendInputs(Guid CourageTokenCastId);

public sealed record WardSpec(
    [property: JsonConverter(typeof(StringOrListConverter))] IReadOnlyList<string>? Domain = null,
    [property: JsonConverter(typeof(StringOrListConverter))] IReadOnlyList<string>? Polarity = null,
    bool BlockCopy = false,
    bool BlockEarnedModifier = false,
    bool Undispellable = false)
{
    public bool Matches(string domain, string polarity) =>
        polarity != "neutral"
        && Domain is not null && Domain.Contains(domain, StringComparer.Ordinal)
        && Polarity is not null && Polarity.Contains(polarity, StringComparer.Ordinal);

    public bool Overlaps(WardSpec other) =>
        Domain is not null && other.Domain is not null
        && Polarity is not null && other.Polarity is not null
        && Domain.Any(d => other.Domain.Contains(d, StringComparer.Ordinal))
        && Polarity.Any(p => other.Polarity.Contains(p, StringComparer.Ordinal));
}

/// <summary>Deserializes a jsonb field that may be a single string, an array of strings, or an object's keys.</summary>
internal sealed class StringOrListConverter : JsonConverter<IReadOnlyList<string>?>
{
    public override IReadOnlyList<string>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.Null:
                return null;
            case JsonTokenType.String:
                return reader.GetString() is { } s ? [s] : [];
            case JsonTokenType.StartArray:
                var list = new List<string>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                    if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } item)
                        list.Add(item);
                return list;
            case JsonTokenType.StartObject:
                var keys = new List<string>();
                while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
                {
                    if (reader.TokenType == JsonTokenType.PropertyName)
                    {
                        var k = reader.GetString();
                        reader.Read();
                        reader.Skip();
                        if (k is not null) keys.Add(k);
                    }
                }
                return keys;
            default:
                reader.Skip();
                return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, IReadOnlyList<string>? value, JsonSerializerOptions options)
    {
        if (value is null) { writer.WriteNullValue(); return; }
        writer.WriteStartArray();
        foreach (var s in value) writer.WriteStringValue(s);
        writer.WriteEndArray();
    }
}

/// <summary>Single internal serializer &amp; jsonb accessor replacing Jb.cs and the scattered ad-hoc JSON helpers.</summary>
internal static class DomainJson
{
    public static readonly JsonSerializerOptions Snake = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static readonly JsonElement EmptyObject =
        JsonSerializer.SerializeToElement(new JsonObject(), Snake);

    public static JsonElement ToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, Snake);

    public static JsonElement? ToElement(JsonNode? node) =>
        node is null ? null : JsonDocument.Parse(node.ToJsonString()).RootElement.Clone();

    public static string ToJson<T>(T value) =>
        JsonSerializer.Serialize(value, Snake);

    public static JsonObject ToJsonObject<T>(T value) =>
        JsonSerializer.SerializeToNode(value, Snake)?.AsObject() ?? new JsonObject();

    public static T? Read<T>(this JsonElement? j) =>
        j is { ValueKind: JsonValueKind.Object } e ? e.Deserialize<T>(Snake) : default;

    public static T? Read<T>(this JsonElement? j, string key) =>
        j.Get(key) is { ValueKind: JsonValueKind.Object or JsonValueKind.Array } e ? e.Deserialize<T>(Snake) : default;

    public static bool Has(this JsonElement j, string key) => ((JsonElement?)j).Has(key);
    public static JsonElement? Get(this JsonElement j, string key) => ((JsonElement?)j).Get(key);
    public static string? Text(this JsonElement j, string key) => ((JsonElement?)j).Text(key);
    public static int? Int(this JsonElement j, string key) => ((JsonElement?)j).Int(key);
    public static bool Flag(this JsonElement j, string key) => ((JsonElement?)j).Flag(key);

    public static bool Has(this JsonElement? j, string key) =>
        j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out _);

    public static JsonElement? Get(this JsonElement? j, string key) =>
        j is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(key, out var v) ? v : null;

    public static string? Text(this JsonElement? j, string key)
    {
        if (j.Get(key) is not { } v) return null;
        return v.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => v.GetString(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Number => v.GetDecimal().ToString(CultureInfo.InvariantCulture),
            _ => v.GetRawText(),
        };
    }

    public static decimal? Dec(this JsonElement? j, string key) =>
        j.Get(key) is { ValueKind: JsonValueKind.Number } v ? v.GetDecimal()
        : j.Text(key) is { } t && decimal.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;

    public static int? Int(this JsonElement? j, string key) =>
        j.Dec(key) is { } d ? (int)Math.Round(d, MidpointRounding.AwayFromZero) : null;

    public static bool Flag(this JsonElement? j, string key) => j.Text(key) == "true";

    public static Guid? GuidOf(this JsonElement? j, string key) =>
        Guid.TryParse(j.Text(key), out var g) ? g : null;

    public static IEnumerable<JsonElement> Items(this JsonElement? j) =>
        j is { ValueKind: JsonValueKind.Array } a ? a.EnumerateArray() : [];

    public static string Canon(this JsonElement? j) =>
        j is null ? "null" : TraceJson.Pretty(TraceJson.Convert(j.Value));

    public static readonly IComparer<Guid> UuidOrder = Comparer<Guid>.Create((a, b) =>
        string.CompareOrdinal(a.ToString(), b.ToString()));
}
