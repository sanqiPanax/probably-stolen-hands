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
                    return PlaceForSale(args);

                case "act.sell_item":
                {
                    if (args.Length == 0 || !int.TryParse(args[0], out var suid))
                        return Err("usage: act.sell_item <uniqueId>");
                    var sit = Inventory.Find(suid);
                    if (sit == null) return Err($"no item with uniqueId {suid}");
                    var sr = TryCall(store, "SellItem", sit);
                    if (sr is Exception sex) return Err($"sell_item: {sex.GetType().Name}: {sex.Message}");
                    var sd = Ok($"sell_item {suid}");
                    sd["after"] = Status(store);
                    return sd;
                }

                case "act.accept_barter":
                {
                    var br = TryCall(store, "AcceptBarter");
                    if (br is Exception bex) return Err($"accept_barter: {bex.GetType().Name}: {bex.Message}");
                    var bd = Ok("accept_barter");
                    bd["after"] = Status(store);
                    return bd;
                }

                case "act.client_offer_add":
                {
                    var ar = TryCall(store, "AddClientSellingItemToTable");
                    if (ar is Exception aex) return Err($"client_offer_add: {aex.GetType().Name}: {aex.Message}");
                    var ad = Ok("client_offer_add");
                    ad["after"] = Status(store);
                    return ad;
                }

                case "act.client_offer_remove":
                {
                    var rr = TryCall(store, "RemoveClientSellingItemFromTable");
                    if (rr is Exception rex) return Err($"client_offer_remove: {rex.GetType().Name}: {rex.Message}");
                    var rd = Ok("client_offer_remove");
                    rd["after"] = Status(store);
                    return rd;
                }

                case "act.remove_from_table":
                    return MoveItem(args, "MoveItemToInventory", "remove_from_table", null);

                case "act.move_to_showcase":
                    return MoveItem(args, "MoveItemToDisplayCase", "move_to_showcase", null);

                case "act.move_to_afterhours":
                    return MoveItem(args, "MoveItemToAfterhours", "move_to_afterhours", null);

                case "act.set_service":
                    return SetService(store, args);

                case "act.end_of_day_open":
                    return EndOfDayAction("OpenUI", "end_of_day_open");

                case "act.end_of_day_confirm":
                    return EndOfDayAction("OnEndDayButtonClick", "end_of_day_confirm");

                case "act.open_shutter":
                    return Guarded(store, "CanStartDay", "OpenShutter", "open_shutter");

                case "act.toggle_shutter":
                    return ToggleShutter();

                case "act.close_shop":
                    return CloseShop();

                case "act.buy_out_store":
                {
                    var can = TryCall(store, "CanBuyOutStore");
                    if (can is bool canBuy && !canBuy)
                        return Err("buy_out_store: CanBuyOutStore() == false");
                    if (can is Exception canEx)
                        return Err($"buy_out_store: precondition failed: {canEx.Message}");

                    var bought = TryCall(store, "BuyOutStore");
                    if (bought is Exception ex2)
                        return Err($"buy_out_store: {ex2.GetType().Name}: {ex2.Message}");

                    var d = Ok("buy_out_store");
                    d["after"] = Status(store);
                    return d;
                }

                // ---------- buying ----------

                case "act.buy_offer":
                    return BuyOffer(args, onlyThis: true);

                case "act.buy_client_offer":
                    return BuyOffer(args, onlyThis: false);

                case "act.can_accept":
                    return CanAcceptCheck(args);

                case "act.stash_hidden":
                    return MoveToStorage(args, "hiddenElement", "stash_hidden", true);

                case "act.unstash":
                    return MoveToStorage(args, "invElement", "unstash", true);

                case "act.move_to_trash":
                    return MoveItem(args, "MoveItemToTrash", "move_to_trash", null);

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
                    // CanSellItemFromTable takes a Boolean ignoreBudget — passing no argument made
                    // TryCall return MissingMethodException, which the guard silently swallowed.
                    return Guarded(store, "CanSellItemFromTable", "SellAllItemFromTable", "sell_all", false);

                case "act.buy_all":
                    return Guarded(store, "CanBuyItemFromTable", "BuyAllItemFromTable", "buy_all");

                case "act.dismiss_client":
                {
                    // The in-game button is "遣散当前顾客并呼叫下一位":
                    //   PlayerStore.TryPlayerDismissCurrentClient(callNextWhenPossible)
                    PlacedByUs.Clear();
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
                    PlacedByUs.Clear();          // new customer, new table state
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

        /// <summary>
        /// Move one item between containers through the game's own modding facade
        /// (``ModHelper.MoveItemTo*``). These are static helpers the game ships for mods, so no
        /// UI drag simulation is involved. The legacy instance method (``PlacedItemForSelling``)
        /// is only a fallback: it is a *notification hook* and NREs when called as an action.
        /// </summary>
        private static Dictionary<string, object> MoveItem(string[] args, string modHelperMethod,
            string label, string legacyMethod)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                return Err($"usage: act.{label} <uniqueId>");

            var item = Inventory.Find(uid);
            if (item == null)
                return Err($"no item with uniqueId {uid} (try op 'list_inventory')");

            var r = TryCallStatic("ModHelper", modHelperMethod, item);
            string via = "ModHelper." + modHelperMethod;

            if (r is Exception first)
            {
                if (legacyMethod == null)
                    return Err($"{label}: {first.GetType().Name}: {first.Message}");

                var store = R.Static("PlayerStore", "instance");
                r = TryCall(store, legacyMethod, item);
                via = legacyMethod;
                if (r is Exception second)
                    return Err($"{label}: {first.GetType().Name}: {first.Message}; " +
                               $"fallback {legacyMethod}: {second.GetType().Name}: {second.Message}");
            }

            var d = Ok($"{label} {uid}");
            d["via"] = via;
            d["counter_items"] = Inventory.CounterCount();
            d["item_area"] = Inventory.AreaOf(uid);
            return d;
        }

        /// <summary>
        /// End-of-day panel entry points. They live on ``EndOfDayUIManager`` (a scene singleton),
        /// not on PlayerStore: ``PlayerStore.EndDay()`` returns ok but does not advance the day.
        /// </summary>
        private static Dictionary<string, object> EndOfDayAction(string method, string label)
        {
            var manager = ResolveStatic("EndOfDayUIManager");
            if (manager == null) return Err("EndOfDayUIManager is not in the scene (close the shop first)");

            var r = TryCall(manager, method);
            if (r is Exception ex) return Err($"{label}: {ex.GetType().Name}: {ex.Message}");

            var d = Ok(label);
            d["is_open"] = R.Get(manager, "IsOpen");
            d["day"] = R.Int(R.Static("StoreStation", "instance"), "dayCounter");
            return d;
        }

        // ---------- buying + storage ----------

        /// <summary>Item ids the mod itself put on the negotiation table (so we never "buy" our own goods).</summary>
        private static readonly HashSet<int> PlacedByUs = new HashSet<int>();

        private static object EmporiumMember(string name)
            => R.Get(ResolveStatic("EmporiumEntry"), name);

        private static object MainInventory() => EmporiumMember("invElement");
        private static object HiddenInventory() => EmporiumMember("hiddenElement");
        private static object BackCounterInventory() => EmporiumMember("backInvinvElement");

        /// <summary>
        /// Buy the customer's offer.
        ///
        /// ``PlayerStore.CanBuyItemFromTable()`` only checks "client allows selling", "the table is
        /// non-empty" and "cash is enough" — **it does not check whether the goods fit**. And
        /// ``BuyItem`` deducts the money *before* moving the item, discarding the
        /// ``GraphUtils.TryAcceptAll`` result. So a full grid means "paid, goods still on the
        /// table". We therefore ask ``GraphUtils.CanAccept`` first and never buy what cannot be
        /// stored.
        /// </summary>
        private static Dictionary<string, object> BuyOffer(string[] args, bool onlyThis)
        {
            var store = R.Static("PlayerStore", "instance");
            var back = BackCounterInventory();
            var main = MainInventory();
            if (back == null || main == null) return Err("EmporiumEntry is not in the scene");

            int? wantedUid = null;
            if (onlyThis)
            {
                if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                    return Err("usage: act.buy_offer <uniqueId>");
                wantedUid = uid;
            }

            var offers = new List<object>();
            if (R.Get(back, "items") is IEnumerable seq)
                foreach (var it in seq)
                    if (it != null) offers.Add(it);

            if (offers.Count == 0) return Err("nothing on the negotiation table");

            var rows = new List<object>();
            int boughtCount = 0, cashSpent = 0;

            foreach (var item in offers)
            {
                var itemUid = R.Int(item, "uniqueId", -1);
                if (wantedUid.HasValue && wantedUid.Value != itemUid) continue;
                if (PlacedByUs.Contains(itemUid))
                {
                    rows.Add(new Dictionary<string, object> { ["unique_id"] = itemUid, ["skipped"] = "our own item" });
                    continue;
                }

                var name = R.Str(item, "name");
                var price = R.Int(item, "unitValue");

                bool fits = TryCallStatic("GraphUtils", "CanAccept", main, item) is bool ok && ok;
                if (!fits)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        ["unique_id"] = itemUid, ["name"] = name, ["price"] = price,
                        ["error"] = "does not fit in the main inventory (free space / shape)",
                    });
                    continue;
                }

                var buy = TryCall(store, "BuyItem", item);
                if (buy is Exception bex)
                {
                    rows.Add(new Dictionary<string, object>
                    {
                        ["unique_id"] = itemUid, ["name"] = name, ["error"] = bex.GetType().Name + ": " + bex.Message,
                    });
                    continue;
                }

                // BuyItem already tries to store the item, but only when the game option
                // "move bought items to inventory" is on. Finish the job ourselves.
                bool stored = true;
                if (R.Get(item, "parentInventory") == back)
                {
                    var accepted = TryCallStatic("GraphUtils", "TryAcceptAll", main, item, -1);
                    stored = accepted is int n && n > 0;
                }

                boughtCount++;
                cashSpent += price;
                rows.Add(new Dictionary<string, object>
                {
                    ["unique_id"] = itemUid, ["name"] = name, ["price"] = price, ["stored"] = stored,
                });
            }

            var d = Ok(onlyThis ? "buy_offer" : "buy_client_offer");
            d["bought"] = boughtCount;
            d["cash_spent"] = cashSpent;
            d["items"] = rows;
            d["cash"] = R.Int(store, "playerCash");
            return d;
        }

        /// <summary>Ask the game whether an item fits: main inventory, or hidden storage.</summary>
        private static Dictionary<string, object> CanAcceptCheck(string[] args)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                return Err("usage: act.can_accept <uniqueId> [hidden]");

            bool hidden = args.Length > 1 && args[1].Equals("hidden", StringComparison.OrdinalIgnoreCase);
            var item = Inventory.Find(uid);
            if (item == null) return Err($"no item with uniqueId {uid}");

            var target = hidden ? HiddenInventory() : MainInventory();
            if (target == null) return Err("EmporiumEntry is not in the scene");

            var fits = TryCallStatic("GraphUtils", "CanAccept", target, item);
            return new Dictionary<string, object>
            {
                ["ok"] = true,
                ["unique_id"] = uid,
                ["name"] = R.Str(item, "name"),
                ["target"] = hidden ? "hidden" : "inv",
                ["fits"] = fits is bool b && b,
                ["error_detail"] = fits is Exception ex ? ex.Message : null,
            };
        }

        /// <summary>Move an item into a specific EmporiumEntry storage (hidden closet / main inventory).</summary>
        private static Dictionary<string, object> MoveToStorage(string[] args, string storageMember,
            string label, bool requireFit)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                return Err($"usage: act.{label} <uniqueId>");

            var item = Inventory.Find(uid);
            if (item == null) return Err($"no item with uniqueId {uid}");
            var target = EmporiumMember(storageMember);
            if (target == null) return Err("EmporiumEntry is not in the scene");

            if (requireFit && !(TryCallStatic("GraphUtils", "CanAccept", target, item) is bool ok && ok))
                return Err($"{label}: item does not fit in {storageMember}");

            var accepted = TryCallStatic("GraphUtils", "TryAcceptAll", target, item, -1);
            if (accepted is Exception aex) return Err($"{label}: {aex.GetType().Name}: {aex.Message}");

            var d = Ok($"{label} {uid}");
            d["accepted"] = accepted;
            d["area_now"] = Inventory.AreaOf(uid);
            return d;
        }

        /// <summary>Call a method on a static type (``ModHelper`` is a static facade).</summary>
        private static object TryCallStatic(string typeName, string method, params object[] args)
        {
            var t = R.Type(typeName);
            if (t == null) return new TypeLoadException(typeName + " not found");
            try
            {
                var mi = t.GetMethods(F)
                    .FirstOrDefault(m => m.Name == method && m.GetParameters().Length == args.Length);
                if (mi == null) return new MissingMethodException($"{typeName}.{method}/{args.Length}");
                return mi.Invoke(null, args);
            }
            catch (TargetInvocationException ex) { return ex.InnerException ?? ex; }
            catch (Exception ex) { return ex; }
        }

        /// <summary>
        /// Put one item on the **negotiation table** and register it as an offer.
        ///
        /// Where the item has to go is the whole trick (read from the IL, not guessed):
        ///   store.NegociationUIManager.OnBackCounter(item)  ==  item.parentInventory == backInvinvElement
        ///   PlayerStore.SellItemFromTable()  bails out when backInvinvElement.childItems.Count == 0
        ///   PlayerStore.CanSellItemFromTable(ignoreBudget) == CanSellThisItem(currentNegociatedItem, ...)
        ///
        /// So: move to the BACK counter, then call PlacedItemForSelling so the negotiation UI
        /// picks the item up and ``currentNegociatedItem`` points at it. frontInvinv is a
        /// different surface; moving there leaves every downstream check false.
        /// </summary>
        private static Dictionary<string, object> PlaceForSale(string[] args)
        {
            if (args.Length == 0 || !int.TryParse(args[0], out var uid))
                return Err("usage: act.place_for_sale <uniqueId>");

            var store = R.Static("PlayerStore", "instance");
            var item = Inventory.Find(uid);
            if (item == null) return Err($"no item with uniqueId {uid} (try op 'list_inventory')");

            var moved = TryCallStatic("ModHelper", "MoveItemToBackCounter", item);
            string via = "MoveItemToBackCounter";
            if (moved is Exception backEx)
            {
                moved = TryCallStatic("ModHelper", "MoveItemToFrontCounter", item);
                via = "MoveItemToFrontCounter (back failed: " + backEx.Message + ")";
                if (moved is Exception frontEx) return Err($"place_for_sale: {frontEx.GetType().Name}: {frontEx.Message}");
            }

            var notify = TryCall(store, "PlacedItemForSelling", item);
            PlacedByUs.Add(uid);
            var d = Ok($"place_for_sale {uid}");
            d["via"] = via;
            d["notify"] = notify is Exception nex ? nex.GetType().Name + ": " + nex.Message : "ok";
            var neg = R.Get(store, "currentNegociatedItem");
            d["negotiated"] = R.Str(neg, "name");
            d["negotiated_id"] = R.Int(neg, "uniqueId", -1);
            d["back_items"] = Inventory.CountIn("backInv");
            d["counter_items"] = Inventory.CounterCount();
            d["can_sell"] = AsBool(TryCall(store, "CanSellItemFromTable", false));
            d["can_sell_ignore_budget"] = AsBool(TryCall(store, "CanSellItemFromTable", true));
            return d;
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
                ["shutter_closed"] = ShutterClosed(),
                ["counter_items"] = Inventory.CounterCount(),
                ["back_items"] = Inventory.CountIn("backInv"),
                ["negotiated_item"] = R.Str(R.Get(store, "currentNegociatedItem"), "name"),
                ["negotiated_value"] = R.Long(R.Get(store, "currentNegociatedItem"), "unitValue"),
                ["can_start_day"] = AsBool(TryCall(store, "CanStartDay")),
                ["can_end_day"] = AsBool(TryCall(store, "CanEndDay")),
                ["can_sell_from_table"] = AsBool(TryCall(store, "CanSellItemFromTable", false)),
                ["can_sell_ignore_budget"] = AsBool(TryCall(store, "CanSellItemFromTable", true)),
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

        private static Dictionary<string, object> Guarded(object store, string canMethod, string doMethod,
            string label, params object[] canArgs)
        {
            var can = TryCall(store, canMethod, canArgs);
            if (can is bool ok && !ok)
                return Err($"{label}: precondition {canMethod}() == false");
            if (can is Exception guardEx)
                return Err($"{label}: precondition {canMethod}() failed: {guardEx.Message}");

            var r = TryCall(store, doMethod);
            if (r is Exception ex)
                return Err($"{label}: {ex.GetType().Name}: {ex.Message}");

            var d = Ok(label);
            d["after"] = Status(store);
            return d;
        }

        /// <summary>Shop door state lives on ``StoreShutterButton.isClosed`` (a field), not on PlayerStore.</summary>
        public static bool? ShutterClosed()
        {
            var btn = ResolveStatic("StoreShutterButton");
            if (btn == null) return null;
            return R.Get(btn, "isClosed") is bool closed ? closed : (bool?)null;
        }

        /// <summary>
        /// Open when closed, ask for confirmation when open. ``OnClick`` is a toggle and cannot be
        /// used blindly: on an open shop it raises a "really close?" modal.
        /// </summary>
        private static Dictionary<string, object> ToggleShutter()
        {
            var btn = ResolveStatic("StoreShutterButton");
            if (btn == null) return Err("StoreShutterButton is not in the scene");
            var closed = ShutterClosed();

            if (closed == true)
            {
                var r = TryCall(btn, "OpenShutter");
                if (r is Exception ex) return Err($"toggle_shutter/open: {ex.GetType().Name}: {ex.Message}");
                return new Dictionary<string, object>
                {
                    ["ok"] = true, ["did"] = "open_shutter", ["was_closed"] = true,
                    ["shutter_closed"] = ShutterClosed(),
                };
            }

            var ask = TryCall(btn, "ShowConfirmCloseUI");
            if (ask is Exception askEx) return Err($"toggle_shutter/confirm: {askEx.GetType().Name}: {askEx.Message}");
            return new Dictionary<string, object>
            {
                ["ok"] = true, ["did"] = "show_confirm_close_ui", ["was_closed"] = false,
                ["needs_confirm"] = true, ["shutter_closed"] = ShutterClosed(),
            };
        }

        /// <summary>
        /// Close the shop without going through the choice-bubble index assumption:
        /// try ``EndAndClose`` first, fall back to the confirm modal.
        /// </summary>
        private static Dictionary<string, object> CloseShop()
        {
            var btn = ResolveStatic("StoreShutterButton");
            if (btn == null) return Err("StoreShutterButton is not in the scene");
            if (ShutterClosed() == true)
                return new Dictionary<string, object> { ["ok"] = true, ["did"] = "already_closed", ["shutter_closed"] = true };

            var r = TryCall(btn, "EndAndClose");
            if (r is Exception ex) return Err($"close_shop: {ex.GetType().Name}: {ex.Message}");

            return new Dictionary<string, object>
            {
                ["ok"] = true, ["did"] = "end_and_close",
                ["shutter_closed"] = ShutterClosed(),
                ["needs_confirm"] = ShutterClosed() != true,
            };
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
