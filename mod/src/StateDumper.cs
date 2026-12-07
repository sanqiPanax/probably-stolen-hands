using System;
using System.Collections;
using System.Collections.Generic;

namespace SpireHands
{
    /// <summary>
    /// Reads the live shop state through reflection.
    /// Read-only by construction: nothing here writes a field or calls a mutating method.
    /// </summary>
    internal static class StateDumper
    {
        public static Dictionary<string, object> Dump()
        {
            var store = R.Static("PlayerStore", "instance");
            var station = R.Static("StoreStation", "instance");
            var sec = R.Get(store, "secData");

            int day = station != null ? R.Int(station, "dayCounter") : -1;

            var root = new Dictionary<string, object>
            {
                ["ok"] = true,
                ["source"] = "memory",
                ["ready"] = store != null && station != null,
                ["meta"] = new Dictionary<string, object>
                {
                    ["day"] = day,
                    ["weekday"] = day > 0 ? Weekday(day) : null,
                    ["difficulty"] = R.Str(store, "difficultyId"),
                    ["scenario"] = R.Str(store, "startScenarioId"),
                },
                ["money"] = new Dictionary<string, object>
                {
                    ["cash"] = R.Int(store, "playerCash"),
                    ["wild_favor"] = R.Int(store, "wildFavor"),
                    ["rent"] = new Dictionary<string, object>
                    {
                        ["due_in_days"] = R.Int(store, "dayUntilRent"),
                        ["amount"] = R.Int(store, "rentValue"),
                        ["starting"] = R.Int(store, "startingRent"),
                        ["temporary"] = R.Int(store, "temporaryRent"),
                    },
                    ["loan"] = new Dictionary<string, object>
                    {
                        ["due_in_days"] = R.Int(store, "dayUntilLoan"),
                        ["amount"] = R.Int(store, "loanValue"),
                    },
                },
                ["risk"] = Risk(sec, store),
                ["shop"] = new Dictionary<string, object>
                {
                    ["attractiveness_raw"] = R.Int(store, "baseStoreAttractiveness")
                                            + R.Int(store, "projectorAttractivenessBonus"),
                    ["days_without_insurance"] = R.Int(store, "dayWithoutInsurance"),
                    ["last_theft_day"] = R.Int(store, "lastTheftDay"),
                    ["last_inspection_loss_day"] = R.Int(store, "lastInspectionLossDay"),
                    ["days_since_vandalism"] = R.Int(store, "daySinceLastVandalism"),
                },
                ["client"] = Client(store),
            };
            return root;
        }

        private static Dictionary<string, object> Risk(object sec, object store)
        {
            var risk = new Dictionary<string, object>
            {
                ["evidence"] = R.Int(sec, "evidenceLevel"),
                ["state"] = R.Int(sec, "state"),
                ["crime_now"] = CrimeMap(sec, "crimeAmount"),
                ["crime_historical"] = CrimeMap(sec, "crimeAmountTotal"),
                ["trackers"] = new Dictionary<string, object>
                {
                    ["dirty_water"] = R.Int(sec, "dirtyWaterTracker"),
                    ["mislabeled_water"] = R.Int(sec, "mislabeledWaterTracker"),
                    ["bad_chem_fraud"] = R.Int(sec, "badChemTrackerFraud"),
                    ["bad_chem_endangerment"] = R.Int(sec, "badChemTrackerEndangerment"),
                    ["bribe"] = R.Int(sec, "bribeTracker"),
                    ["bad_ammo"] = R.Int(sec, "badAmmoTracker"),
                    ["legal_ammo"] = R.Int(sec, "badAmmoTrackerLegal"),
                    ["endangerment_item"] = R.Int(sec, "endangermentItemTracker"),
                },
                ["reputation"] = Reputations(store),
            };
            return risk;
        }

        private static Dictionary<string, object> CrimeMap(object sec, string field)
        {
            var map = new Dictionary<string, object>();
            var types = R.Get(sec, "crimeTypes") as IList;
            var amounts = R.Get(sec, field) as IList;
            if (types == null || amounts == null) return map;
            int n = Math.Min(types.Count, amounts.Count);
            for (int i = 0; i < n; i++)
            {
                var key = types[i] as string ?? ("TYPE_" + i);
                map[key] = amounts[i] is int v ? v : 0;
            }
            return map;
        }

        private static Dictionary<string, object> Reputations(object store)
        {
            var map = new Dictionary<string, object>();
            if (!(R.Get(store, "storeReputations") is IEnumerable reps)) return map;
            foreach (var rep in reps)
            {
                var id = R.Str(rep, "factionId");
                if (id == null) continue;
                var amount = R.Get(rep, "amount");
                map[id] = amount is double d ? Math.Round(d, 2) : amount;
            }
            return map;
        }

        private static Dictionary<string, object> Client(object store)
        {
            var client = new Dictionary<string, object>
            {
                ["arrived"] = R.Get(store, "isClientArrived") is bool b && b,
                ["being_arrested"] = R.Get(store, "isClientBeingArrested") is bool a && a,
            };

            var negotiated = R.Get(store, "currentNegociatedItem");
            client["negotiating"] = negotiated != null;
            if (negotiated != null)
            {
                client["negotiated_item"] = R.Str(negotiated, "name");
                client["negotiated_unit_value"] = R.Int(negotiated, "unitValue");
            }
            return client;
        }

        private static string Weekday(int day)
        {
            string[] names = { "MON", "TUE", "WED", "THU", "FRI", "SAT", "SUN" };
            return names[(day - 1) % 7];
        }
    }
}
