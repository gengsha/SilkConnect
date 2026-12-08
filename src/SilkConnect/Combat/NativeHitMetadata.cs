#if WITH_SSMP
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace SilkConnect.Combat;

// Preserve the selected runtime's scalar hit contract without serializing Unity
// object references. Tool assets are resolved by native stable name on receipt.
internal static class NativeHitMetadata
{
    private sealed class ScalarField
    {
        internal readonly FieldInfo Field;
        internal readonly Type Type;
        internal readonly bool NullableField;
        internal readonly long EnumMask;

        internal ScalarField(FieldInfo field)
        {
            Field = field;
            var underlying = Nullable.GetUnderlyingType(field.FieldType);
            Type = underlying ?? field.FieldType;
            NullableField = underlying != null;
            if (Type.IsEnum) foreach (var item in Enum.GetValues(Type)) EnumMask |= Convert.ToInt64(item);
        }

        internal object? Read(JToken token)
        {
            if (token.Type == JTokenType.Null) return null;
            if (Type == typeof(bool)) return token.Value<bool>();
            if (Type == typeof(float)) return token.Value<float>();
            if (Type == typeof(int)) return token.Value<int>();
            return Enum.ToObject(Type, token.Value<long>());
        }

        internal JToken Write(object? value)
        {
            if (value == null) return JValue.CreateNull();
            return Type.IsEnum ? new JValue(Convert.ToInt64(value)) : new JValue(value);
        }
    }
    private static readonly ScalarField[] Fields = typeof(HitInstance).GetFields(BindingFlags.Instance | BindingFlags.Public)
        .Where(field => Scalar(Nullable.GetUnderlyingType(field.FieldType) ?? field.FieldType))
        .Select(field => new ScalarField(field)).ToArray();
    private static readonly HashSet<string> ScalarNames = new(Fields.Select(field => field.Field.Name), StringComparer.Ordinal);
    private static readonly HashSet<string> AssetFields = new(StringComparer.Ordinal) { "Tool", "Imbuement", "SlashEffects" };
    private static readonly Dictionary<string, NailImbuementConfig?> imbuements = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, GameObject?> effects = new(StringComparer.Ordinal);
    private static float nextAssetRescan;
    private static T? Asset<T>(string name, Dictionary<string, T?> cache) where T : UnityEngine.Object
    {
        if (name.Length == 0) return null;
        if (cache.TryGetValue(name, out var found))
        {
            if (found != null || Time.unscaledTime < nextAssetRescan) return found;
        }
        nextAssetRescan = Time.unscaledTime + 5f;
        T? match = null;
        foreach (var item in Resources.FindObjectsOfTypeAll<T>())
        {
            if (item == null || item.name != name) continue;
            if (item is GameObject go && go.scene.IsValid()) continue;
            match = item;
            break;
        }
        return cache[name] = match;
    }
    private static bool Scalar(Type type) => type.IsEnum || type == typeof(bool) || type == typeof(int) || type == typeof(float);
    private static JObject Parse(string data)
    {
        using var text = new StringReader(data);
        using var reader = new JsonTextReader(text) { MaxDepth = 3, DateParseHandling = DateParseHandling.None };
        var value = JObject.Load(reader, new JsonLoadSettings { DuplicatePropertyNameHandling = DuplicatePropertyNameHandling.Error });
        if (reader.Read()) throw new JsonReaderException("Trailing hit metadata.");
        return value;
    }
    internal static bool Valid(CombatPacket packet) => packet.HitData.Length == 0 || TryParseValid(packet, out _);

