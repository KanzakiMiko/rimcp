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
    // Minify (uninstall) and install/reinstall buildings without deconstructing them.
    internal static class UninstallCommandService
    {
        private const int MaxTargets = 100;

        public static BridgeResponse UninstallBuilding(BridgeRequest request, RouteMatch route)
        {
            UninstallBuildingBody body = CommandUtil.ReadBody<UninstallBuildingBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (body.BuildingIds == null || body.BuildingIds.Length == 0)
            {
                throw new CommandException(400, "Missing required field 'buildingIds'.");
            }
            List<string> ids = body.BuildingIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()).Distinct().ToList();
            if (ids.Count == 0)
            {
                throw new CommandException(400, "Field 'buildingIds' must contain at least one building id.");
            }
            if (ids.Count > MaxTargets)
            {
                throw new CommandException(400, "At most " + MaxTargets + " buildingIds per call.");
            }

            AgentLog.About("Mark buildings for uninstall");
            Designator_Uninstall designator = new Designator_Uninstall();
            int applied = 0, satisfied = 0, rejected = 0;
            List<object> results = new List<object>();
            List<Thing> designated = new List<Thing>();
            List<string> reasons = new List<string>();

            foreach (string id in ids)
            {
                Building b = BuildingReadService.FindBuilding(map, id);
                if (b == null)
                {
                    rejected++;
                    results.Add(Dto.Obj(
                        Dto.Field("id", id),
                        Dto.Field("outcome", "rejected"),
                        Dto.Field("reason", "Building not found on map.")));
                    continue;
                }
                if (map.designationManager.DesignationOn(b, DesignationDefOf.Uninstall) != null)
                {
                    satisfied++;
                    results.Add(Dto.Obj(
                        Dto.Field("id", b.ThingID),
                        Dto.Field("def", SummaryDto.Def(b.def)),
                        Dto.Field("outcome", "alreadySatisfied")));
                    continue;
                }
                AcceptanceReport report = designator.CanDesignateThing(b);
                if (!report.Accepted)
                {
                    rejected++;
                    string reason = string.IsNullOrWhiteSpace(report.Reason) ? "Building cannot be uninstalled (not minifiable)." : report.Reason.StripTags();
                    if (reasons.Count < 3 && !reasons.Contains(reason)) reasons.Add(reason);
                    results.Add(Dto.Obj(
                        Dto.Field("id", b.ThingID),
                        Dto.Field("def", SummaryDto.Def(b.def)),
                        Dto.Field("outcome", "rejected"),
                        Dto.Field("reason", reason)));
                    continue;
                }
                designator.DesignateThing(b);
                applied++;
                designated.Add(b);
                results.Add(Dto.Obj(
                    Dto.Field("id", b.ThingID),
                    Dto.Field("def", SummaryDto.Def(b.def)),
                    Dto.Field("outcome", "applied")));
            }

            AgentLog.Counted("Marked " + AgentLog.Count(applied, "building") + " for uninstall", "Mark buildings for uninstall", applied, satisfied, rejected, string.Join("; ", reasons.ToArray()), designated);

            return CommandEnvelope.Ok(context, applied > 0, Dto.Obj(
                Dto.Field("applied", applied),
                Dto.Field("alreadySatisfied", satisfied),
                Dto.Field("rejectedCount", rejected),
                Dto.Field("results", results.ToArray())));
        }

        public static BridgeResponse InstallBuilding(BridgeRequest request, RouteMatch route)
        {
            InstallBuildingBody body = CommandUtil.ReadBody<InstallBuildingBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (string.IsNullOrWhiteSpace(body.MinifiedThingId))
            {
                throw new CommandException(400, "Missing required field 'minifiedThingId'.");
            }
            if (!body.X.HasValue || !body.Z.HasValue)
            {
                throw new CommandException(400, "Missing required fields 'x' and 'z'.");
            }

            IntVec3 cell = new IntVec3(body.X.Value, 0, body.Z.Value);
            if (!cell.InBounds(map))
            {
                throw new CommandException(400, "Target cell (" + cell.x + "," + cell.z + ") is outside the map.");
            }
            if (cell.Fogged(map))
            {
                throw new CommandException(409, "Target cell is fogged/unexplored.");
            }

            string id = body.MinifiedThingId.Trim();
            MinifiedThing minified = FindMinified(map, id);
            Building buildingToReinstall = minified == null ? BuildingReadService.FindBuilding(map, id) : null;

            if (minified == null && buildingToReinstall == null)
            {
                throw new CommandException(404, "Minified item or reinstallable building not found: " + body.MinifiedThingId);
            }

            Thing innerThing = minified != null ? minified.InnerThing : buildingToReinstall;
            if (innerThing == null || innerThing.def == null)
            {
                throw new CommandException(409, "Item has no inner building definition.");
            }

            if (buildingToReinstall != null)
            {
                if (buildingToReinstall.Faction != Faction.OfPlayer)
                {
                    throw new CommandException(409, "Building '" + buildingToReinstall.LabelShort + "' does not belong to the player faction and cannot be reinstalled.");
                }
                if (!buildingToReinstall.def.Minifiable)
                {
                    throw new CommandException(409, "Building '" + buildingToReinstall.LabelShort + "' is not minifiable and cannot be reinstalled.");
                }
            }

            Rot4 rot = ParseRotation(body.Rotation, innerThing.def.defaultPlacingRot);
            Thing thingToIgnore = minified != null ? (Thing)minified : buildingToReinstall;

            AcceptanceReport canPlace = GenConstruct.CanPlaceBlueprintAt(innerThing.def, cell, rot, map, false, thingToIgnore, innerThing, innerThing.Stuff);
            if (!canPlace.Accepted)
            {
                throw new CommandException(409, "Cannot install " + innerThing.LabelShort + " at (" + cell.x + "," + cell.z + "): " + (string.IsNullOrWhiteSpace(canPlace.Reason) ? "blocked." : canPlace.Reason.StripTags()));
            }

            // Mirror Designator_Install: clear any stale install/reinstall blueprint for this thing first.
            InstallBlueprintUtility.CancelBlueprintsFor(innerThing);

            Blueprint_Install blueprint;
            if (minified != null)
            {
                blueprint = GenConstruct.PlaceBlueprintForInstall(minified, cell, map, rot, Faction.OfPlayer);
            }
            else
            {
                blueprint = GenConstruct.PlaceBlueprintForReinstall(buildingToReinstall, cell, map, rot, Faction.OfPlayer);
            }

            if (blueprint == null)
            {
                throw new CommandException(500, "Failed to place install blueprint for " + innerThing.LabelShort + ".");
            }

            CellRect rect = GenAdj.OccupiedRect(cell, rot, innerThing.def.Size);
            AgentLog.Done("Placed install blueprint for " + innerThing.LabelShort + " at (" + cell.x + "," + cell.z + ")", blueprint);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("blueprintId", blueprint.ThingID),
                Dto.Field("mode", minified != null ? "install" : "reinstall"),
                Dto.Field("thing", SummaryDto.Thing(innerThing)),
                Dto.Field("position", ReadUtil.Cell(cell)),
                Dto.Field("rotation", BuildPlacement.RotationName(rot)),
                Dto.Field("occupies", Dto.Obj(
                    Dto.Field("x", rect.minX),
                    Dto.Field("z", rect.minZ),
                    Dto.Field("width", rect.Width),
                    Dto.Field("height", rect.Height)))));
        }

        private static MinifiedThing FindMinified(Map map, string id)
        {
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.MinifiedThing))
            {
                MinifiedThing m = t as MinifiedThing;
                if (m == null || !m.Spawned || m.Position.Fogged(map)) continue;
                if (string.Equals(m.ThingID, id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase))
                {
                    return m;
                }
                if (m.InnerThing != null &&
                    (string.Equals(m.InnerThing.ThingID, id, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(m.InnerThing.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase)))
                {
                    return m;
                }
            }
            return null;
        }

        private static Rot4 ParseRotation(string rotation, Rot4 fallback)
        {
            if (string.IsNullOrWhiteSpace(rotation)) return fallback;
            switch (rotation.Trim().ToLowerInvariant())
            {
                case "north": return Rot4.North;
                case "east": return Rot4.East;
                case "south": return Rot4.South;
                case "west": return Rot4.West;
                default:
                    throw new CommandException(400, "Invalid rotation '" + rotation + "' (use north, east, south, or west).");
            }
        }

        [DataContract]
        private sealed class UninstallBuildingBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "buildingIds")] public string[] BuildingIds { get; set; }
        }

        [DataContract]
        private sealed class InstallBuildingBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "minifiedThingId")] public string MinifiedThingId { get; set; }
            [DataMember(Name = "x")] public int? X { get; set; }
            [DataMember(Name = "z")] public int? Z { get; set; }
            [DataMember(Name = "rotation")] public string Rotation { get; set; }
        }
    }
}
