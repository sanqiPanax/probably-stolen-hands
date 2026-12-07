using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace SpireHands
{
    /// <summary>
    /// Action layer. Every mutating op is namespaced ``act.*`` so that the game log and
    /// our own dumps show unambiguously which calls changed the world.
    /// Read-only helpers (status/bargain_types) are unprefixed.
    /// </summary>
    internal static class Actions
    {
        private const BindingFlags F =
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;

        public static bool IsAction(string op) =>
            op.StartsWith("act.", StringComparison.OrdinalIgnoreCase) ||
            op.Equals("call", StringComparison.OrdinalIgnoreCase) ||
            op.Equals("ui", StringComparison.OrdinalIgnoreCase);

        public static Dictionary<string, object> Dispatch(string op, string[] args)
        {
            var store = R.Static("PlayerStore", "instance");
            if (store == null)
                return Err("no save loaded (PlayerStore.instance is null)");

            switch (op.ToLowerInvariant())
            {
                case "status":
                    return Status(store);

                case "bargain_types":
                    return BargainTypes();

                case "list_services":
                    return ListServices(store);

                case "list_inventory":
                    return Inventory.List(60);

                case "debug_inv":
                    return Inventory.Debug();

                case "demand_scan":
                    return Inventory.DemandScan(store, 40);

                case "act.place_for_sale":
                {
                    if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                        return Err("usage: act.place_for_sale <uniqueId>");

                    var item = Inventory.Find(uid);
                    if (item == null)
                        return Err($"no item with uniqueId {uid} (try op 'list_inventory')");

                    var r = TryCall(store, "PlacedItemForSelling", item);
                    if (r is Exception ex)
                        return Err($"place_for_sale: {ex.GetType().Name}: {ex.Message}");

                    var d = Ok($"place_for_sale {uid}");
                    d["after"] = Status(store);
                    return d;
                }

                case "act.set_service":
                    return SetService(store, args);

                case "act.open_shutter":
                    return Guarded(store, "CanStartDay", "OpenShutter", "open_shutter");

                case "act.begin_day":
                    // OpenShutter() only plays the shutter animation; BeginDay() is the real transition.
                    return Guarded(store, "CanStartDay", "BeginDay", "begin_day");

                case "act.shutter_opened":
                    return Guarded(store, "CanStartDay", "OnShutterOpened", "shutter_opened");

                case "call":
                    return WhitelistedCall(store, args);

                case "ui":
                    return WhitelistedUiCall(args);

                case "read":
                    return ReadField(store, args);

                case "act.end_day":
                    return Guarded(store, "CanEndDay", "EndDay", "end_day");

                case "act.sell_all":
                    return Guarded(store, "CanSellItemFromTable", "SellAllItemFromTable", "sell_all");

                case "act.buy_all":
                    return Guarded(store, "CanBuyItemFromTable", "BuyAllItemFromTable", "buy_all");

                case "act.dismiss_client":
                {
                    // The in-game button is "遣散当前顾客并呼叫下一位":
                    //   PlayerStore.TryPlayerDismissCurrentClient(callNextWhenPossible)
                    var next = args.Length == 0 || args[0] != "0";
                    var r = TryCall(store, "TryPlayerDismissCurrentClient", next);
                    if (r is Exception ex)
                        return Err($"dismiss_client: {ex.GetType().Name}: {ex.Message}");
                    var d = Ok($"dismiss_client (call_next={next})");
                    d["after"] = Status(store);
                    return d;
                }

                case "act.advance_dialog":
                    return AdvanceDialog();

                case "act.choose":
                    return ChooseDialog(args);

                case "act.call_next":
                {
                    var r = TryCall(store, "TryCallNextClient");
                    if (r is Exception ex)
                        return Err($"call_next: {ex.GetType().Name}: {ex.Message}");
                    var d = Ok("call_next");
                    d["after"] = Status(store);
                    return d;
                }

                case "act.bargain":
                    return Bargain(args);

                default:
                    return Err("unknown op: " + op);
            }
        }

        // ---------- UI layer (the real entry points live here) ----------

        // UI components are singletons with an ``Instance`` property; the shop door state
        // lives on StoreShutterButton, not on PlayerStore.
        private static readonly Dictionary<string, HashSet<string>> BuiltInUiWhitelist =
            new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase)
            {
                ["StoreShutterButton"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "OnClick", "OpenShutter", "CloseShutter", "ToggleShutterDoor", "ForceImmediateClose",
                },
                ["BargainUIManager"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "OnBargainButton", "OfferDiscount", "DemandBuyingDiscount",
                },
                ["StoreBedroll"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "OnClick" },
                ["EndOfDayUIManager"] = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "OpenUI", "OnEndDayButtonClick", "OnCloseButtonClick", "RefreshUI",
                },
            };

        // Extra allowed calls can be added at runtime in ``ui_whitelist.txt`` next to the DLL:
        //     TypeName: Method1 Method2
        // The file is re-read whenever it changes, so exploring new UI entry points does not
        // need a rebuild or a game restart.
        private static Dictionary<string, HashSet<string>> _uiWhitelist;
        private static DateTime _uiWhitelistStamp;

        private static string UiWhitelistPath()
        {
            try
            {
                var dir = System.IO.Path.GetDirectoryName(typeof(Actions).Assembly.Location);
                return string.IsNullOrEmpty(dir) ? null : System.IO.Path.Combine(dir, "ui_whitelist.txt");
            }
            catch { return null; }
        }

        private static Dictionary<string, HashSet<string>> UiWhitelist
        {
            get
            {
                var path = UiWhitelistPath();
                var stamp = path != null && System.IO.File.Exists(path)
                    ? System.IO.File.GetLastWriteTimeUtc(path)
                    : DateTime.MinValue;

                if (_uiWhitelist != null && stamp == _uiWhitelistStamp) return _uiWhitelist;

                var merged = new Dictionary<string, HashSet<string>>(BuiltInUiWhitelist,
                    StringComparer.OrdinalIgnoreCase);
                if (stamp != DateTime.MinValue)
                {
                    foreach (var raw in System.IO.File.ReadAllLines(path))
                    {
                        var line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        var idx = line.IndexOf(':');
                        if (idx <= 0) continue;
                        var type = line.Substring(0, idx).Trim();
                        if (!merged.TryGetValue(type, out var set))
                            merged[type] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        foreach (var m in line.Substring(idx + 1).Split(new[] { ' ', '\t', ',' },
                                     StringSplitOptions.RemoveEmptyEntries))
                            set.Add(m);
                    }
                }
                _uiWhitelist = merged;
                _uiWhitelistStamp = stamp;
                return _uiWhitelist;
            }
        }

        /// <summary>Resolve a singleton through its ``Instance`` property or ``instance`` field.</summary>
        private static object ResolveStatic(string typeName)
        {
            var t = R.Type(typeName);
            if (t == null) return null;
            var prop = t.GetProperty("Instance", F) ?? t.GetProperty("instance", F);
            if (prop != null) return prop.GetValue(null);
            var field = t.GetField("instance", F) ?? t.GetField("Instance", F);
            return field?.GetValue(null);
        }

        private static Dictionary<string, object> WhitelistedUiCall(string[] args)
        {
            if (args.Length < 2) return Err("usage: ui <TypeName> <Method> [intArg...]");
            var typeName = args[0];
            var method = args[1];
            if (!UiWhitelist.TryGetValue(typeName, out var allowed))
                return Err($"'{typeName}' is not in the UI whitelist");
            if (!allowed.Contains(method))
                return Err($"'{typeName}.{method}' is not in the UI whitelist");

            var target = ResolveStatic(typeName);
            if (target == null) return Err($"{typeName}.Instance is null (component not in scene)");

            // Numbers become ints, everything else stays a string — so UI methods that take
            // identifiers (e.g. OnChemRecipeSelected(String)) can be called too.
            var argv = new List<object>();
            for (int i = 2; i < args.Length; i++)
                argv.Add(int.TryParse(args[i], out var v) ? (object)v : args[i]);

            var r = TryCall(target, method, argv.ToArray());
            if (r is Exception ex) return Err($"{typeName}.{method}: {ex.GetType().Name}: {ex.Message}");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["did"] = $"ui {typeName}.{method}",
                ["returned"] = r?.ToString(),
            };
        }



        private static readonly HashSet<string> SafeCalls = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "BeginDay", "OnShutterOpened", "OnLateShutterOpen", "OpenShutter", "EndDay",
            "CanStartDay", "CanEndDay", "CanSellItemFromTable", "CanBuyItemFromTable",
            "CanDismissCurrentClient", "GetCurrentStoreAttractiveness", "DismissCurrentClient",
            "SellAllItemFromTable", "BuyAllItemFromTable",
        };

        private static Dictionary<string, object> WhitelistedCall(object store, string[] args)
        {
            if (args.Length == 0) return Err("usage: call <MethodName> [intArg...]");
            var method = args[0];
            if (!SafeCalls.Contains(method))
                return Err($"'{method}' is not in the exploration whitelist");

            var ints = new List<object>();
            for (int i = 1; i < args.Length; i++)
                if (int.TryParse(args[i], out var v)) ints.Add(v);

            var r = TryCall(store, method, ints.ToArray());
            if (r is Exception ex) return Err($"{method}: {ex.GetType().Name}: {ex.Message}");
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["did"] = "call " + method,
                ["returned"] = r?.ToString(),
            };
        }

        private static Dictionary<string, object> ReadField(object store, string[] args)
        {
            if (args.Length == 0) return Err("usage: read <field> | read <Type>.<field>");
            var spec = args[0];
            object target = store;
            var field = spec;
            if (spec.Contains("."))
            {
                var parts = spec.Split('.');
                target = ResolveStatic(parts[0]);
                field = parts[1];
                if (target == null) return Err($"no instance of {parts[0]}");
            }
            var value = R.Get(target, field);
            if (value == null)
            {
                // singletons expose state as properties (e.g. EndOfDayUIManager.IsOpen)
                var prop = target.GetType().GetProperty(field, F);
                if (prop != null && prop.GetIndexParameters().Length == 0)
                {
                    try { value = prop.GetValue(target); } catch { value = null; }
                }
            }
            return new Dictionary<string, object>
            {
                ["ok"] = value != null,
                ["field"] = spec,
                ["value"] = value?.ToString(),
                ["type"] = value?.GetType().Name,
            };
        }

        /// <summary>
        /// Dialog bubbles advance through a click handler that stores a plain Action.
        /// Invoking that Action is equivalent to the player clicking, without synthesising input.
        /// </summary>
        private static Dictionary<string, object> AdvanceDialog()
        {
            var t = R.Type("DialogBubbleClickAdvance");
            if (t == null) return Err("DialogBubbleClickAdvance not found");
            var objs = UnityEngine.Object.FindObjectsOfType(t);
            int invoked = 0;
            foreach (var o in objs)
            {
                if (R.Get(o, "onClick") is Action action)
                {
                    action.Invoke();
                    invoked++;
                }
            }
            return new Dictionary<string, object>
            {
                ["ok"] = invoked > 0,
                ["advanced"] = invoked,
                ["error"] = invoked == 0 ? "no clickable dialog bubble in scene" : null,
            };
        }

        /// <summary>
        /// Answer a modal that uses choice bubbles ("是 / 否"). Each bubble wraps a Unity Button;
        /// index 0 is the first option as laid out by the game.
        /// </summary>
        private static Dictionary<string, object> ChooseDialog(string[] args)
        {
            if (args.Length == 0) return Err("usage: act.choose <index>");
            if (!int.TryParse(args[0], out var want)) return Err("index must be a number");

            var t = R.Type("DialogChoiceBubble");
            if (t == null) return Err("DialogChoiceBubble not found");

            var objs = UnityEngine.Object.FindObjectsOfType(t);
            var found = new List<string>();
            int clicked = 0;
            foreach (var o in objs)
            {
                var idx = R.Int(o, "index", -1);
                found.Add(idx.ToString());
                if (idx != want) continue;
                if (R.Get(o, "button") is UnityEngine.UI.Button btn)
                {
                    btn.onClick.Invoke();
                    clicked++;
                }
            }

            if (clicked == 0)
                return new Dictionary<string, object>
                {
                    ["ok"] = false,
                    ["error"] = "no choice bubble with that index",
                    ["found_indexes"] = found,
                };
            return new Dictionary<string, object> { ["ok"] = true, ["clicked"] = clicked, ["index"] = want };
        }

        private static Dictionary<string, object> ListServices(object store)
        {
            var rows = new List<object>();
            if (R.Get(store, "storeService") is IEnumerable services)
            {
                foreach (var s in services)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        ["id"] = R.Str(s, "id"),
                        ["name"] = R.Str(s, "displayName"),
                        ["cost"] = R.Int(s, "cost"),
                        ["using"] = R.Get(s, "isUsing") is bool u && u,
                        ["unlocked"] = R.Get(s, "unlocked") is bool un && un,
                        ["mandatory"] = R.Get(s, "isMandatory") is bool m && m,
                        ["cooldown"] = R.Int(s, "currentCooldown"),
                    });
                }
            }
            return new Dictionary<string, object>
            {
                ["ok"] = rows.Count > 0,
                ["count"] = rows.Count,
                ["services"] = rows,
            };
        }

        private static Dictionary<string, object> SetService(object store, string[] args)
        {
            if (args.Length < 2) return Err("usage: act.set_service <serviceId> <0|1>");
            var id = args[0];
            var on = args[1] != "0";

            object target = null;
            if (R.Get(store, "storeService") is IEnumerable services)
            {
                foreach (var s in services)
                {
                    var sid = R.Str(s, "id");
                    if (sid != null && sid.Equals(id, StringComparison.OrdinalIgnoreCase))
                    {
                        target = s;
                        break;
                    }
                }
            }
            if (target == null) return Err($"service '{id}' not found; try op 'list_services'");

            if (R.Get(target, "isMandatory") is bool mandatory && mandatory && !on)
                return Err($"service '{id}' is mandatory and cannot be turned off");
            if (R.Get(target, "unlocked") is bool unlocked && !unlocked)
                return Err($"service '{id}' is not unlocked yet");

            var mgr = ResolveStatic("EndOfDayUIManager");
            if (mgr == null) return Err("EndOfDayUIManager is not in the scene");

            var r = TryCall(mgr, "OnToggled", target, on);
            if (r is Exception ex) return Err($"set_service {id}: {ex.GetType().Name}: {ex.Message}");

            var d = Ok($"set_service {id}={(on ? "on" : "off")}");
            d["using_now"] = R.Get(target, "isUsing");
            return d;
        }

        // ---------- read-only ----------

        private static Dictionary<string, object> Status(object store)
        {
            var d = new Dictionary<string, object>
            {
                ["ok"] = true,
                ["day"] = R.Int(R.Static("StoreStation", "instance"), "dayCounter"),
                ["cash"] = R.Int(store, "playerCash"),
                ["client_arrived"] = R.Get(store, "isClientArrived") is bool b && b,
                ["can_start_day"] = AsBool(TryCall(store, "CanStartDay")),
                ["can_end_day"] = AsBool(TryCall(store, "CanEndDay")),
                ["can_sell_from_table"] = AsBool(TryCall(store, "CanSellItemFromTable", false)),
                ["can_buy_from_table"] = AsBool(TryCall(store, "CanBuyItemFromTable")),
                ["can_dismiss_client"] = AsBool(TryCall(store, "CanDismissCurrentClient")),
            };
            return d;
        }

        private static Dictionary<string, object> BargainTypes()
        {
            var t = R.Type("BargainType");
            var rows = new List<object>();
            if (t != null && t.IsEnum)
            {
                var mgr = BargainManager();
                foreach (var name in Enum.GetNames(t))
                {
                    var row = new Dictionary<string, object> { ["name"] = name };
                    if (mgr != null)
                    {
                        var chance = new Dictionary<string, object>();
                        foreach (var pct in new[] { 10, 25, 50, 75 })
                        {
                            var v = TryCall(mgr, "GetBargainSuccessChance", Enum.Parse(t, name), pct);
                            chance[pct + "%"] = v is int i ? i : (object)null;
                        }
                        row["success_chance"] = chance;
                    }
                    rows.Add(row);
                }
            }
            return new Dictionary<string, object>
            {
                ["ok"] = rows.Count > 0,
                ["manager"] = BargainManager() != null ? "found" : "missing",
                ["types"] = rows,
                ["error"] = rows.Count == 0 ? "BargainType enum not found" : null,
            };
        }

        // ---------- calls ----------

        private static Dictionary<string, object> Guarded(object store, string canMethod, string doMethod, string label)
        {
            var can = TryCall(store, canMethod);
            if (can is bool ok && !ok)
                return Err($"{label}: precondition {canMethod}() == false");

            var r = TryCall(store, doMethod);
            if (r is Exception ex)
                return Err($"{label}: {ex.GetType().Name}: {ex.Message}");

            var d = Ok(label);
            d["after"] = Status(store);
            return d;
        }

        private static Dictionary<string, object> Call(object target, string method, string label, params object[] args)
        {
            var r = TryCall(target, method, args);
            if (r is Exception ex)
                return Err($"{label}: {ex.GetType().Name}: {ex.Message}");
            return Ok(label);
        }

        private static Dictionary<string, object> Bargain(string[] args)
        {
            var t = R.Type("BargainType");
            var mgr = BargainManager();
            if (t == null || mgr == null) return Err("bargain manager not available");
            if (args.Length < 2) return Err("usage: act.bargain <typeName> <10|25|50|75>");

            object type;
            try { type = Enum.Parse(t, args[0], true); }
            catch { return Err($"unknown bargain type '{args[0]}'; try op 'bargain_types'"); }

            if (!int.TryParse(args[1], out var pct)) return Err("percent must be 10/25/50/75");

            var r = TryCall(mgr, "OnBargainButton", type, pct);
            if (r is Exception ex) return Err($"bargain: {ex.GetType().Name}: {ex.Message}");
            return Ok($"bargain {args[0]} {pct}%");
        }

        // ---------- reflection plumbing ----------

        private static object BargainManager()
        {
            var t = R.Type("BargainUIManager");
            if (t == null) return null;
            var prop = t.GetProperty("Instance", F);
            if (prop != null) return prop.GetValue(null);
            var field = t.GetField("instance", F) ?? t.GetField("Instance", F);
            return field?.GetValue(null);
        }

        /// <summary>Public wrapper so other helpers (Inventory) can reuse the same invocation path.</summary>
        public static object SafeCall(object target, string method, params object[] args) =>
            TryCall(target, method, args);

        private static object TryCall(object target, string method, params object[] args)
        {
            if (target == null) return new InvalidOperationException("target is null");
            try
            {
                var mi = target.GetType()
                    .GetMethods(F)
                    .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
                if (mi == null) return new MissingMethodException($"{target.GetType().Name}.{method}/{args.Length}");
                return mi.Invoke(target, args);
            }
            catch (TargetInvocationException ex)
            {
                return ex.InnerException ?? ex;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static bool AsBool(object v) => v is bool b && b;

        private static Dictionary<string, object> Ok(string label) =>
            new Dictionary<string, object> { ["ok"] = true, ["did"] = label };

        private static Dictionary<string, object> Err(string message) =>
            new Dictionary<string, object> { ["ok"] = false, ["error"] = message };
    }
}
