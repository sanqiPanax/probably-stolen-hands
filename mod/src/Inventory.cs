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
    /// Two independent sources, because neither alone is complete:
    ///   * ``PlayerStore.gridInv`` — the player's own backpack (everything you carry)
    ///   * ``EmporiumEntry`` properties — one GameGridInventory / GameSlotInventory per shop area
    ///     (sales counter ``frontInvinv``, ``showcase``, machines, trashcan, ...)
    ///
    /// GameInventory is a plain C# object, so Unity's FindObjectsOfType cannot see it — we must
    /// go through the singleton that owns it.
    ///
    /// Item state lives on GameItem as auto-properties (private ``&lt;x&gt;k__BackingField``), and the
    /// runtime objects are subclasses whose base private fields are invisible to
    /// ``Type.GetField``. All reads therefore go through ``R.Get``, which walks the base chain.
    /// </summary>
    internal static class Inventory
    {
        /// <summary>Members that may hold this inventory's items; first one with real items wins.</summary>
        private static readonly string[] ItemMembers = { "items", "childItems", "children", "currentItem" };

        private sealed class Area
        {
            public string Name;
            public object Inventory;
            public List<object> Items = new List<object>();
            public string Member;
            public int RawCount;
            public int NullCount;
            public string ElementType;
        }

        private static object EmporiumInstance()
        {
            var t = R.Type("EmporiumEntry");
            if (t == null) return null;
            var prop = t.GetProperty("Instance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (prop != null) return prop.GetValue(null);
            var field = t.GetField("Instance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
                        ?? t.GetField("instance",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            return field?.GetValue(null);
        }

        /// <summary>Every inventory we can reach, player backpack included.</summary>
        private static List<(string name, object inv)> AreaInventories()
        {
            var result = new List<(string, object)>();
            var seen = new HashSet<int>();

            void Add(string name, object inv)
            {
                if (inv == null) return;
                if (!seen.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(inv))) return;
                result.Add((name, inv));
            }

            // 1) the player's carried items
            var store = R.Static("PlayerStore", "instance");
            Add("backpack", R.Get(store, "gridInv"));

            // 2) the shop's own containers
            var invType = R.Type("GameInventory");
            var entry = EmporiumInstance();
            if (entry != null && invType != null)
            {
                const BindingFlags F = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                foreach (var p in entry.GetType().GetProperties(F))
                {
                    if (p.GetIndexParameters().Length != 0) continue;
                    if (!invType.IsAssignableFrom(p.PropertyType)) continue;

                    object value;
                    try { value = p.GetValue(entry); } catch { continue; }
                    Add(p.Name.Replace("Element", "").Replace("Window", ""), value);
                }
            }
            return result;
        }

        /// <summary>Fill in one area's items, recording which member actually held them.</summary>
        private static void LoadItems(Area area)
        {
            int bestRaw = -1;
            string bestMember = null;

            foreach (var member in ItemMembers)
            {
                var raw = R.Get(area.Inventory, member);
                if (raw == null || raw is string) continue;

                var items = new List<object>();
                if (raw is IEnumerable seq)
                {
                    foreach (var it in seq) items.Add(it);
                }
                else
                {
                    items.Add(raw);                 // single-slot containers expose currentItem
                }

                int nonNull = items.Count(x => x != null);
                if (nonNull > area.Items.Count)
                {
                    area.Items = items.Where(x => x != null).ToList();
                    area.Member = member;
                    area.RawCount = items.Count;
                    area.NullCount = items.Count - nonNull;
                    var first = area.Items.FirstOrDefault();
                    area.ElementType = first?.GetType().Name;
                }
                if (nonNull > bestRaw)
                {
                    bestRaw = nonNull;
                    bestMember = member;
                }
            }

            if (area.Member == null)
            {
                // nothing readable: keep the diagnostics so debug_inv can explain why
                area.Member = bestMember;
                if (bestMember != null)
                {
                    var raw = R.Get(area.Inventory, bestMember) as IEnumerable;
                    area.RawCount = raw?.Cast<object>().Count() ?? 0;
                    area.NullCount = area.RawCount;
                }
            }
        }

        private static List<Area> Areas()
        {
            var areas = new List<Area>();
            foreach (var (name, inv) in AreaInventories())
            {
                var ident = R.Str(inv, "identifier");
                var area = new Area { Name = string.IsNullOrEmpty(ident) ? name : ident, Inventory = inv };
                LoadItems(area);
                areas.Add(area);
            }
            return areas;
        }

        public static Dictionary<string, object> List(int perAreaLimit)
        {
            var areas = Areas();
            var payload = areas.Select(a =>
            {
                var shape = R.Get(a.Inventory, "inventoryShape");
                return new Dictionary<string, object>
                {
                    ["area"] = a.Name,
                    ["count"] = a.Items.Count,
                    ["raw_count"] = a.RawCount,
                    ["member"] = a.Member,
                    // Enough for the caller to reason about space: is there a free cell at all,
                    // and how big is the grid. Shape-level fit is act.can_accept's job.
                    ["has_free_cell"] = Actions.SafeCall(a.Inventory, "HasFreeCell") is bool free ? free : (object)null,
                    ["grid_w"] = shape == null ? 0 : R.Int(shape, "width"),
                    ["grid_h"] = shape == null ? 0 : R.Int(shape, "height"),
                    ["items"] = a.Items.Take(perAreaLimit).Select(Describe).ToList(),
                };
            }).ToList();

            int total = areas.Sum(a => a.Items.Count);
            return new Dictionary<string, object>
            {
                ["ok"] = total > 0,
                ["area_count"] = areas.Count,
                ["total_items"] = total,
                ["areas"] = payload,
                ["error"] = total == 0 ? "no readable GameItem anywhere (try op 'debug_inv')" : null,
            };
        }

        /// <summary>
        /// Which of my items the current customer would buy.
        ///
        /// Uses ``StoreClient.IsClientBuyingThisItem(item, ignoreContents)`` — a pure predicate on
        /// the client's buy lists — instead of ``PlayerStore.CanSellThisItem``. The latter returns
        /// False for everything unless the back counter already holds at least one item
        /// (``if (backInvinvElement.childItems.Count == 0) return false``), which makes it useless
        /// for the question "what should I put out?".
        /// </summary>
        public static Dictionary<string, object> DemandScan(object store, int limit)
        {
            var client = ClientBlueprint(store);
            var wanted = new List<object>();
            int scanned = 0;

            if (client != null)
            {
                foreach (var area in Areas())
                {
                    foreach (var item in area.Items)
                    {
                        scanned++;
                        if (!(Actions.SafeCall(client, "IsClientBuyingThisItem", item, true) is bool buying && buying))
                            continue;

                        var d = Describe(item);
                        d["area"] = area.Name;
                        d["affordable"] = Affordable(client, item);
                        wanted.Add(d);
                        if (wanted.Count >= limit) break;
                    }
                    if (wanted.Count >= limit) break;
                }
            }

            return new Dictionary<string, object>
            {
                ["ok"] = client != null,
                ["client"] = R.Str(client, "displayName"),
                ["faction"] = R.Str(client, "clientFaction"),
                ["scanned"] = scanned,
                ["wanted"] = wanted,
                ["error"] = client == null ? "no client in the shop (call_next first)" : null,
            };
        }

        /// <summary>``PlayerStore.currentClientInstance.GetClientBlueprint()`` — the StoreClient template.</summary>
        public static object ClientBlueprint(object store)
        {
            var instance = R.Get(store, "currentClientInstance");
            if (instance == null) return null;
            var bp = Actions.SafeCall(instance, "GetClientBlueprint");
            return bp is Exception ? null : bp;
        }

        /// <summary>True / False / null (unknown) — whether the client can still afford this item.</summary>
        private static bool? Affordable(object client, object item)
        {
            if (R.Get(client, "useClientBudget") is bool uses && !uses) return true;
            var r = Actions.SafeCall(client, "HasBudgetLeftToBuy", item);
            return r is bool b ? b : (bool?)null;
        }

        public static object Find(int uniqueId)
        {
            foreach (var area in Areas())
                foreach (var item in area.Items)
                    if (R.Int(item, "uniqueId", -1) == uniqueId) return item;
            return null;
        }

        /// <summary>Which area currently holds this item (diagnostics for move ops).</summary>
        public static string AreaOf(int uniqueId)
        {
            foreach (var area in Areas())
                foreach (var item in area.Items)
                    if (R.Int(item, "uniqueId", -1) == uniqueId) return area.Name;
            return null;
        }

        /// <summary>How many items sit on the sales counter (``frontInvinv``).</summary>
        public static int CounterCount() => CountIn("frontInvinv");

        public static int CountIn(string areaName)
        {
            foreach (var (name, inv) in AreaInventories())
            {
                var ident = R.Str(inv, "identifier");
                bool match = string.Equals(name, areaName, StringComparison.OrdinalIgnoreCase)
                          || string.Equals(ident, areaName, StringComparison.OrdinalIgnoreCase)
                          // "backInv" is the identifier of the property "backInvinv"; match either
                          || (areaName.StartsWith("back", StringComparison.OrdinalIgnoreCase)
                              && name.StartsWith("back", StringComparison.OrdinalIgnoreCase)
                              && name.EndsWith("Counter", StringComparison.OrdinalIgnoreCase) == false
                              && ident != null && ident.StartsWith("back", StringComparison.OrdinalIgnoreCase));
                if (!match) continue;
                var raw = R.Get(inv, "items") ?? R.Get(inv, "childItems");
                if (raw is IEnumerable seq) return seq.Cast<object>().Count(x => x != null);
            }
            return -1;
        }

        public static Dictionary<string, object> Debug()
        {
            var rows = new List<object>();
            foreach (var (name, inv) in AreaInventories())
            {
                var area = new Area { Name = name, Inventory = inv };
                LoadItems(area);
                rows.Add(new Dictionary<string, object>
                {
                    ["property"] = name,
                    ["type"] = inv.GetType().Name,
                    ["identifier"] = R.Str(inv, "identifier"),
                    ["member"] = area.Member,
                    ["raw_count"] = area.RawCount,
                    ["null_count"] = area.NullCount,
                    ["items"] = area.Items.Count,
                    ["element_type"] = area.ElementType,
                });
            }

            return new Dictionary<string, object>
            {
                ["ok"] = rows.Count > 0,
                ["emporium"] = EmporiumInstance() != null,
                ["areas"] = rows,
            };
        }

        private static Dictionary<string, object> Describe(object item) => new Dictionary<string, object>
        {
            ["unique_id"] = R.Int(item, "uniqueId"),
            ["name"] = R.Str(item, "name"),
            ["value"] = R.Long(item, "unitValue"),
            ["count"] = R.Int(item, "unitCount"),
            ["type"] = item.GetType().Name,
        };
    }
}
