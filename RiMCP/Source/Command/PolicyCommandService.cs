using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using RimWorld;
using RiMCP.Bridge;
using RiMCP.Read;
using Verse;

namespace RiMCP.Command
{
    // Read, create, rename, delete, and edit Apparel, Food, Drug, and Reading policies.
    internal static class PolicyCommandService
    {
        public static BridgeResponse ListPolicies(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null)
            {
                throw new BridgeException(409, "No game is loaded.");
            }

            string kind = context.Request.Get("kind");
            string norm = string.IsNullOrWhiteSpace(kind) ? "all" : kind.Trim().ToLowerInvariant();
            if (norm != "all" && norm != "apparel" && norm != "food" && norm != "drug" && norm != "reading")
            {
                throw new BridgeException(400, "Field 'kind' must be apparel, food, drug, reading, or all.");
            }

            Dictionary<string, object> data = new Dictionary<string, object>();
            if (norm == "all" || norm == "apparel")
            {
                OutfitDatabase db = Current.Game.outfitDatabase;
                ApparelPolicy defPol = db == null ? null : db.DefaultOutfit();
                data["apparel"] = db == null ? new object[0] : db.AllOutfits.Select(p => SerializeApparelPolicy(p, p == defPol)).ToArray();
            }
            if (norm == "all" || norm == "food")
            {
                FoodRestrictionDatabase db = Current.Game.foodRestrictionDatabase;
                FoodPolicy defPol = db == null ? null : db.DefaultFoodRestriction();
                data["food"] = db == null ? new object[0] : db.AllFoodRestrictions.Select(p => SerializeFoodPolicy(p, p == defPol)).ToArray();
            }
            if (norm == "all" || norm == "drug")
            {
                DrugPolicyDatabase db = Current.Game.drugPolicyDatabase;
                DrugPolicy defPol = db == null ? null : db.DefaultDrugPolicy();
                data["drug"] = db == null ? new object[0] : db.AllPolicies.Select(p => SerializeDrugPolicy(p, p == defPol)).ToArray();
            }
            if (norm == "all" || norm == "reading")
            {
                ReadingPolicyDatabase db = Current.Game.readingPolicyDatabase;
                ReadingPolicy defPol = db == null ? null : db.DefaultReadingPolicy();
                data["reading"] = db == null ? new object[0] : db.AllReadingPolicies.Select(p => SerializeReadingPolicy(p, p == defPol)).ToArray();
            }

            return ReadEnvelope.Ok(context, data);
        }

        public static BridgeResponse EditPolicy(BridgeRequest request, RouteMatch route)
        {
            EditPolicyBody body = CommandUtil.ReadBody<EditPolicyBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null)
            {
                throw new CommandException(409, "No game is loaded.");
            }

