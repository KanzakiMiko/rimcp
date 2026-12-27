using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RiMCP.Bridge;
using Verse;

namespace RiMCP.Read
{
    // Detailed room diagnostics: role, stats (impressiveness, beauty, cleanliness, space,
    // food poison / research / surgery factors), beds/tents, and temperature control buildings.
    internal static class RoomReadService
    {
        public static BridgeResponse GetRoom(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            Map map = context.Map;

            int? roomId = context.Request.OptionalInt("roomId");
            int? x = context.Request.OptionalInt("x");
            int? z = context.Request.OptionalInt("z");

            Room room = null;
            if (x.HasValue && z.HasValue)
            {
                IntVec3 cell = new IntVec3(x.Value, 0, z.Value);
                if (!cell.InBounds(map))
                {
                    return BridgeResponse.Error(400, "Coordinates (" + x.Value + "," + z.Value + ") are outside the map.");
                }
                if (cell.Fogged(map))
                {
                    return BridgeResponse.Error(409, "Cell is fogged/unexplored.");
                }
                room = cell.GetRoom(map);
            }
            else if (roomId.HasValue)
            {
                room = map.regionGrid == null
                    ? null
                    : map.regionGrid.AllRooms.FirstOrDefault(r => r != null && r.ID == roomId.Value);
            }
            else
            {
                return BridgeResponse.Error(400, "Provide either x and z coordinates, or roomId.");
            }

            if (room == null)
            {
                return BridgeResponse.Error(404, "Room not found at the specified location or roomId.");
            }
            if (room.Fogged)
            {
                return BridgeResponse.Error(409, "Room is fogged/unexplored.");
            }

            Dictionary<string, object> stats = new Dictionary<string, object>();
            if (!room.PsychologicallyOutdoors)
            {
                foreach (RoomStatDef statDef in DefDatabase<RoomStatDef>.AllDefsListForReading)
                {
                    if (statDef == null) continue;
                    try
                    {
                        float val = room.GetStat(statDef);
                        if (!float.IsNaN(val) && !float.IsInfinity(val))
                        {
                            stats[statDef.defName] = Math.Round(val, 3);
                        }
                    }
                    catch { }
                }
            }

            List<object> beds = new List<object>();
            List<object> tempControls = new List<object>();
            HashSet<int> seenTempIds = new HashSet<int>();

            foreach (Building_Bed bed in room.ContainedBeds)
            {
                if (bed == null) continue;
                string[] owners = bed.OwnersForReading == null
                    ? new string[0]
                    : bed.OwnersForReading.Where(p => p != null).Select(p => p.LabelShort).ToArray();
                beds.Add(Dto.Obj(
                    Dto.Field("id", bed.ThingID),
                    Dto.Field("defName", bed.def == null ? null : bed.def.defName),
                    Dto.Field("label", bed.LabelCap),
                    Dto.Field("position", ReadUtil.Cell(bed.Position)),
                    Dto.Field("sleepingSlots", bed.SleepingSlotsCount),
                    Dto.Field("forOwnerType", bed.ForOwnerType.ToString()),
                    Dto.Field("medical", bed.Medical),
                    Dto.Field("owners", owners)));
            }

            foreach (Thing t in room.ContainedAndAdjacentThings)
            {
                Building b = t as Building;
                if (b == null || b.def == null) continue;
                if (!seenTempIds.Add(b.thingIDNumber)) continue;

                CompTempControl tc = b.TryGetComp<CompTempControl>();
                CompHeatPusher hp = b.TryGetComp<CompHeatPusher>();
                bool isVent = b is Building_Vent;
                bool isCooler = b is Building_Cooler || b.def.defName.IndexOf("Cooler", StringComparison.OrdinalIgnoreCase) >= 0;
                if (tc != null || hp != null || isVent || isCooler)
                {
                    tempControls.Add(Dto.Obj(
                        Dto.Field("id", b.ThingID),
                        Dto.Field("defName", b.def.defName),
                        Dto.Field("label", b.LabelCap),
                        Dto.Field("position", ReadUtil.Cell(b.Position)),
                        Dto.Field("targetTemperatureC", tc != null ? (object)Math.Round(tc.targetTemperature, 1) : null),
                        Dto.Field("heatPerSecond", hp != null && hp.Props != null ? (object)Math.Round(hp.Props.heatPerSecond, 1) : null)));
                }
            }

            int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
            int cellCount = 0;
            foreach (IntVec3 c in room.Cells)
            {
                cellCount++;
                if (c.x < minX) minX = c.x;
                if (c.x > maxX) maxX = c.x;
                if (c.z < minZ) minZ = c.z;
                if (c.z > maxZ) maxZ = c.z;
            }

            RoomRoleDef role = room.Role;
            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("id", room.ID),
                Dto.Field("role", role == null ? null : Dto.Obj(
                    Dto.Field("defName", role.defName),
                    Dto.Field("label", room.GetRoomRoleLabel()))),
                Dto.Field("psychologicallyOutdoors", room.PsychologicallyOutdoors),
                Dto.Field("outdoorsForWork", room.OutdoorsForWork),
                Dto.Field("usesOutdoorTemperature", room.UsesOutdoorTemperature),
                Dto.Field("temperatureC", Math.Round(room.Temperature, 1)),
                Dto.Field("cellCount", room.CellCount),
                Dto.Field("openRoofCount", room.OpenRoofCount),
                Dto.Field("isPrisonCell", room.IsPrisonCell),
                Dto.Field("bounds", cellCount > 0 ? Dto.Obj(
                    Dto.Field("minX", minX),
                    Dto.Field("maxX", maxX),
                    Dto.Field("minZ", minZ),
                    Dto.Field("maxZ", maxZ)) : null),
                Dto.Field("stats", stats.Count > 0 ? stats : null),
                Dto.Field("beds", beds.ToArray()),
                Dto.Field("temperatureControl", tempControls.ToArray())));
        }
    }
}
