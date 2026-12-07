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
                    return Call(store, "DismissCurrentClient", "dismiss_client", false, true, false);

                case "act.bargain":
                    return Bargain(args);

                default:
                    return Err("unknown op: " + op);
            }
        }

        // ---------- UI layer (the real entry points live here) ----------

        // UI components are singletons with an ``Instance`` property; the shop door state
        // lives on StoreShutterButton, not on PlayerStore.
        private static readonly Dictionary<string, HashSet<string>> UiWhitelist =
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
            };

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

            var ints = new List<object>();
            for (int i = 2; i < args.Length; i++)
                if (int.TryParse(args[i], out var v)) ints.Add(v);

            var r = TryCall(target, method, ints.ToArray());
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
            return new Dictionary<string, object>
            {
                ["ok"] = value != null,
                ["field"] = spec,
                ["value"] = value?.ToString(),
                ["type"] = value?.GetType().Name,
            };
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
