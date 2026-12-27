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
    // Native RimWorld 1.6/1.7 colored planning layers (Verse.PlanManager / Verse.Plan).
    internal static class PlanCommandService
    {
        public static BridgeResponse ListPlans(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || context.Map == null)
            {
                throw new BridgeException(409, "No map is loaded.");
            }
            Map map = context.Map;
            PlanManager pm = map.planManager;
            object[] plans = pm == null
                ? new object[0]
                : pm.AllPlans.Select(DescribePlan).ToArray();
            string[] colors = DefDatabase<ColorDef>.AllDefsListForReading
                .Where(c => c.defName.StartsWith("Plan", StringComparison.OrdinalIgnoreCase))
                .Select(c => c.defName)
                .Distinct()
                .ToArray();

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("plans", plans),
                Dto.Field("availableColors", colors)));
        }

        public static BridgeResponse SetPlan(BridgeRequest request, RouteMatch route)
        {
            SetPlanBody body = CommandUtil.ReadBody<SetPlanBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;
            PlanManager pm = map.planManager;
            if (pm == null)
            {
                throw new CommandException(409, "PlanManager is not available on this map.");
            }

            Plan plan = FindPlan(pm, body.PlanId, body.Label);

            if (body.Delete == true)
            {
                if (plan == null)
                {
                    throw new CommandException(404, "Plan not found to delete.");
                }
                string deletedId = plan.GetUniqueLoadID();
                string deletedLabel = plan.label;
                plan.Delete(false);
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("deleted", true),
                    Dto.Field("id", deletedId),
                    Dto.Field("label", deletedLabel)));
            }

            int addOutside, removeOutside;
            List<IntVec3> addCells = CommandCells.FromRects(body.Add, map, "add", out addOutside);
            List<IntVec3> removeCells = CommandCells.FromRects(body.Remove, map, "remove", out removeOutside);

            bool created = false;
            bool changed = false;

            if (plan == null)
            {
                if (addCells.Count == 0)
                {
                    throw new CommandException(400, "Creating a new plan requires 'add' rectangles.");
                }
                ColorDef color = ResolvePlanColor(body.Color);
                // Plan(ColorDef, PlanManager) allocates a unique Plan ID via UniqueIDsManager
                // and registers itself with map.planManager automatically; avoid double-registering
                // which causes duplicate Plan_N IDs on save/reload.
                plan = new Plan(color, pm);
                plan.label = string.IsNullOrWhiteSpace(body.Label) ? pm.NewPlanName(color.label ?? "Plan") : body.Label.Trim();
                if (!pm.AllPlans.Contains(plan))
                {
                    pm.RegisterPlan(plan);
                }
                created = true;
                changed = true;
            }
            else if (!string.IsNullOrWhiteSpace(body.Label) && plan.label != body.Label.Trim())
            {
                plan.label = body.Label.Trim();
                changed = true;
            }

            if (body.Hidden.HasValue && plan.Hidden != body.Hidden.Value)
            {
                plan.Hidden = body.Hidden.Value;
                changed = true;
            }

            int addedCount = 0;
            for (int i = 0; i < addCells.Count; i++)
            {
                IntVec3 c = addCells[i];
                Plan existing = pm.PlanAt(c);
                if (existing == plan) continue;
                if (existing != null) existing.RemoveCell(c);
                plan.AddCell(c);
                addedCount++;
                changed = true;
            }

            int removedCount = 0;
            for (int i = 0; i < removeCells.Count; i++)
            {
                IntVec3 c = removeCells[i];
                if (plan.ContainsCell(c))
                {
                    plan.RemoveCell(c);
                    removedCount++;
                    changed = true;
                }
            }

            if (changed)
            {
                AgentLog.Done("Updated plan '" + plan.label + "' (+" + addedCount + "/-" + removedCount + " cells)");
            }
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("created", created),
                Dto.Field("addedCells", addedCount),
                Dto.Field("removedCells", removedCount),
                Dto.Field("outsideCells", addOutside + removeOutside),
                Dto.Field("plan", plan.CellCount > 0 ? DescribePlan(plan) : null)));
        }

        private static Plan FindPlan(PlanManager pm, string planId, string label)
        {
            if (!string.IsNullOrWhiteSpace(planId))
            {
                string id = planId.Trim();
                return pm.AllPlans.FirstOrDefault(p => string.Equals(p.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase));
            }
            if (!string.IsNullOrWhiteSpace(label))
            {
                string lbl = label.Trim();
                return pm.AllPlans.FirstOrDefault(p => string.Equals(p.label, lbl, StringComparison.OrdinalIgnoreCase));
            }
            return null;
        }

        private static ColorDef ResolvePlanColor(string name)
        {
            List<ColorDef> all = DefDatabase<ColorDef>.AllDefsListForReading;
            if (!string.IsNullOrWhiteSpace(name))
            {
                string q = name.Trim();
                ColorDef exact = all.FirstOrDefault(c => string.Equals(c.defName, q, StringComparison.OrdinalIgnoreCase))
                    ?? all.FirstOrDefault(c => c.defName.StartsWith("Plan", StringComparison.OrdinalIgnoreCase) && c.defName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)
                    ?? all.FirstOrDefault(c => (c.label ?? string.Empty).IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                if (exact != null) return exact;
                throw new CommandException(400, "Unknown plan color: " + name);
            }
            return all.FirstOrDefault(c => c.defName.StartsWith("Plan", StringComparison.OrdinalIgnoreCase))
                ?? all.First();
        }

        private static object DescribePlan(Plan plan)
        {
            int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
            foreach (IntVec3 c in plan.Cells)
            {
                if (c.x < minX) minX = c.x;
                if (c.x > maxX) maxX = c.x;
                if (c.z < minZ) minZ = c.z;
                if (c.z > maxZ) maxZ = c.z;
            }
            return Dto.Obj(
                Dto.Field("id", plan.GetUniqueLoadID()),
                Dto.Field("label", plan.label),
                Dto.Field("color", plan.Color == null ? null : plan.Color.defName),
                Dto.Field("hidden", plan.Hidden),
                Dto.Field("cellCount", plan.CellCount),
                Dto.Field("bounds", plan.CellCount > 0
                    ? Dto.Obj(Dto.Field("minX", minX), Dto.Field("maxX", maxX), Dto.Field("minZ", minZ), Dto.Field("maxZ", maxZ))
                    : null));
        }

        [DataContract]
        private sealed class SetPlanBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "planId")] public string PlanId { get; set; }
            [DataMember(Name = "label")] public string Label { get; set; }
            [DataMember(Name = "color")] public string Color { get; set; }
            [DataMember(Name = "hidden")] public bool? Hidden { get; set; }
            [DataMember(Name = "delete")] public bool? Delete { get; set; }
            [DataMember(Name = "add")] public CellRectBody[] Add { get; set; }
            [DataMember(Name = "remove")] public CellRectBody[] Remove { get; set; }
        }
    }
}
