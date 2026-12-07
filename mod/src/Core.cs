using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SpireHands
{
    /// <summary>Dead simple JSON writer — no dependencies, one line output.</summary>
    internal static class MiniJson
    {
        public static string Write(object value)
        {
            var sb = new StringBuilder(1024);
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, int depth)
        {
            if (v == null || v is Missing) { sb.Append("null"); return; }

            switch (v)
            {
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case int i: sb.Append(i.ToString(CultureInfo.InvariantCulture)); return;
                case long l: sb.Append(l.ToString(CultureInfo.InvariantCulture)); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case decimal m: sb.Append(m.ToString(CultureInfo.InvariantCulture)); return;
            }

            if (v is IDictionary<string, object> dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, kv.Key);
                    sb.Append(':');
                    WriteValue(sb, kv.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }

            if (v is IDictionary legacy)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry e in legacy)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(e.Key, CultureInfo.InvariantCulture));
                    sb.Append(':');
                    WriteValue(sb, e.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }

            if (v is IEnumerable seq)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in seq)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4"));
                        else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        /// <summary>Marker for "field exists but could not be read".</summary>
        internal sealed class Missing { }
    }

    /// <summary>Reflection helpers shared by the dumpers.</summary>
    internal static class R
    {
        private const System.Reflection.BindingFlags F =
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;

        private static readonly Dictionary<string, System.Reflection.FieldInfo> Cache =
            new Dictionary<string, System.Reflection.FieldInfo>();

        public static Type Type(string fullName)
        {
            var t = typeof(IMod).Assembly.GetType(fullName, false);
            return t;
        }

        public static object Static(string typeName, string field)
        {
            var t = Type(typeName);
            if (t == null) return null;
            var key = typeName + "::" + field;
            if (!Cache.TryGetValue(key, out var fi))
            {
                fi = t.GetField(field, F);
                Cache[key] = fi;
            }
            return fi?.GetValue(null);
        }

        public static object Get(object obj, string field, object fallback = null)
        {
            if (obj == null) return fallback;
            var t = obj.GetType();
            var key = t.FullName + "::" + field;
            if (!Cache.TryGetValue(key, out var fi))
            {
                fi = t.GetField(field, F);
                if (fi == null) return fallback;
                Cache[key] = fi;
            }
            try { return fi.GetValue(obj); } catch { return fallback; }
        }

        public static int Int(object obj, string field, int fallback = 0)
            => Get(obj, field) is int i ? i : fallback;

        public static string Str(object obj, string field, string fallback = null)
            => Get(obj, field) as string ?? fallback;
    }
}
