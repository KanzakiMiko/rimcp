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
    // Flooring, bridges, floor removal, and natural rock floor/wall smoothing.
    internal static class FloorCommandService
    {
        private const int MaxCellsPerCall = 600;

        public static BridgeResponse PlaceFloor(BridgeRequest request, RouteMatch route)
        {
            PlaceFloorBody body = CommandUtil.ReadBody<PlaceFloorBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (string.IsNullOrWhiteSpace(body.TerrainDefName))
            {
                throw new CommandException(400, "Missing required field 'terrainDefName'.");
            }
            if (body.Rects == null || body.Rects.Length == 0)
            {
                throw new CommandException(400, "Missing required field 'rects'.");
            }

            TerrainDef terrain = DefDatabase<TerrainDef>.GetNamedSilentFail(body.TerrainDefName.Trim());
            if (terrain == null)
            {
                throw new CommandException(404, "TerrainDef not found: " + body.TerrainDefName);
            }
            if (!terrain.BuildableByPlayer)
            {
                throw new CommandException(409, "Terrain '" + terrain.defName + "' is not buildable by the player.");
            }
            if (!terrain.IsResearchFinished)
            {
                string[] missing = (terrain.researchPrerequisites ?? new List<ResearchProjectDef>())
                    .Where(r => r != null && !r.IsFinished)
                    .Select(r => r.LabelCap.ToString())
                    .ToArray();
                throw new CommandException(409, "Terrain '" + terrain.defName + "' requires research first: " + (missing.Length > 0 ? string.Join(", ", missing) : "unfinished prerequisite") + ".");
            }

            ThingDef stuff = null;
            if (terrain.MadeFromStuff)
            {
                if (!string.IsNullOrWhiteSpace(body.Stuff))
                {
                    stuff = DefDatabase<ThingDef>.GetNamedSilentFail(body.Stuff.Trim());
                    if (stuff == null || !stuff.IsStuff || terrain.stuffCategories == null || !terrain.stuffCategories.Any(cat => stuff.stuffProps != null && stuff.stuffProps.CanMake(terrain)))
                    {
                        throw new CommandException(400, "Invalid stuff '" + body.Stuff + "' for terrain '" + terrain.defName + "'.");
                    }
                }
                else
                {
                    stuff = GenStuff.DefaultStuffFor(terrain);
                }
            }
            else if (!string.IsNullOrWhiteSpace(body.Stuff))
            {
                throw new CommandException(400, "Terrain '" + terrain.defName + "' does not take a stuff material.");
            }

            int outside;
            List<IntVec3> cells = CommandCells.FromRects(body.Rects, map, "rects", out outside);
            if (cells.Count > MaxCellsPerCall)
            {
                throw new CommandException(400, "At most " + MaxCellsPerCall + " cells per place_floor call.");
            }

            AgentLog.About("Place floor " + terrain.label, AgentLog.Cells(map, cells));

            int applied = 0;
            int satisfied = 0;
            int rejected = 0;
            List<string> sampleReasons = new List<string>();
            List<IntVec3> appliedCells = new List<IntVec3>();

            foreach (IntVec3 cell in cells)
            {
                if (cell.Fogged(map))
                {
                    rejected++;
                    AddSampleReason(sampleReasons, "Cell is fogged/unexplored.");
                    continue;
                }
                if (cell.GetTerrain(map) == terrain)
                {
                    satisfied++;
                    continue;
                }
                bool alreadyQueued = cell.GetThingList(map).Any(t =>
                    (t is Blueprint_Build bp && bp.def.entityDefToBuild == terrain && (stuff == null || bp.stuffToUse == stuff)) ||
                    (t is Frame fr && fr.def.entityDefToBuild == terrain && (stuff == null || fr.Stuff == stuff)));
                if (alreadyQueued)
                {
                    satisfied++;
                    continue;
                }

                AcceptanceReport report = GenConstruct.CanPlaceBlueprintAt(terrain, cell, Rot4.North, map, false, null, null, stuff);
                if (!report.Accepted)
                {
                    rejected++;
                    string reason = string.IsNullOrWhiteSpace(report.Reason) ? "Cannot place " + terrain.label + " here." : report.Reason.StripTags();
                    AddSampleReason(sampleReasons, reason);
                    continue;
                }

                Blueprint_Build placed = GenConstruct.PlaceBlueprintForBuild(terrain, cell, map, Rot4.North, Faction.OfPlayer, stuff);
                if (placed != null)
                {
                    map.designationManager.TryRemoveDesignation(cell, DesignationDefOf.RemoveFloor);
                    applied++;
                    appliedCells.Add(cell);
                }
                else
                {
                    rejected++;
                    AddSampleReason(sampleReasons, "Game refused to create floor blueprint.");
                }
            }

            // Compute aggregate material requirements & deficits for the newly placed tiles.
            List<object> materials = new List<object>();
            if (applied > 0)
            {
                List<ThingDefCountClass> costList = terrain.CostListAdjusted(stuff);
                if (costList != null)
                {
                    foreach (ThingDefCountClass cost in costList)
                    {
                        if (cost == null || cost.thingDef == null || cost.count <= 0) continue;
                        int needed = cost.count * applied;
                        int available = map.resourceCounter == null ? 0 : map.resourceCounter.GetCount(cost.thingDef);
                        materials.Add(Dto.Obj(
                            Dto.Field("defName", cost.thingDef.defName),
                            Dto.Field("label", cost.thingDef.label),
                            Dto.Field("needed", needed),
                            Dto.Field("available", available),
                            Dto.Field("deficit", Math.Max(0, needed - available))));
                    }
                }
            }

            AgentLog.Counted("Placed " + AgentLog.Count(applied, terrain.label + " floor tile"), "Place floor " + terrain.label, applied, satisfied, rejected, string.Join("; ", sampleReasons.ToArray()), AgentLog.Cells(map, appliedCells.Count > 0 ? appliedCells : cells));

            return CommandEnvelope.Ok(context, applied > 0, Dto.Obj(
                Dto.Field("terrain", ReadUtil.Def(terrain)),
                Dto.Field("stuff", stuff == null ? null : ReadUtil.Def(stuff)),
                Dto.Field("applied", applied),
                Dto.Field("alreadySatisfied", satisfied),
                Dto.Field("rejectedCount", rejected),
                Dto.Field("outsideMap", outside > 0 ? (object)outside : null),
                Dto.Field("rejectionReasons", sampleReasons.Count > 0 ? sampleReasons.ToArray() : null),
                Dto.Field("materials", materials.Count > 0 ? materials.ToArray() : null)));
        }

        public static BridgeResponse RemoveFloor(BridgeRequest request, RouteMatch route)
        {
            FloorCellsBody body = CommandUtil.ReadBody<FloorCellsBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (body.Rects == null || body.Rects.Length == 0)
            {
                throw new CommandException(400, "Missing required field 'rects'.");
            }

            int outside;
            List<IntVec3> cells = CommandCells.FromRects(body.Rects, map, "rects", out outside);
            if (cells.Count > MaxCellsPerCall)
            {
                throw new CommandException(400, "At most " + MaxCellsPerCall + " cells per remove_floor call.");
            }

            AgentLog.About("Remove floor", AgentLog.Cells(map, cells));
            Designator_RemoveFloor designator = new Designator_RemoveFloor();
            int applied = 0, satisfied = 0, rejected = 0;
            List<string> sampleReasons = new List<string>();
            List<IntVec3> appliedCells = new List<IntVec3>();

            foreach (IntVec3 cell in cells)
            {
                if (cell.Fogged(map))
                {
                    rejected++;
                    AddSampleReason(sampleReasons, "Cell is fogged/unexplored.");
                    continue;
                }
                if (map.designationManager.DesignationAt(cell, DesignationDefOf.RemoveFloor) != null)
                {
                    satisfied++;
                    continue;
                }
                AcceptanceReport report = designator.CanDesignateCell(cell);
                if (!report.Accepted)
                {
                    if (!map.terrainGrid.CanRemoveTopLayerAt(cell))
                    {
                        satisfied++;
                    }
                    else
                    {
                        rejected++;
                        AddSampleReason(sampleReasons, string.IsNullOrWhiteSpace(report.Reason) ? "Cannot remove floor here." : report.Reason.StripTags());
                    }
                    continue;
                }
                designator.DesignateSingleCell(cell);
                applied++;
                appliedCells.Add(cell);
            }

            AgentLog.Counted("Marked " + AgentLog.Count(applied, "floor tile") + " for removal", "Remove floor", applied, satisfied, rejected, string.Join("; ", sampleReasons.ToArray()), AgentLog.Cells(map, appliedCells.Count > 0 ? appliedCells : cells));

            return CommandEnvelope.Ok(context, applied > 0, Dto.Obj(
                Dto.Field("applied", applied),
                Dto.Field("alreadySatisfied", satisfied),
                Dto.Field("rejectedCount", rejected),
                Dto.Field("outsideMap", outside > 0 ? (object)outside : null),
                Dto.Field("rejectionReasons", sampleReasons.Count > 0 ? sampleReasons.ToArray() : null)));
        }

        public static BridgeResponse SmoothSurface(BridgeRequest request, RouteMatch route)
        {
            FloorCellsBody body = CommandUtil.ReadBody<FloorCellsBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (body.Rects == null || body.Rects.Length == 0)
            {
                throw new CommandException(400, "Missing required field 'rects'.");
            }

            int outside;
            List<IntVec3> cells = CommandCells.FromRects(body.Rects, map, "rects", out outside);
            if (cells.Count > MaxCellsPerCall)
            {
                throw new CommandException(400, "At most " + MaxCellsPerCall + " cells per smooth_surface call.");
            }

            AgentLog.About("Smooth surface", AgentLog.Cells(map, cells));
            Designator_SmoothSurface designator = new Designator_SmoothSurface();
            int applied = 0, satisfied = 0, rejected = 0;
            List<string> sampleReasons = new List<string>();
            List<IntVec3> appliedCells = new List<IntVec3>();

            foreach (IntVec3 cell in cells)
            {
                if (cell.Fogged(map))
                {
                    rejected++;
                    AddSampleReason(sampleReasons, "Cell is fogged/unexplored.");
                    continue;
                }
                if (map.designationManager.DesignationAt(cell, DesignationDefOf.SmoothFloor) != null ||
                    map.designationManager.DesignationAt(cell, DesignationDefOf.SmoothWall) != null)
                {
                    satisfied++;
                    continue;
                }
                AcceptanceReport report = designator.CanDesignateCell(cell);
                if (!report.Accepted)
                {
                    rejected++;
                    AddSampleReason(sampleReasons, string.IsNullOrWhiteSpace(report.Reason) ? "Cannot smooth surface here." : report.Reason.StripTags());
                    continue;
                }
                designator.DesignateSingleCell(cell);
                applied++;
                appliedCells.Add(cell);
            }

            AgentLog.Counted("Marked " + AgentLog.Count(applied, "surface cell") + " for smoothing", "Smooth surface", applied, satisfied, rejected, string.Join("; ", sampleReasons.ToArray()), AgentLog.Cells(map, appliedCells.Count > 0 ? appliedCells : cells));

            return CommandEnvelope.Ok(context, applied > 0, Dto.Obj(
                Dto.Field("applied", applied),
                Dto.Field("alreadySatisfied", satisfied),
                Dto.Field("rejectedCount", rejected),
                Dto.Field("outsideMap", outside > 0 ? (object)outside : null),
                Dto.Field("rejectionReasons", sampleReasons.Count > 0 ? sampleReasons.ToArray() : null)));
        }

        private static void AddSampleReason(List<string> list, string reason)
        {
            if (!string.IsNullOrWhiteSpace(reason) && list.Count < 5 && !list.Contains(reason))
            {
                list.Add(reason);
            }
        }

        [DataContract]
        private sealed class PlaceFloorBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "terrainDefName")] public string TerrainDefName { get; set; }
            [DataMember(Name = "stuff")] public string Stuff { get; set; }
            [DataMember(Name = "rects")] public CellRectBody[] Rects { get; set; }
        }

        [DataContract]
        private sealed class FloorCellsBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "rects")] public CellRectBody[] Rects { get; set; }
        }
    }
}