    private static bool TryParseValid(CombatPacket packet, out JObject state)
    {
        state = null!;
        if (packet.HitData.Length > 8192) return false;
        try
        {
            state = Parse(packet.HitData);
            foreach (var property in state.Properties())
                if (!AssetFields.Contains(property.Name) && !ScalarNames.Contains(property.Name)) return false;
            foreach (var field in Fields)
            {
                if (!state.TryGetValue(field.Field.Name, out var token)) return false;
                var type = field.Type;
                if (token.Type == JTokenType.Null)
                {
                    if (!field.NullableField) return false;
                    continue;
                }
                if (type == typeof(bool)) { if (token.Type != JTokenType.Boolean) return false; }
                else if (type == typeof(float))
                {
                    if (token.Type is not (JTokenType.Float or JTokenType.Integer)) return false;
                    double value = token.Value<double>();
                    if (double.IsNaN(value) || double.IsInfinity(value) || Math.Abs(value) > 100000) return false;
                }
                else
                {
                    if (token.Type != JTokenType.Integer) return false;
                    long value = token.Value<long>();
                    if (value < -100000 || value > 100000) return false;
                    if (type.IsEnum && (value & ~field.EnumMask) != 0) return false;
                }
            }
            if (state["Imbuement"]?.Type != JTokenType.String || (state.Value<string>("Imbuement")?.Length ?? 0) > 128 ||
                state["SlashEffects"] is not JArray slash || slash.Count > 16 ||
                slash.Any(item => item.Type != JTokenType.String || (item.Value<string>()?.Length ?? 0) > 128)) return false;
            return state["Tool"]?.Type == JTokenType.String && (state.Value<string>("Tool")?.Length ?? 0) <= 128 &&
                state.Value<int>("AttackType") == packet.AttackType && state.Value<int>("SpecialType") == packet.SpecialType &&
                state.Value<byte>("SilkGeneration") == packet.SilkGeneration && state.Value<bool>("IsFirstHit") == packet.FirstHit &&
                state.Value<float>("Direction") == packet.Direction && state.Value<int>("DamageDealt") >= 0 &&
                state.Value<float>("Multiplier") >= 0 &&
                Mathf.RoundToInt(state.Value<int>("DamageDealt") * state.Value<float>("Multiplier")) == packet.Damage;
        }
        catch (Exception error) when (error is JsonException or ArgumentException or OverflowException or FormatException)
        { return false; }
    }
    internal static string Capture(HitInstance hit)
    {
        object boxed = hit;
        var state = new JObject();
        foreach (var field in Fields) state[field.Field.Name] = field.Write(field.Field.GetValue(boxed));
        state["Tool"] = hit.RepresentingTool != null ? hit.RepresentingTool.name : "";
        state["Imbuement"] = hit.NailImbuement != null ? hit.NailImbuement.name : "";
        state["SlashEffects"] = new JArray((hit.SlashEffectOverrides ?? Array.Empty<GameObject>()).Select(item => item != null ? item.name : ""));
        return state.ToString(Newtonsoft.Json.Formatting.None);
    }
    internal static HitInstance Restore(CombatPacket packet, GameObject source)
    {
        object boxed = new HitInstance();
        if (packet.HitData.Length != 0)
        {
            if (!TryParseValid(packet, out var state)) throw new ArgumentException("Invalid native hit metadata.");
            foreach (var field in Fields) field.Field.SetValue(boxed, field.Read(state[field.Field.Name]!));
            var hit = (HitInstance)boxed;
            string tool = state.Value<string>("Tool") ?? "";
            hit.RepresentingTool = tool.Length == 0 ? null : ToolItemManager.GetAllTools().FirstOrDefault(item => item != null && item.name == tool);
            string imbuement = state.Value<string>("Imbuement") ?? "";
            hit.NailImbuement = Asset(imbuement, imbuements);
            if (imbuement.Length != 0 && hit.NailImbuement == null) throw new ArgumentException("Native imbuement asset is not loaded: " + imbuement);
            var slash = (JArray)state["SlashEffects"]!;
            hit.SlashEffectOverrides = slash.Count == 0 ? null : slash.Values<string>().Select(name => Asset(name ?? "", effects)).ToArray();
            hit.Source = source;
            return hit;
        }
        return new HitInstance
        {
            Source = source, AttackType = (AttackTypes)packet.AttackType, SpecialType = (SpecialTypes)packet.SpecialType,
            DamageDealt = packet.Damage, Multiplier = 1f, Direction = packet.Direction,
            IsFirstHit = packet.FirstHit, SilkGeneration = (HitSilkGeneration)packet.SilkGeneration
        };
    }
}
#endif
