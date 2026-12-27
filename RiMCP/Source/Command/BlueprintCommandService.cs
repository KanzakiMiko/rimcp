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
    // Inspect all active player blueprints & frames with aggregate material deficits,
    // and batch-swap stuff/material on pending Blueprint_Build items cleanly.
    internal static class BlueprintCommandService
    {
        public static BridgeResponse ListBlueprints(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            Map map = context.Map;
            string query = context.Request.Get("query");
            string q = string.IsNullOrWhiteSpace(query) ? null : query.Trim().ToLowerInvariant();

            List<Blueprint_Build> blueprints = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                .OfType<Blueprint_Build>()
                .Where(bp => bp.Faction == Faction.OfPlayer)
                .ToList();
            int installCount = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                .OfType<Blueprint_Install>()
                .Count(bp => bp.Faction == Faction.OfPlayer);
            List<Frame> frames = map.listerThings.ThingsInGroup(ThingRequestGroup.BuildingFrame)
                .OfType<Frame>()
                .Where(fr => fr.Faction == Faction.OfPlayer)
                .ToList();

            Dictionary<string, GroupAcc> groups = new Dictionary<string, GroupAcc>();
            Dictionary<ThingDef, int> totalNeeded = new Dictionary<ThingDef, int>();
            Dictionary<ThingDef, int> totalDelivered = new Dictionary<ThingDef, int>();

            int maxBuilderSkill = map.mapPawns.FreeColonistsSpawned
                .Where(p => p.workSettings != null && p.workSettings.WorkIsActive(WorkTypeDefOf.Construction) && p.skills != null)
                .Select(p => p.skills.GetSkill(SkillDefOf.Construction).Level)
                .DefaultIfEmpty(-1)
                .Max();

            foreach (Blueprint_Build bp in blueprints)
            {
                BuildableDef entity = bp.def.entityDefToBuild;
                ThingDef stuff = bp.EntityToBuildStuff();
                if (!Matches(entity, stuff, q)) continue;
                GroupAcc acc = GetGroup(groups, entity, stuff, maxBuilderSkill);
                acc.BlueprintCount++;
                if (acc.Ids.Count < 30) acc.Ids.Add(bp.ThingID);
                if (acc.Samples.Count < 5) acc.Samples.Add(Dto.Obj(Dto.Field("x", bp.Position.x), Dto.Field("z", bp.Position.z)));

                List<ThingDefCountClass> cost = bp.TotalMaterialCost();
                if (cost != null)
                {
                    foreach (ThingDefCountClass c in cost)
                    {
                        AddCount(totalNeeded, c.thingDef, c.count);
                    }
                }
            }

            foreach (Frame fr in frames)
            {
                BuildableDef entity = fr.def.entityDefToBuild;
                ThingDef stuff = fr.EntityToBuildStuff();
                if (!Matches(entity, stuff, q)) continue;
                GroupAcc acc = GetGroup(groups, entity, stuff, maxBuilderSkill);
                acc.FrameCount++;
                if (acc.Ids.Count < 30) acc.Ids.Add(fr.ThingID);
                if (acc.Samples.Count < 5) acc.Samples.Add(Dto.Obj(Dto.Field("x", fr.Position.x), Dto.Field("z", fr.Position.z)));

                List<ThingDefCountClass> cost = fr.TotalMaterialCost();
                if (cost != null)
                {
                    foreach (ThingDefCountClass c in cost)
                    {
                        AddCount(totalNeeded, c.thingDef, c.count);
                        int have = fr.resourceContainer == null ? 0 : fr.resourceContainer.TotalStackCountOfDef(c.thingDef);
                        AddCount(totalDelivered, c.thingDef, Math.Min(c.count, have));
                    }
                }
            }

            List<object> materialSummary = new List<object>();
            foreach (KeyValuePair<ThingDef, int> kv in totalNeeded.OrderByDescending(p => p.Value))
            {
                ThingDef mat = kv.Key;
                int needed = kv.Value;
                int delivered = 0;
                totalDelivered.TryGetValue(mat, out delivered);
                int remaining = Math.Max(0, needed - delivered);
                int available = map.listerThings.ThingsOfDef(mat)
                    .Where(t => t.Spawned && !t.IsForbidden(Faction.OfPlayer))
                    .Sum(t => t.stackCount);
                int deficit = Math.Max(0, remaining - available);
                materialSummary.Add(Dto.Obj(
                    Dto.Field("defName", mat.defName),
                    Dto.Field("label", mat.label),
                    Dto.Field("neededTotal", needed),
                    Dto.Field("delivered", delivered),
                    Dto.Field("remainingNeeded", remaining),
                    Dto.Field("availableUnforbidden", available),
                    Dto.Field("deficit", deficit)));
            }

            object[] groupDtos = groups.Values
                .OrderByDescending(g => g.BlueprintCount + g.FrameCount)
                .Select(g => Dto.Obj(
                    Dto.Field("entityDefName", g.Entity.defName),
                    Dto.Field("entityLabel", g.Entity.label),
                    Dto.Field("stuffDefName", g.Stuff == null ? null : g.Stuff.defName),
                    Dto.Field("stuffLabel", g.Stuff == null ? null : g.Stuff.label),
                    Dto.Field("blueprintCount", g.BlueprintCount),
                    Dto.Field("frameCount", g.FrameCount),
                    Dto.Field("skillBlocker", g.SkillBlocker),
                    Dto.Field("ids", g.Ids.ToArray()),
                    Dto.Field("samplePositions", g.Samples.ToArray())))
                .ToArray();

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("totalBlueprints", blueprints.Count),
                Dto.Field("totalInstallBlueprints", installCount),
                Dto.Field("totalFrames", frames.Count),
                Dto.Field("groups", groupDtos),
                Dto.Field("materials", materialSummary.ToArray())));
        }

        public static BridgeResponse ReplaceBlueprintStuff(BridgeRequest request, RouteMatch route)
        {
            ReplaceStuffBody body = CommandUtil.ReadBody<ReplaceStuffBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (string.IsNullOrWhiteSpace(body.NewStuffDefName))
            {
                throw new CommandException(400, "Field 'newStuffDefName' is required.");
            }
            ThingDef newStuff = DefDatabase<ThingDef>.GetNamedSilentFail(body.NewStuffDefName.Trim());
            if (newStuff == null || !newStuff.IsStuff)
            {
                throw new CommandException(400, "Unknown or non-stuff ThingDef: " + body.NewStuffDefName);
            }

            HashSet<string> idFilter = body.BlueprintIds == null || body.BlueprintIds.Length == 0
                ? null
                : new HashSet<string>(body.BlueprintIds, StringComparer.OrdinalIgnoreCase);

            if (idFilter == null && string.IsNullOrWhiteSpace(body.EntityDefName))
            {
                throw new CommandException(400, "Provide 'blueprintIds' or 'entityDefName' to select which blueprints to swap.");
            }

            List<Blueprint_Build> targets = map.listerThings.ThingsInGroup(ThingRequestGroup.Blueprint)
                .OfType<Blueprint_Build>()
                .Where(bp => bp.Faction == Faction.OfPlayer)
                .Where(bp => idFilter == null || idFilter.Contains(bp.ThingID))
                .Where(bp => string.IsNullOrWhiteSpace(body.EntityDefName) ||
                    (bp.def.entityDefToBuild != null && string.Equals(bp.def.entityDefToBuild.defName, body.EntityDefName.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Where(bp => string.IsNullOrWhiteSpace(body.OldStuffDefName) ||
                    (bp.EntityToBuildStuff() != null && string.Equals(bp.EntityToBuildStuff().defName, body.OldStuffDefName.Trim(), StringComparison.OrdinalIgnoreCase)))
                .Where(bp => MatchesRect(bp.Position, body.Rect))
                .ToList();

            int replaced = 0;
            int skipped = 0;
            List<string> errors = new List<string>();

            foreach (Blueprint_Build bp in targets)
            {
                BuildableDef entity = bp.def.entityDefToBuild;
                if (entity == null || !entity.MadeFromStuff)
                {
                    skipped++;
                    continue;
                }
                if (bp.EntityToBuildStuff() == newStuff)
                {
                    skipped++;
                    continue;
                }
                if (!GenStuff.AllowedStuffsFor(entity).Contains(newStuff))
                {
                    errors.Add(entity.defName + " cannot be made from " + newStuff.defName + ".");
                    skipped++;
                    continue;
                }

                IntVec3 pos = bp.Position;
                Rot4 rot = bp.Rotation;
                Faction fac = bp.Faction;
                Precept_ThingStyle styleSrc = bp.StyleSourcePrecept;
                ThingStyleDef styleDef = bp.StyleDef;

                AcceptanceReport canPlace = GenConstruct.CanPlaceBlueprintAt(entity, pos, rot, map, false, bp, null, newStuff);
                if (!canPlace.Accepted)
                {
                    errors.Add("Cannot replace at (" + pos.x + "," + pos.z + "): " + (canPlace.Reason ?? "blocked").StripTags());
                    skipped++;
                    continue;
                }

                bp.Destroy(DestroyMode.Cancel);
                Blueprint_Build created = GenConstruct.PlaceBlueprintForBuild(entity, pos, map, rot, fac, newStuff, styleSrc, styleDef);
                if (created != null) replaced++;
                else errors.Add("Failed to recreate blueprint at (" + pos.x + "," + pos.z + ").");
            }

            if (replaced > 0)
            {
                AgentLog.Done("Replaced stuff on " + replaced + " blueprint(s) -> " + newStuff.label);
            }
            return CommandEnvelope.Ok(context, replaced > 0, Dto.Obj(
                Dto.Field("matched", targets.Count),
                Dto.Field("replaced", replaced),
                Dto.Field("skipped", skipped),
                Dto.Field("newStuff", newStuff.defName),
                Dto.Field("errors", errors.Count == 0 ? null : errors.Distinct().ToArray())));
        }

        private static bool Matches(BuildableDef entity, ThingDef stuff, string q)
        {
            if (entity == null) return false;
            if (q == null) return true;
            return (entity.defName != null && entity.defName.ToLowerInvariant().Contains(q))
                || (entity.label != null && entity.label.ToLowerInvariant().Contains(q))
                || (stuff != null && ((stuff.defName != null && stuff.defName.ToLowerInvariant().Contains(q)) || (stuff.label != null && stuff.label.ToLowerInvariant().Contains(q))));
        }

        private static bool MatchesRect(IntVec3 pos, CellRectBody rect)
        {
            if (rect == null || !rect.X.HasValue || !rect.Z.HasValue) return true;
            int w = rect.Width ?? 1;
            int h = rect.Height ?? 1;
            return pos.x >= rect.X.Value && pos.x < rect.X.Value + w
                && pos.z >= rect.Z.Value && pos.z < rect.Z.Value + h;
        }

        private static GroupAcc GetGroup(Dictionary<string, GroupAcc> map, BuildableDef entity, ThingDef stuff, int maxBuilderSkill)
        {
            string key = entity.defName + "|" + (stuff == null ? "" : stuff.defName);
            GroupAcc acc;
            if (!map.TryGetValue(key, out acc))
            {
                string blocker = null;
                if (entity.constructionSkillPrerequisite > 0 && maxBuilderSkill < entity.constructionSkillPrerequisite)
                {
                    blocker = "Requires Construction " + entity.constructionSkillPrerequisite + " (highest active builder: " + (maxBuilderSkill < 0 ? "none" : maxBuilderSkill.ToString()) + ").";
                }
                acc = new GroupAcc { Entity = entity, Stuff = stuff, SkillBlocker = blocker };
                map[key] = acc;
            }
            return acc;
        }

        private static void AddCount(Dictionary<ThingDef, int> dict, ThingDef def, int count)
        {
            if (def == null || count <= 0) return;
            int prev;
            dict.TryGetValue(def, out prev);
            dict[def] = prev + count;
        }

        private sealed class GroupAcc
        {
            public BuildableDef Entity;
            public ThingDef Stuff;
            public string SkillBlocker;
            public int BlueprintCount;
            public int FrameCount;
            public List<string> Ids = new List<string>();
            public List<object> Samples = new List<object>();
        }

        [DataContract]
        private sealed class ReplaceStuffBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "blueprintIds")] public string[] BlueprintIds { get; set; }
            [DataMember(Name = "entityDefName")] public string EntityDefName { get; set; }
            [DataMember(Name = "oldStuffDefName")] public string OldStuffDefName { get; set; }
            [DataMember(Name = "newStuffDefName")] public string NewStuffDefName { get; set; }
            [DataMember(Name = "rect")] public CellRectBody Rect { get; set; }
        }
    }
}
