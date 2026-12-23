using System;
using Windows.Data.Json;

namespace XenonStudio.Xbox.Services
{
    /// <summary>
    /// Null-safe helpers over WinRT <see cref="JsonObject"/>.
    /// Avoids COMException thrown by GetNamed* when a JSON property is null or wrong type.
    /// </summary>
    public static class JsonHelpers
    {
        public static string GetString(JsonObject obj, string key, string fallback = "")
        {
            if (obj == null || !obj.ContainsKey(key))
            {
                return fallback;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.String)
            {
                return val.GetString();
            }
            return fallback;
        }

        public static long GetInt64(JsonObject obj, string key, long fallback = 0)
        {
            if (obj == null || !obj.ContainsKey(key))
            {
                return fallback;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.Number)
            {
                return (long)val.GetNumber();
            }
            return fallback;
        }

        public static int GetInt32(JsonObject obj, string key, int fallback = 0)
        {
            return (int)GetInt64(obj, key, fallback);
        }

        public static double GetDouble(JsonObject obj, string key, double fallback = 0.0)
        {
            if (obj == null || !obj.ContainsKey(key))
            {
                return fallback;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.Number)
            {
                return val.GetNumber();
            }
            return fallback;
        }

        public static bool GetBool(JsonObject obj, string key, bool fallback = false)
        {
            if (obj == null || !obj.ContainsKey(key))
            {
                return fallback;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.Boolean)
            {
                return val.GetBoolean();
            }
            return fallback;
        }

        public static bool TryGetObject(JsonObject obj, string key, out JsonObject result)
        {
            result = null;
            if (obj == null || !obj.ContainsKey(key))
            {
                return false;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.Object)
            {
                result = val.GetObject();
                return true;
            }
            return false;
        }

        public static bool TryGetArray(JsonObject obj, string key, out JsonArray result)
        {
            result = null;
            if (obj == null || !obj.ContainsKey(key))
            {
                return false;
            }
            IJsonValue val = obj[key];
            if (val.ValueType == JsonValueType.Array)
            {
                result = val.GetArray();
                return true;
            }
            return false;
        }

        public static void SetSafeString(JsonObject obj, string key, string value)
        {
            obj.SetNamedValue(key, JsonValue.CreateStringValue(value ?? string.Empty));
        }

        public static void SetSafeNumber(JsonObject obj, string key, double value)
        {
            double safe = (double.IsNaN(value) || double.IsInfinity(value)) ? 0.0 : value;
            obj.SetNamedValue(key, JsonValue.CreateNumberValue(safe));
        }

        public static string BuildErrorJson(string message)
        {
            JsonObject obj = new JsonObject();
            obj.SetNamedValue("ok", JsonValue.CreateBooleanValue(false));
            SetSafeString(obj, "error", message);
            return obj.Stringify();
        }
    }
}