            if (string.IsNullOrWhiteSpace(body.Kind))
            {
                throw new CommandException(400, "Missing required field 'kind' (apparel, food, drug, or reading).");
            }
            string kind = body.Kind.Trim().ToLowerInvariant();
            switch (kind)
            {
                case "apparel": return EditApparelPolicy(context, body);
                case "food": return EditFoodPolicy(context, body);
                case "drug": return EditDrugPolicy(context, body);
                case "reading": return EditReadingPolicy(context, body);
                default:
                    throw new CommandException(400, "Field 'kind' must be apparel, food, drug, or reading.");
            }
        }

        private static BridgeResponse EditApparelPolicy(CommandContext context, EditPolicyBody body)
        {
            OutfitDatabase db = Current.Game.outfitDatabase;
            if (db == null) throw new CommandException(409, "Apparel policy database is unavailable.");

            ApparelPolicy policy = ResolveByIdOrLabel(db.AllOutfits, body.PolicyId, body.Create == true ? null : body.Label);
            bool created = false;
            bool changed = false;

            if (body.Delete == true)
            {
                if (policy == null) throw new CommandException(404, "Apparel policy not found to delete.");
                AcceptanceReport del = db.TryDelete(policy);
                if (!del.Accepted) throw new CommandException(409, string.IsNullOrWhiteSpace(del.Reason) ? "Policy cannot be deleted (may be in use)." : del.Reason.StripTags());
                AgentLog.Done("Deleted apparel policy '" + policy.label + "'");
                return CommandEnvelope.Ok(context, true, Dto.Obj(Dto.Field("deleted", true), Dto.Field("label", policy.label)));
            }

            if (policy == null)
            {
                if (body.Create != true) throw new CommandException(404, "Apparel policy not found. Pass create=true to make a new one.");
                policy = db.MakeNewOutfit();
                created = true;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(body.Label) && policy.label != body.Label.Trim())
            {
                policy.label = body.Label.Trim();
                changed = true;
            }
            if (body.SetDefault == true && db.DefaultOutfit() != policy)
            {
                db.SetDefault(policy);
                changed = true;
            }

            List<object> entries = new List<object>();
            changed |= ApplyThingFilterEdits(policy.filter, null, body, entries);

            if (changed) AgentLog.Done((created ? "Created" : "Updated") + " apparel policy '" + policy.label + "'");
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("created", created),
                Dto.Field("entries", entries.Count > 0 ? entries.ToArray() : null),
                Dto.Field("policy", SerializeApparelPolicy(policy, db.DefaultOutfit() == policy))));
        }

        private static BridgeResponse EditFoodPolicy(CommandContext context, EditPolicyBody body)
        {
            FoodRestrictionDatabase db = Current.Game.foodRestrictionDatabase;
            if (db == null) throw new CommandException(409, "Food policy database is unavailable.");

            FoodPolicy policy = ResolveByIdOrLabel(db.AllFoodRestrictions, body.PolicyId, body.Create == true ? null : body.Label);
            bool created = false;
            bool changed = false;

            if (body.Delete == true)
            {
                if (policy == null) throw new CommandException(404, "Food policy not found to delete.");
                AcceptanceReport del = db.TryDelete(policy);
                if (!del.Accepted) throw new CommandException(409, string.IsNullOrWhiteSpace(del.Reason) ? "Policy cannot be deleted (may be in use)." : del.Reason.StripTags());
                AgentLog.Done("Deleted food policy '" + policy.label + "'");
                return CommandEnvelope.Ok(context, true, Dto.Obj(Dto.Field("deleted", true), Dto.Field("label", policy.label)));
            }

            if (policy == null)
            {
                if (body.Create != true) throw new CommandException(404, "Food policy not found. Pass create=true to make a new one.");
                policy = db.MakeNewFoodRestriction();
                created = true;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(body.Label) && policy.label != body.Label.Trim())
            {
                policy.label = body.Label.Trim();
                changed = true;
            }
            if (body.SetDefault == true && db.DefaultFoodRestriction() != policy)
            {
                db.SetDefault(policy);
                changed = true;
            }

            List<object> entries = new List<object>();
            changed |= ApplyThingFilterEdits(policy.filter, null, body, entries);

            if (changed) AgentLog.Done((created ? "Created" : "Updated") + " food policy '" + policy.label + "'");
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("created", created),
                Dto.Field("entries", entries.Count > 0 ? entries.ToArray() : null),
                Dto.Field("policy", SerializeFoodPolicy(policy, db.DefaultFoodRestriction() == policy))));
        }

        private static BridgeResponse EditReadingPolicy(CommandContext context, EditPolicyBody body)
        {
            ReadingPolicyDatabase db = Current.Game.readingPolicyDatabase;
            if (db == null) throw new CommandException(409, "Reading policy database is unavailable.");

            ReadingPolicy policy = ResolveByIdOrLabel(db.AllReadingPolicies, body.PolicyId, body.Create == true ? null : body.Label);
            bool created = false;
            bool changed = false;

            if (body.Delete == true)
            {
                if (policy == null) throw new CommandException(404, "Reading policy not found to delete.");
                AcceptanceReport del = db.TryDelete(policy);
                if (!del.Accepted) throw new CommandException(409, string.IsNullOrWhiteSpace(del.Reason) ? "Policy cannot be deleted (may be in use)." : del.Reason.StripTags());
                AgentLog.Done("Deleted reading policy '" + policy.label + "'");
                return CommandEnvelope.Ok(context, true, Dto.Obj(Dto.Field("deleted", true), Dto.Field("label", policy.label)));
            }

            if (policy == null)
            {
                if (body.Create != true) throw new CommandException(404, "Reading policy not found. Pass create=true to make a new one.");
                policy = db.MakeNewReadingPolicy();
                created = true;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(body.Label) && policy.label != body.Label.Trim())
            {
                policy.label = body.Label.Trim();
                changed = true;
            }
            if (body.SetDefault == true && db.DefaultReadingPolicy() != policy)
            {
                db.SetDefault(policy);
                changed = true;
            }

            List<object> entries = new List<object>();
            changed |= ApplyThingFilterEdits(policy.defFilter, null, body, entries);

            if (changed) AgentLog.Done((created ? "Created" : "Updated") + " reading policy '" + policy.label + "'");
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("created", created),
                Dto.Field("entries", entries.Count > 0 ? entries.ToArray() : null),
                Dto.Field("policy", SerializeReadingPolicy(policy, db.DefaultReadingPolicy() == policy))));
        }

        private static BridgeResponse EditDrugPolicy(CommandContext context, EditPolicyBody body)
        {
            DrugPolicyDatabase db = Current.Game.drugPolicyDatabase;
            if (db == null) throw new CommandException(409, "Drug policy database is unavailable.");

            DrugPolicy policy = ResolveByIdOrLabel(db.AllPolicies, body.PolicyId, body.Create == true ? null : body.Label);
            bool created = false;
            bool changed = false;

            if (body.Delete == true)
            {
                if (policy == null) throw new CommandException(404, "Drug policy not found to delete.");
                AcceptanceReport del = db.TryDelete(policy);
                if (!del.Accepted) throw new CommandException(409, string.IsNullOrWhiteSpace(del.Reason) ? "Policy cannot be deleted (may be in use)." : del.Reason.StripTags());
                AgentLog.Done("Deleted drug policy '" + policy.label + "'");
                return CommandEnvelope.Ok(context, true, Dto.Obj(Dto.Field("deleted", true), Dto.Field("label", policy.label)));
            }

            if (policy == null)
            {
                if (body.Create != true) throw new CommandException(404, "Drug policy not found. Pass create=true to make a new one.");
                policy = db.MakeNewDrugPolicy();
                created = true;
                changed = true;
            }

            if (!string.IsNullOrWhiteSpace(body.Label) && policy.label != body.Label.Trim())
            {
                policy.label = body.Label.Trim();
                changed = true;
            }
            if (body.SetDefault == true && db.DefaultDrugPolicy() != policy)
            {
                db.SetDefault(policy);
                changed = true;
            }

            if (body.DrugEntries != null)
            {
                foreach (DrugEntryBody spec in body.DrugEntries)
                {
                    if (spec == null || string.IsNullOrWhiteSpace(spec.DrugDefName)) continue;
                    ThingDef drugDef = DefDatabase<ThingDef>.GetNamedSilentFail(spec.DrugDefName.Trim());
                    if (drugDef == null || !drugDef.IsDrug)
                    {
                        throw new CommandException(404, "Unknown drug ThingDef: " + spec.DrugDefName);
                    }
                    DrugPolicyEntry entry = null;
                    for (int i = 0; i < policy.Count; i++)
                    {
                        if (policy[i] != null && policy[i].drug == drugDef)
                        {
                            entry = policy[i];
                            break;
                        }
                    }
                    if (entry == null)
                    {
                        throw new CommandException(404, "Drug '" + drugDef.defName + "' is not present in this drug policy.");
                    }
                    if (spec.AllowedForAddiction.HasValue && entry.allowedForAddiction != spec.AllowedForAddiction.Value)
                    {
                        entry.allowedForAddiction = spec.AllowedForAddiction.Value;
                        changed = true;
                    }
                    if (spec.AllowedForJoy.HasValue && entry.allowedForJoy != spec.AllowedForJoy.Value)
                    {
                        entry.allowedForJoy = spec.AllowedForJoy.Value;
                        changed = true;
                    }
                    if (spec.AllowScheduled.HasValue && entry.allowScheduled != spec.AllowScheduled.Value)
                    {
                        entry.allowScheduled = spec.AllowScheduled.Value;
                        changed = true;
                    }
                    if (spec.DaysFrequency.HasValue)
                    {
                        float freq = Math.Max(0.1f, Math.Min(25f, spec.DaysFrequency.Value));
                        if (Math.Abs(entry.daysFrequency - freq) > 0.001f)
                        {
                            entry.daysFrequency = freq;
                            changed = true;
                        }
                    }
                    if (spec.OnlyIfMoodBelow.HasValue)
                    {
                        float mood = Math.Max(0f, Math.Min(1f, spec.OnlyIfMoodBelow.Value));
                        if (Math.Abs(entry.onlyIfMoodBelow - mood) > 0.001f)
                        {
                            entry.onlyIfMoodBelow = mood;
                            changed = true;
                        }
                    }
                    if (spec.OnlyIfJoyBelow.HasValue)
                    {
                        float joy = Math.Max(0f, Math.Min(1f, spec.OnlyIfJoyBelow.Value));
                        if (Math.Abs(entry.onlyIfJoyBelow - joy) > 0.001f)
                        {
                            entry.onlyIfJoyBelow = joy;
                            changed = true;
                        }
                    }
                    if (spec.TakeToInventory.HasValue)
                    {
                        int count = Math.Max(0, Math.Min(25, spec.TakeToInventory.Value));
                        if (entry.takeToInventory != count)
                        {
                            entry.takeToInventory = count;
                            changed = true;
                        }
                    }
                }
            }

            if (changed) AgentLog.Done((created ? "Created" : "Updated") + " drug policy '" + policy.label + "'");
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("created", created),
                Dto.Field("policy", SerializeDrugPolicy(policy, db.DefaultDrugPolicy() == policy))));
        }

        internal static bool ApplyThingFilterEdits(ThingFilter filter, ThingFilter limit, IFilterEditBody body, List<object> entries)
        {
            if (filter == null) return false;
            if (body.AllowAll == true && body.DisallowAll == true)
            {
                throw new CommandException(400, "allowAll and disallowAll cannot both be true.");
            }

            bool changed = false;
            if (body.AllowAll == true)
            {
                changed |= ZoneCommandService.ChangeItemsOnly(filter, f => f.SetAllowAll(limit));
            }
            if (body.DisallowAll == true)
            {
                changed |= ZoneCommandService.ChangeItemsOnly(filter, f => f.SetDisallowAll());
            }
            foreach (string name in body.Allow ?? new string[0])
            {
                changed |= ZoneCommandService.ApplyEntry(filter, limit, name, true, entries);
            }
            foreach (string name in body.Disallow ?? new string[0])
            {
                changed |= ZoneCommandService.ApplyEntry(filter, limit, name, false, entries);
            }

            if (body.HpMin.HasValue || body.HpMax.HasValue)
            {
                FloatRange cur = filter.AllowedHitPointsPercents;
                float min = Math.Max(0f, Math.Min(1f, body.HpMin ?? cur.min));
                float max = Math.Max(0f, Math.Min(1f, body.HpMax ?? cur.max));
                if (min > max) throw new CommandException(400, "hpMin must be <= hpMax.");
                FloatRange next = new FloatRange(min, max);
                if (cur != next)
                {
                    filter.AllowedHitPointsPercents = next;
                    changed = true;
                }
            }

            if (!string.IsNullOrWhiteSpace(body.QualityMin) || !string.IsNullOrWhiteSpace(body.QualityMax))
            {
                QualityRange cur = filter.AllowedQualityLevels;
                QualityCategory minQ = string.IsNullOrWhiteSpace(body.QualityMin) ? cur.min : ParseQuality(body.QualityMin);
                QualityCategory maxQ = string.IsNullOrWhiteSpace(body.QualityMax) ? cur.max : ParseQuality(body.QualityMax);
                if (minQ > maxQ) throw new CommandException(400, "qualityMin must be <= qualityMax.");
                QualityRange next = new QualityRange(minQ, maxQ);
                if (cur != next)
                {
                    filter.AllowedQualityLevels = next;
                    changed = true;
                }
            }

            return changed;
        }

        internal static QualityCategory ParseQuality(string value)
        {
            string match = Enum.GetNames(typeof(QualityCategory))
                .FirstOrDefault(n => string.Equals(n, value.Trim(), StringComparison.OrdinalIgnoreCase));
            if (match == null)
            {
                throw new CommandException(400, "Invalid quality '" + value + "'. Valid: " + string.Join(", ", Enum.GetNames(typeof(QualityCategory))));
            }
            return (QualityCategory)Enum.Parse(typeof(QualityCategory), match);
        }

        internal static object SerializeThingFilter(ThingFilter filter)
        {
            if (filter == null) return null;
            string[] specialOff = DefDatabase<SpecialThingFilterDef>.AllDefsListForReading
                .Where(sf => sf != null && sf.configurable && !filter.Allows(sf))
                .Select(sf => sf.defName)
                .ToArray();
            return Dto.Obj(
                Dto.Field("summary", filter.Summary),
                Dto.Field("allowedDefCount", filter.AllowedDefCount),
                Dto.Field("hpRange", Dto.Obj(
                    Dto.Field("min", Math.Round(filter.AllowedHitPointsPercents.min, 3)),
                    Dto.Field("max", Math.Round(filter.AllowedHitPointsPercents.max, 3)))),
                Dto.Field("qualityRange", Dto.Obj(
                    Dto.Field("min", filter.AllowedQualityLevels.min.ToString()),
                    Dto.Field("max", filter.AllowedQualityLevels.max.ToString()))),
                Dto.Field("specialFiltersOff", specialOff.Length > 0 ? specialOff : null));
        }

        private static object SerializeApparelPolicy(ApparelPolicy p, bool isDefault)
        {
            return Dto.Obj(
                Dto.Field("id", p.GetUniqueLoadID()),
                Dto.Field("numericId", p.id),
                Dto.Field("label", p.label),
                Dto.Field("isDefault", isDefault),
                Dto.Field("filter", SerializeThingFilter(p.filter)));
        }

        private static object SerializeFoodPolicy(FoodPolicy p, bool isDefault)
        {
            return Dto.Obj(
                Dto.Field("id", p.GetUniqueLoadID()),
                Dto.Field("numericId", p.id),
                Dto.Field("label", p.label),
                Dto.Field("isDefault", isDefault),
                Dto.Field("filter", SerializeThingFilter(p.filter)));
        }

        private static object SerializeReadingPolicy(ReadingPolicy p, bool isDefault)
        {
            return Dto.Obj(
                Dto.Field("id", p.GetUniqueLoadID()),
                Dto.Field("numericId", p.id),
                Dto.Field("label", p.label),
                Dto.Field("isDefault", isDefault),
                Dto.Field("filter", SerializeThingFilter(p.defFilter)));
        }

        private static object SerializeDrugPolicy(DrugPolicy p, bool isDefault)
        {
            List<object> entries = new List<object>();
            for (int i = 0; i < p.Count; i++)
            {
                DrugPolicyEntry e = p[i];
                if (e == null || e.drug == null) continue;
                entries.Add(Dto.Obj(
                    Dto.Field("drugDefName", e.drug.defName),
                    Dto.Field("label", e.drug.label),
                    Dto.Field("allowedForAddiction", e.allowedForAddiction),
                    Dto.Field("allowedForJoy", e.allowedForJoy),
                    Dto.Field("allowScheduled", e.allowScheduled),
                    Dto.Field("daysFrequency", Math.Round(e.daysFrequency, 2)),
                    Dto.Field("onlyIfMoodBelow", Math.Round(e.onlyIfMoodBelow, 2)),
                    Dto.Field("onlyIfJoyBelow", Math.Round(e.onlyIfJoyBelow, 2)),
                    Dto.Field("takeToInventory", e.takeToInventory)));
            }
            return Dto.Obj(
                Dto.Field("id", p.GetUniqueLoadID()),
                Dto.Field("numericId", p.id),
                Dto.Field("label", p.label),
                Dto.Field("isDefault", isDefault),
                Dto.Field("entries", entries.ToArray()));
        }

        private static T ResolveByIdOrLabel<T>(IEnumerable<T> items, string policyId, string label) where T : Policy
        {
            if (items == null) return null;
            if (!string.IsNullOrWhiteSpace(policyId))
            {
                string id = policyId.Trim();
                return items.FirstOrDefault(p =>
                    string.Equals(p.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.id.ToString(), id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(p.label, id, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(label))
            {
                string lbl = label.Trim();
                return items.FirstOrDefault(p => string.Equals(p.label, lbl, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        internal interface IFilterEditBody
        {
            bool? AllowAll { get; }
            bool? DisallowAll { get; }
            string[] Allow { get; }
            string[] Disallow { get; }
            float? HpMin { get; }
            float? HpMax { get; }
            string QualityMin { get; }
            string QualityMax { get; }
        }

        [DataContract]
        private sealed class DrugEntryBody
        {
            [DataMember(Name = "drugDefName")] public string DrugDefName { get; set; }
            [DataMember(Name = "allowedForAddiction")] public bool? AllowedForAddiction { get; set; }
            [DataMember(Name = "allowedForJoy")] public bool? AllowedForJoy { get; set; }
            [DataMember(Name = "allowScheduled")] public bool? AllowScheduled { get; set; }
            [DataMember(Name = "daysFrequency")] public float? DaysFrequency { get; set; }
            [DataMember(Name = "onlyIfMoodBelow")] public float? OnlyIfMoodBelow { get; set; }
            [DataMember(Name = "onlyIfJoyBelow")] public float? OnlyIfJoyBelow { get; set; }
            [DataMember(Name = "takeToInventory")] public int? TakeToInventory { get; set; }
        }

        [DataContract]
        private sealed class EditPolicyBody : IFilterEditBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "kind")] public string Kind { get; set; }
            [DataMember(Name = "policyId")] public string PolicyId { get; set; }
            [DataMember(Name = "create")] public bool? Create { get; set; }
            [DataMember(Name = "delete")] public bool? Delete { get; set; }
            [DataMember(Name = "label")] public string Label { get; set; }
            [DataMember(Name = "setDefault")] public bool? SetDefault { get; set; }
            [DataMember(Name = "allowAll")] public bool? AllowAll { get; set; }
            [DataMember(Name = "disallowAll")] public bool? DisallowAll { get; set; }
            [DataMember(Name = "allow")] public string[] Allow { get; set; }
            [DataMember(Name = "disallow")] public string[] Disallow { get; set; }
            [DataMember(Name = "hpMin")] public float? HpMin { get; set; }
            [DataMember(Name = "hpMax")] public float? HpMax { get; set; }
            [DataMember(Name = "qualityMin")] public string QualityMin { get; set; }
            [DataMember(Name = "qualityMax")] public string QualityMax { get; set; }
            [DataMember(Name = "drugEntries")] public DrugEntryBody[] DrugEntries { get; set; }
        }
    }
}
