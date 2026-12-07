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

        /// <summary>One resolved member: a field (or auto-property backing field) and/or a property.</summary>
        private sealed class Binding
        {
            public System.Reflection.FieldInfo Field;
            public System.Reflection.PropertyInfo Prop;
        }

        private static readonly Dictionary<string, Binding> Cache = new Dictionary<string, Binding>();

        /// <summary>
        /// Resolve ``name`` on ``t`` **walking the base chain**.
        /// ``Type.GetField`` does not return private members declared on a base class, so a
        /// GameItem subclass would otherwise expose none of GameItem's ``&lt;x&gt;k__BackingField``
        /// members — that is exactly how every item name came back null on 2026-12-07.
        /// </summary>
        private static Binding Resolve(Type t, string name)
        {
            var key = t.FullName + "::" + name;
            if (Cache.TryGetValue(key, out var cached)) return cached;

            var b = new Binding();
            var backing = "<" + name + ">k__BackingField";
            for (var cur = t; cur != null && cur != typeof(object); cur = cur.BaseType)
            {
                b.Field = cur.GetField(name, F) ?? cur.GetField(backing, F);
                if (b.Field != null) break;

                var p = cur.GetProperty(name, F);
                if (p != null && p.GetIndexParameters().Length == 0) { b.Prop = p; break; }
            }
            Cache[key] = b;
            return b;
        }

        public static Type Type(string fullName)
        {
            var t = typeof(IMod).Assembly.GetType(fullName, false);
            return t;
        }

        public static object Static(string typeName, string field)
        {
            var t = Type(typeName);
            if (t == null) return null;
            var b = Resolve(t, field);
            try { return b.Field?.GetValue(null); } catch { return null; }
        }

        public static object Get(object obj, string field, object fallback = null)
        {
            if (obj == null || string.IsNullOrEmpty(field)) return fallback;
            var b = Resolve(obj.GetType(), field);
            try { if (b.Field != null) return b.Field.GetValue(obj); } catch { /* ignore */ }
            try { if (b.Prop != null) return b.Prop.GetValue(obj); } catch { /* ignore */ }
            return fallback;
        }

        /// <summary>Numeric read that survives Int64/Byte/enum members (``unitValue`` is Int64).</summary>
        public static long Long(object obj, string field, long fallback = 0)
        {
            var v = Get(obj, field);
            if (v == null) return fallback;
            try { return Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static int Int(object obj, string field, int fallback = 0)
        {
            var v = Get(obj, field);
            if (v == null) return fallback;
            try { return (int)Convert.ToInt64(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static string Str(object obj, string field, string fallback = null)
            => Get(obj, field) as string ?? fallback;
    }
}
