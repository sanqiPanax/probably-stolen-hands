using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SpireHands
{
    /// <summary>
    /// Inventory access.
    ///
    /// Every shelf / counter / showcase in the shop is a GameInventory owned by the
    /// MonoBehaviour ``EmporiumEntry`` (one property per area, matching the save's blobs).
    /// GameInventory is a plain C# object, so Unity's FindObjectsOfType cannot see it —
    /// we must go through EmporiumEntry.Instance.
    ///
    /// GameItem exposes most of its state as auto-properties, so reads go field -> property ->
    /// ``&lt;name&gt;k__BackingField``.
    /// </summary>
    internal static class Inventory
    {
        private const BindingFlags F =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        private sealed class Area
        {
            public string Name;
            public object Inventory;
            public List<object> Items = new List<object>();
        }

        private static object Prop(object obj, string name)
        {
            if (obj == null) return null;
            try
            {
                var p = obj.GetType().GetProperty(name, F);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(obj);
            }
            catch { /* ignore */ }
            return null;
        }

        /// <summary>Read a value that may be a field, a property, or an auto-property backing field.</summary>
        private static object Val(object obj, string name)
        {
            if (obj == null) return null;
            var v = R.Get(obj, name);
            if (v != null) return v;
            v = Prop(obj, name);
            if (v != null) return v;
            try
            {
                var bf = obj.GetType().GetField("<" + name + ">k__BackingField", F);
                if (bf != null) return bf.GetValue(obj);
            }
            catch { /* ignore */ }
            return null;
        }

        private static int IntVal(object obj, string name, int fallback = 0)
        {
            var v = Val(obj, name);
            try { return v == null ? fallback : Convert.ToInt32(v); }
            catch { return fallback; }
        }

        private static string StrVal(object obj, string name)
        {
            var v = Val(obj, name);
            if (v == null) return null;
            try { return Convert.ToString(v); }
            catch { return null; }
        }

        private static object Emporium()
        {
            var t = R.Type("EmporiumEntry");
            if (t == null) return null;
            var p = t.GetProperty("Instance", F);
            if (p != null) return p.GetValue(null);
            var f = t.GetField("Instance", F) ?? t.GetField("instance", F);
            return f?.GetValue(null);
        }

        private static List<(string name, object inv)> AreaInventories()
        {
            var result = new List<(string, object)>();
            var entry = Emporium();
            if (entry == null) return result;

            var invType = R.Type("GameInventory");
            if (invType == null) return result;

            foreach (var p in entry.GetType().GetProperties(F))
            {
                if (p.GetIndexParameters().Length != 0) continue;
                if (!invType.IsAssignableFrom(p.PropertyType)) continue;

                object value;
                try { value = p.GetValue(entry); } catch { continue; }
                if (value == null) continue;

                var name = p.Name.Replace("Element", "").Replace("Window", "");
                result.Add((name, value));
            }
            return result;
        }

        private static List<Area> Areas()
        {
            var areas = new List<Area>();
            var seen = new HashSet<int>();

            foreach (var (name, inv) in AreaInventories())
            {
                var id = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(inv);
                if (!seen.Add(id)) continue;

                var ident = StrVal(inv, "identifier");
                var area = new Area { Name = string.IsNullOrEmpty(ident) ? name : ident, Inventory = inv };

                var items = (Val(inv, "childItems") ?? Val(inv, "children")) as IEnumerable;
                if (items != null)
                    foreach (var it in items)
                        if (it != null) area.Items.Add(it);

                areas.Add(area);
            }
            return areas.OrderByDescending(a => a.Items.Count).ToList();
        }

        public static Dictionary<string, object> List(int perAreaLimit)
        {
            var areas = Areas();
            var payload = areas.Select(a => new Dictionary<string, object>
            {
                ["area"] = a.Name,
                ["count"] = a.Items.Count,
                ["items"] = a.Items.Take(perAreaLimit).Select(Describe).ToList(),
            }).ToList();

            return new Dictionary<string, object>
            {
                ["ok"] = areas.Count > 0,
                ["area_count"] = areas.Count,
                ["total_items"] = areas.Sum(a => a.Items.Count),
                ["areas"] = payload,
                ["error"] = areas.Count == 0 ? "EmporiumEntry.Instance missing (not in shop scene?)" : null,
            };
        }

        /// <summary>Ask the game itself which of my items the current customer would buy.</summary>
        public static Dictionary<string, object> DemandScan(object store, int limit)
        {
            var wanted = new List<object>();
            int scanned = 0;
            foreach (var area in Areas())
            {
                foreach (var item in area.Items)
                {
                    scanned++;
                    if (Actions.SafeCall(store, "CanSellThisItem", item, true) is bool b && b)
                    {
                        var d = Describe(item);
                        d["area"] = area.Name;
                        wanted.Add(d);
                        if (wanted.Count >= limit) break;
                    }
                }
                if (wanted.Count >= limit) break;
            }
            return new Dictionary<string, object> { ["ok"] = true, ["scanned"] = scanned, ["wanted"] = wanted };
        }

        public static object Find(int uniqueId)
        {
            foreach (var area in Areas())
                foreach (var item in area.Items)
                    if (IntVal(item, "uniqueId", -1) == uniqueId) return item;
            return null;
        }

        public static Dictionary<string, object> Debug()
        {
            var rows = AreaInventories().Select(x => new Dictionary<string, object>
            {
                ["property"] = x.name,
                ["type"] = x.inv.GetType().Name,
                ["identifier"] = StrVal(x.inv, "identifier"),
                ["items"] = (Val(x.inv, "childItems") as ICollection)?.Count ?? -1,
                ["first_item_type"] = ((Val(x.inv, "childItems") as IEnumerable)?.Cast<object>().FirstOrDefault())?.GetType().Name,
            }).ToList();

            return new Dictionary<string, object>
            {
                ["ok"] = rows.Count > 0,
                ["emporium"] = Emporium() != null,
                ["areas"] = rows,
            };
        }

        private static Dictionary<string, object> Describe(object item) => new Dictionary<string, object>
        {
            ["unique_id"] = IntVal(item, "uniqueId"),
            ["name"] = StrVal(item, "name"),
            ["value"] = IntVal(item, "unitValue"),
            ["count"] = IntVal(item, "unitCount"),
        };
    }
}
