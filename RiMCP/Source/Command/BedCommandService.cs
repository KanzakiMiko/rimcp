using System;
using System.Runtime.Serialization;
using RimWorld;
using RiMCP.Bridge;
using RiMCP.Read;
using Verse;

namespace RiMCP.Command
{
    // Direct locale-independent bed configuration (colonists / prisoners / slaves + medical toggle).
    internal static class BedCommandService
    {
        public static BridgeResponse SetBedSettings(BridgeRequest request, RouteMatch route)
        {
            BedSettingsBody body = CommandUtil.ReadBody<BedSettingsBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);

            string buildingId = route["buildingId"];
            Building building = BuildingReadService.FindBuilding(context.Map, buildingId);
            if (building == null)
            {
                throw new CommandException(404, "Building not found: " + buildingId);
            }
            Building_Bed bed = building as Building_Bed;
            if (bed == null)
            {
                throw new CommandException(400, building.LabelShort + " is not a bed.");
            }
            if (!body.Medical.HasValue && string.IsNullOrWhiteSpace(body.ForOwnerType))
            {
                throw new CommandException(400, "Provide 'forOwnerType' (colonists, prisoners, slaves) and/or 'medical' (true/false).");
            }

            bool changed = false;
            if (!string.IsNullOrWhiteSpace(body.ForOwnerType))
            {
                BedOwnerType target;
                string raw = body.ForOwnerType.Trim().ToLowerInvariant();
                if (raw == "colonist" || raw == "colonists") target = BedOwnerType.Colonist;
                else if (raw == "prisoner" || raw == "prisoners") target = BedOwnerType.Prisoner;
                else if (raw == "slave" || raw == "slaves") target = BedOwnerType.Slave;
                else throw new CommandException(400, "Field 'forOwnerType' must be colonists, prisoners, or slaves.");

                if (target == BedOwnerType.Slave && !ModsConfig.IdeologyActive)
                {
                    throw new CommandException(409, "Slave beds require Ideology.");
                }
                if (bed.ForOwnerType != target)
                {
                    bed.ForOwnerType = target;
                    changed = true;
                }
            }

            if (body.Medical.HasValue && bed.Medical != body.Medical.Value)
            {
                bed.Medical = body.Medical.Value;
                changed = true;
            }

            if (changed)
            {
                AgentLog.Done("Set " + bed.LabelShort + " -> " + bed.ForOwnerType + (bed.Medical ? " (medical)" : ""), bed);
            }
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("bed", Dto.Obj(
                    Dto.Field("id", bed.ThingID),
                    Dto.Field("label", bed.LabelShort),
                    Dto.Field("forOwnerType", bed.ForOwnerType.ToString()),
                    Dto.Field("medical", bed.Medical)))));
        }

        [DataContract]
        private sealed class BedSettingsBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "forOwnerType")] public string ForOwnerType { get; set; }
            [DataMember(Name = "medical")] public bool? Medical { get; set; }
        }
    }
}
