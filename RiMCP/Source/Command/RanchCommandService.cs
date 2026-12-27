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
    // Livestock pen marker animal filter configuration & colony auto-slaughter caps.
    internal static class RanchCommandService
    {
        public static BridgeResponse SetPenMarker(BridgeRequest request, RouteMatch route)
        {
            SetPenMarkerBody body = CommandUtil.ReadBody<SetPenMarkerBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);
            Map map = context.Map;

            string buildingId = route["buildingId"];
            Building building = BuildingReadService.FindBuilding(map, buildingId);
            if (building == null)
            {
                throw new CommandException(404, "Pen marker building not found: " + buildingId);
            }
            CompAnimalPenMarker marker = building.TryGetComp<CompAnimalPenMarker>();
            if (marker == null || marker.AnimalFilter == null)
            {
                throw new CommandException(409, "Building '" + building.LabelShort + "' is not an animal pen marker.");
            }
            if (body.AllowAll == true && body.DisallowAll == true)
            {
                throw new CommandException(400, "allowAll and disallowAll cannot both be true.");
            }

            AgentLog.About("Change pen marker filter on " + AgentLog.Name(building), building);
            ThingFilter filter = marker.AnimalFilter;
            ThingFilter limit = AnimalPenUtility.GetFixedAnimalFilter();
            bool changed = false;

            if (body.AllowAll == true)
            {
                changed |= ZoneCommandService.ChangeItemsOnly(filter, f => f.SetAllowAll(limit));
            }
            if (body.DisallowAll == true)
            {
                changed |= ZoneCommandService.ChangeItemsOnly(filter, f => f.SetDisallowAll());
            }

            List<object> entries = new List<object>();
            foreach (string name in body.Allow ?? new string[0])
            {
                changed |= ZoneCommandService.ApplyEntry(filter, limit, name, true, entries);
            }
            foreach (string name in body.Disallow ?? new string[0])
            {
                changed |= ZoneCommandService.ApplyEntry(filter, limit, name, false, entries);
            }

            if (changed)
            {
                AgentLog.Done("Updated pen marker filter on " + AgentLog.Name(building), building);
            }
            else
            {
                AgentLog.NoChange("Pen marker filter on " + AgentLog.Name(building) + " was already as requested", building);
            }

            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("building", SummaryDto.ThingWithPosition(building)),
                Dto.Field("enclosed", marker.PenState != null && marker.PenState.Enclosed),
                Dto.Field("entries", entries.Count > 0 ? entries.ToArray() : null),
                Dto.Field("filter", PolicyCommandService.SerializeThingFilter(filter))));
        }

        public static BridgeResponse GetAutoSlaughter(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            Map map = context.Map;
            AutoSlaughterManager mgr = map.autoSlaughterManager;
            if (mgr == null)
            {
                return BridgeResponse.Error(409, "Auto-slaughter manager is not available on this map.");
            }

            // Count current colony animals per species/sex/age for immediate decision context.
            Dictionary<ThingDef, int[]> counts = new Dictionary<ThingDef, int[]>();
            foreach (Pawn p in map.mapPawns.SpawnedColonyAnimals)
            {
                if (p == null || p.def == null || p.Dead) continue;
                int[] arr;
                if (!counts.TryGetValue(p.def, out arr))
                {
                    counts[p.def] = arr = new int[5]; // total, mAdult, mYoung, fAdult, fYoung
                }
                arr[0]++;
                bool adult = p.ageTracker != null && p.ageTracker.Adult;
                if (p.gender == Gender.Male) arr[adult ? 1 : 2]++;
                else if (p.gender == Gender.Female) arr[adult ? 3 : 4]++;
            }

            List<object> configs = new List<object>();
            foreach (AutoSlaughterConfig cfg in mgr.configs)
            {
                if (cfg == null || cfg.animal == null) continue;
                int[] c;
                counts.TryGetValue(cfg.animal, out c);
                if (c == null && !cfg.AnyLimit) continue;
                configs.Add(SerializeConfig(cfg, c));
            }

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("configs", configs.ToArray())));
        }

        public static BridgeResponse SetAutoSlaughter(BridgeRequest request, RouteMatch route)
        {
            SetAutoSlaughterBody body = CommandUtil.ReadBody<SetAutoSlaughterBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);
            Map map = context.Map;

            AutoSlaughterManager mgr = map.autoSlaughterManager;
            if (mgr == null)
            {
                throw new CommandException(409, "Auto-slaughter manager is not available on this map.");
            }
            if (string.IsNullOrWhiteSpace(body.AnimalDefName))
            {
                throw new CommandException(400, "Missing required field 'animalDefName'.");
            }

            ThingDef animal = DefDatabase<ThingDef>.GetNamedSilentFail(body.AnimalDefName.Trim());
            if (animal == null)
            {
                throw new CommandException(404, "Unknown animal ThingDef: " + body.AnimalDefName);
            }
            if (animal.race == null || !animal.race.Animal)
            {
                throw new CommandException(400, "ThingDef '" + animal.defName + "' is not an animal.");
            }

            AutoSlaughterConfig cfg = mgr.configs.FirstOrDefault(c => c != null && c.animal == animal);
            if (cfg == null)
            {
                cfg = new AutoSlaughterConfig { animal = animal };
                mgr.configs.Add(cfg);
            }

            bool changed = false;
            if (body.MaxTotal.HasValue && cfg.maxTotal != ClampLimit(body.MaxTotal.Value))
            {
                cfg.maxTotal = ClampLimit(body.MaxTotal.Value);
                changed = true;
            }
            if (body.MaxMales.HasValue && cfg.maxMales != ClampLimit(body.MaxMales.Value))
            {
                cfg.maxMales = ClampLimit(body.MaxMales.Value);
                changed = true;
            }
            if (body.MaxMalesYoung.HasValue && cfg.maxMalesYoung != ClampLimit(body.MaxMalesYoung.Value))
            {
                cfg.maxMalesYoung = ClampLimit(body.MaxMalesYoung.Value);
                changed = true;
            }
            if (body.MaxFemales.HasValue && cfg.maxFemales != ClampLimit(body.MaxFemales.Value))
            {
                cfg.maxFemales = ClampLimit(body.MaxFemales.Value);
                changed = true;
            }
            if (body.MaxFemalesYoung.HasValue && cfg.maxFemalesYoung != ClampLimit(body.MaxFemalesYoung.Value))
            {
                cfg.maxFemalesYoung = ClampLimit(body.MaxFemalesYoung.Value);
                changed = true;
            }
            if (body.AllowSlaughterPregnant.HasValue && cfg.allowSlaughterPregnant != body.AllowSlaughterPregnant.Value)
            {
                cfg.allowSlaughterPregnant = body.AllowSlaughterPregnant.Value;
                changed = true;
            }
            if (body.AllowSlaughterBonded.HasValue && cfg.allowSlaughterBonded != body.AllowSlaughterBonded.Value)
            {
                cfg.allowSlaughterBonded = body.AllowSlaughterBonded.Value;
                changed = true;
            }

            if (changed)
            {
                mgr.Notify_ConfigChanged();
                AgentLog.Done("Updated auto-slaughter config for " + animal.label);
            }

            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("config", SerializeConfig(cfg, null))));
        }

        private static int ClampLimit(int value)
        {
            return value < 0 ? -1 : value;
        }

        private static object SerializeConfig(AutoSlaughterConfig cfg, int[] counts)
        {
            return Dto.Obj(
                Dto.Field("animal", ReadUtil.Def(cfg.animal)),
                Dto.Field("anyLimit", cfg.AnyLimit),
                Dto.Field("maxTotal", cfg.maxTotal),
                Dto.Field("maxMales", cfg.maxMales),
                Dto.Field("maxMalesYoung", cfg.maxMalesYoung),
                Dto.Field("maxFemales", cfg.maxFemales),
                Dto.Field("maxFemalesYoung", cfg.maxFemalesYoung),
                Dto.Field("allowSlaughterPregnant", cfg.allowSlaughterPregnant),
                Dto.Field("allowSlaughterBonded", cfg.allowSlaughterBonded),
                Dto.Field("currentCounts", counts == null ? null : Dto.Obj(
                    Dto.Field("total", counts[0]),
                    Dto.Field("males", counts[1]),
                    Dto.Field("malesYoung", counts[2]),
                    Dto.Field("females", counts[3]),
                    Dto.Field("femalesYoung", counts[4]))));
        }

        [DataContract]
        private sealed class SetPenMarkerBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "allowAll")] public bool? AllowAll { get; set; }
            [DataMember(Name = "disallowAll")] public bool? DisallowAll { get; set; }
            [DataMember(Name = "allow")] public string[] Allow { get; set; }
            [DataMember(Name = "disallow")] public string[] Disallow { get; set; }
        }

        [DataContract]
        private sealed class SetAutoSlaughterBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "animalDefName")] public string AnimalDefName { get; set; }
            [DataMember(Name = "maxTotal")] public int? MaxTotal { get; set; }
            [DataMember(Name = "maxMales")] public int? MaxMales { get; set; }
            [DataMember(Name = "maxMalesYoung")] public int? MaxMalesYoung { get; set; }
            [DataMember(Name = "maxFemales")] public int? MaxFemales { get; set; }
            [DataMember(Name = "maxFemalesYoung")] public int? MaxFemalesYoung { get; set; }
            [DataMember(Name = "allowSlaughterPregnant")] public bool? AllowSlaughterPregnant { get; set; }
            [DataMember(Name = "allowSlaughterBonded")] public bool? AllowSlaughterBonded { get; set; }
        }
    }
}
