using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace SpireHands
{
    /// <summary>
    /// Inventory access: every area is a GameInventory component with an ``identifier`` and a
    /// ``childItems`` list of GameItem. That gives us live handles without touching the UI.
    /// </summary>
    internal static class Inventory
    {
        private const System.Reflection.BindingFlags F =
            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic |
            System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static;

        private sealed class Area
        {
            public string Name;
            public object Inventory;
            public List<object> Items = new List<object>();
        }

        private static List<Area> Areas()
        {
            var result = new List<Area>();
            var t = R.Type("GameInventory");
            if (t == null) return result;

            foreach (var inv in UnityEngine.Object.FindObjectsOfType(t))
            {
                var area = new Area { Name = R.Str(inv, "identifier") ?? "(unnamed)", Inventory = inv };
                if (R.Get(inv, "childItems") is IEnumerable items)
                {
                    foreach (var it in items)
                        if (it != null) area.Items.Add(it);
                }
                result.Add(area);
            }
            return result.OrderByDescending(a => a.Items.Count).ToList();
        }

        public static Dictionary<string, object> List(int perAreaLimit)
        {
            var areas = Areas().Select(a => new Dictionary<string, object>
            {
                ["area"] = a.Name,
                ["count"] = a.Items.Count,
                ["items"] = a.Items.Take(perAreaLimit).Select(Describe).ToList(),
            }).ToList();

            return new Dictionary<string, object>
            {
                ["ok"] = areas.Count > 0,
                ["areas"] = areas,
                ["total_items"] = areas.Sum(a => (int)a["count"]),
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
                    var can = Actions.SafeCall(store, "CanSellThisItem", item, true);
                    if (can is bool b && b)
                    {
                        var d = Describe(item);
                        d["area"] = area.Name;
                        wanted.Add(d);
                        if (wanted.Count >= limit) break;
                    }
                }
                if (wanted.Count >= limit) break;
            }
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["scanned"] = scanned,
                ["wanted"] = wanted,
            };
        }

        /// <summary>Find a live GameItem by its uniqueId, across every area.</summary>
        public static object Find(int uniqueId)
        {
            foreach (var area in Areas())
                foreach (var item in area.Items)
                    if (R.Int(item, "uniqueId", -1) == uniqueId) return item;
            return null;
        }

        private static Dictionary<string, object> Describe(object item) => new Dictionary<string, object>
        {
            ["unique_id"] = R.Int(item, "uniqueId"),
            ["name"] = R.Str(item, "name"),
            ["value"] = R.Int(item, "unitValue"),
            ["count"] = R.Int(item, "unitCount"),
        };
    }
}
