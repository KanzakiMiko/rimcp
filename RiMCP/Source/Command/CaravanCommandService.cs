using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using RimWorld;
using RimWorld.Planet;
using RiMCP.Bridge;
using RiMCP.Read;
using Verse;

namespace RiMCP.Command
{
    // World map settlements, caravan formation/routing/trading/entering,
    // and Odyssey Gravship status inspection.
    internal static class CaravanCommandService
    {
        public static BridgeResponse ListWorldSettlements(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            if (Find.World == null || Find.WorldObjects == null)
            {
                return BridgeResponse.Error(409, "No world is loaded.");
            }

            bool onlyTradeable = string.Equals(context.Request.Get("onlyTradeable"), "true", StringComparison.OrdinalIgnoreCase);
            int? maxDist = context.Request.OptionalInt("maxDistanceTiles");
            int limit = Math.Max(1, Math.Min(100, context.Request.OptionalInt("limit") ?? 40));

            Map currentMap = Find.CurrentMap;
            PlanetTile originTile = currentMap != null ? currentMap.Tile : PlanetTile.Invalid;

            List<object> settlements = new List<object>();
            foreach (Settlement s in Find.WorldObjects.Settlements)
            {
                if (s == null) continue;
                bool isPlayer = s.Faction == Faction.OfPlayer;
                bool hostile = s.Faction != null && s.Faction.HostileTo(Faction.OfPlayer);
                bool tradeable = !isPlayer && !hostile && s.Visitable && s.trader != null;
                if (onlyTradeable && !tradeable) continue;

                float? dist = null;
                if (originTile.Valid && s.Tile.Valid && originTile.Layer == s.Tile.Layer)
                {
                    try
                    {
                        dist = Find.WorldGrid.ApproxDistanceInTiles(originTile, s.Tile);
                    }
                    catch { }
                }
                if (maxDist.HasValue && (!dist.HasValue || dist.Value > maxDist.Value)) continue;

                settlements.Add(Dto.Obj(
                    Dto.Field("id", s.ID),
                    Dto.Field("name", s.Name),
                    Dto.Field("tileId", s.Tile.tileId),
                    Dto.Field("tile", ReadUtil.TileId(s.Tile)),
                    Dto.Field("faction", s.Faction == null ? null : s.Faction.Name),
                    Dto.Field("isPlayer", isPlayer),
                    Dto.Field("hostile", hostile),
                    Dto.Field("tradeable", tradeable),
                    Dto.Field("goodwill", s.Faction != null && !isPlayer ? (object)s.Faction.PlayerGoodwill : null),
                    Dto.Field("distanceTiles", dist.HasValue ? (object)Math.Round(dist.Value, 1) : null)));
            }

            List<object> caravans = new List<object>();
            foreach (Caravan c in Find.WorldObjects.Caravans)
            {
                if (c == null || c.Faction != Faction.OfPlayer) continue;
                caravans.Add(SerializeCaravan(c));
            }

            List<object> gravships = CollectGravshipStatus();

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("originTileId", originTile.Valid ? (object)originTile.tileId : null),
                Dto.Field("settlements", settlements
                    .OrderBy(o =>
                    {
                        var d = o as Dictionary<string, object>;
                        return d != null && d.ContainsKey("distanceTiles") && d["distanceTiles"] != null ? Convert.ToDouble(d["distanceTiles"]) : 999999.0;
                    })
                    .Take(limit)
                    .ToArray()),
                Dto.Field("caravans", caravans.ToArray()),
                Dto.Field("gravships", gravships.Count > 0 ? gravships.ToArray() : null)));
        }

        public static BridgeResponse FormCaravan(BridgeRequest request, RouteMatch route)
        {
            FormCaravanBody body = CommandUtil.ReadBody<FormCaravanBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (body.PawnIds == null || body.PawnIds.Length == 0)
            {
                throw new CommandException(400, "Missing required field 'pawnIds'.");
            }
            if (string.IsNullOrWhiteSpace(body.DestinationTile))
            {
                throw new CommandException(400, "Missing required field 'destinationTile'.");
            }

            PlanetTile destTile = ParseTile(body.DestinationTile, map.Tile);
            if (!destTile.Valid)
            {
                throw new CommandException(400, "Invalid destinationTile: " + body.DestinationTile);
            }
            if (destTile == map.Tile)
            {
                throw new CommandException(400, "Field 'destinationTile' must differ from the colony's current map tile.");
            }

            List<Pawn> pawns = new List<Pawn>();
            List<Pawn> downedPawns = new List<Pawn>();
            foreach (string pid in body.PawnIds.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
            {
                Pawn p = PawnReadService.FindPawn(map, pid.Trim());
                if (p == null) throw new CommandException(404, "Pawn not found on map: " + pid);
                if (p.Dead) throw new CommandException(409, "Pawn " + p.LabelShort + " is dead.");
                if (!p.IsColonist && !p.IsColonyAnimal && !p.IsPrisonerOfColony && !p.IsSlaveOfColony && !p.IsColonyMech)
                {
                    throw new CommandException(409, "Pawn " + p.LabelShort + " does not belong to the colony and cannot join a player caravan.");
                }
                if (p.InMentalState)
                {
                    throw new CommandException(409, "Pawn " + p.LabelShort + " is currently in a mental state.");
                }
                if (CaravanFormingUtility.IsFormingCaravan(p))
                {
                    throw new CommandException(409, "Pawn " + p.LabelShort + " is already forming a caravan.");
                }
                if (p.Downed) downedPawns.Add(p);
                else pawns.Add(p);
            }

            Pawn leadColonist = pawns.FirstOrDefault(p => p.IsFreeColonist);
            if (leadColonist == null)
            {
                throw new CommandException(409, "A caravan must include at least one non-downed free colonist.");
            }

            List<TransferableOneWay> transferables = new List<TransferableOneWay>();
            foreach (Pawn p in pawns.Concat(downedPawns))
            {
                TransferableOneWay tr = new TransferableOneWay();
                tr.things.Add(p);
                tr.AdjustTo(1);
                transferables.Add(tr);
            }

            int requestedItems = 0;
            if (body.ItemIds != null && body.ItemIds.Length > 0)
            {
                foreach (string iid in body.ItemIds.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct())
                {
                    string q = iid.Trim();
                    Thing item = map.listerThings.AllThings.FirstOrDefault(t =>
                        t != null && t.Spawned && !t.Position.Fogged(map) && t.def.EverHaulable &&
                        (t.ThingID == q || t.GetUniqueLoadID() == q));
                    if (item == null)
                    {
                        throw new CommandException(404, "Item not found on map for caravan: " + iid);
                    }
                    TransferableOneWay tr = new TransferableOneWay();
                    tr.things.Add(item);
                    tr.AdjustTo(item.stackCount);
                    transferables.Add(tr);
                    requestedItems++;
                }
            }

            IntVec3 exitSpot;
            if (!RCellFinder.TryFindBestExitSpot(leadColonist, out exitSpot, TraverseMode.ByPawn))
            {
                throw new CommandException(409, "Could not find a reachable map exit spot for the caravan.");
            }
            IntVec3 meetingPoint;
            if (!RCellFinder.TryFindRandomSpotJustOutsideColony(leadColonist, out meetingPoint))
            {
                meetingPoint = leadColonist.Position;
            }

            CaravanFormingUtility.StartFormingCaravan(pawns, downedPawns, Faction.OfPlayer, transferables, meetingPoint, exitSpot, map.Tile, destTile);
            AgentLog.Done("Started forming caravan with " + AgentLog.Count(pawns.Count + downedPawns.Count, "pawn") + " heading to tile " + destTile.tileId, leadColonist);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("started", true),
                Dto.Field("pawnCount", pawns.Count + downedPawns.Count),
                Dto.Field("itemStackCount", requestedItems),
                Dto.Field("meetingPoint", ReadUtil.Cell(meetingPoint)),
                Dto.Field("exitSpot", ReadUtil.Cell(exitSpot)),
                Dto.Field("destinationTileId", destTile.tileId)));
        }

        public static BridgeResponse OrderCaravan(BridgeRequest request, RouteMatch route)
        {
            OrderCaravanBody body = CommandUtil.ReadBody<OrderCaravanBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            if (Find.World == null || Find.WorldObjects == null)
            {
                throw new CommandException(409, "No world is loaded.");
            }
            if (string.IsNullOrWhiteSpace(body.Action))
            {
                throw new CommandException(400, "Missing required field 'action' (move, trade, visit, enter, stop, or inspectGravship).");
            }

            string action = body.Action.Trim().ToLowerInvariant();
            if (action == "inspectgravship")
            {
                return CommandEnvelope.Ok(context, false, Dto.Obj(
                    Dto.Field("action", "inspectGravship"),
                    Dto.Field("gravships", CollectGravshipStatus().ToArray())));
            }

            if (!body.CaravanId.HasValue)
            {
                throw new CommandException(400, "Missing required field 'caravanId' (world object id from list_world_settlements).");
            }
            Caravan caravan = Find.WorldObjects.Caravans.FirstOrDefault(c => c != null && c.ID == body.CaravanId.Value && c.Faction == Faction.OfPlayer);
            if (caravan == null)
            {
                throw new CommandException(404, "Player caravan not found: " + body.CaravanId.Value);
            }

            if (action == "stop")
            {
                caravan.pather.StopDead();
                AgentLog.Done("Stopped caravan '" + caravan.Name + "'");
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("action", "stop"),
                    Dto.Field("caravan", SerializeCaravan(caravan))));
            }

            if (action == "move")
            {
                if (string.IsNullOrWhiteSpace(body.DestinationTile))
                {
                    throw new CommandException(400, "Action 'move' requires 'destinationTile'.");
                }
                PlanetTile dest = ParseTile(body.DestinationTile, caravan.Tile);
                if (!dest.Valid)
                {
                    throw new CommandException(400, "Invalid destinationTile: " + body.DestinationTile);
                }
                bool started = caravan.pather.StartPath(dest, null, true, true);
                if (!started)
                {
                    throw new CommandException(409, "Caravan could not path to tile " + dest.tileId + ".");
                }
                AgentLog.Done("Ordered caravan '" + caravan.Name + "' to move to tile " + dest.tileId);
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("action", "move"),
                    Dto.Field("caravan", SerializeCaravan(caravan))));
            }

            if (action == "trade" || action == "visit")
            {
                Settlement target = ResolveSettlement(body.SettlementId, body.DestinationTile, caravan.Tile);
                if (target == null)
                {
                    throw new CommandException(404, "Target settlement not found. Provide settlementId or destinationTile.");
                }
                CaravanArrivalAction arrival;
                if (action == "trade")
                {
                    FloatMenuAcceptanceReport rep = CaravanArrivalAction_Trade.CanTradeWith(caravan, target);
                    if (!rep.Accepted)
                    {
                        throw new CommandException(409, "Caravan cannot trade with " + target.Name + ": " + (string.IsNullOrWhiteSpace(rep.FailReason) ? "unavailable." : rep.FailReason.StripTags()));
                    }
                    arrival = new CaravanArrivalAction_Trade(target);
                }
                else
                {
                    FloatMenuAcceptanceReport rep = CaravanArrivalAction_VisitSettlement.CanVisit(caravan, target);
                    if (!rep.Accepted)
                    {
                        throw new CommandException(409, "Caravan cannot visit " + target.Name + ": " + (string.IsNullOrWhiteSpace(rep.FailReason) ? "unavailable." : rep.FailReason.StripTags()));
                    }
                    arrival = new CaravanArrivalAction_VisitSettlement(target);
                }

                if (caravan.Tile == target.Tile)
                {
                    arrival.Arrived(caravan);
                }
                else if (!caravan.pather.StartPath(target.Tile, arrival, true, true))
                {
                    throw new CommandException(409, "Caravan could not path to settlement " + target.Name + ".");
                }

                AgentLog.Done("Ordered caravan '" + caravan.Name + "' to " + action + " " + target.Name);
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("action", action),
                    Dto.Field("settlement", target.Name),
                    Dto.Field("caravan", SerializeCaravan(caravan))));
            }

            if (action == "enter")
            {
                MapParent mapParent = ResolveMapParent(body.SettlementId, body.DestinationTile, caravan.Tile);
                if (mapParent == null)
                {
                    throw new CommandException(404, "Target settlement/map parent not found for enter.");
                }
                FloatMenuAcceptanceReport rep = CaravanArrivalAction_Enter.CanEnter(caravan, mapParent);
                if (!rep.Accepted)
                {
                    throw new CommandException(409, "Caravan cannot enter " + mapParent.LabelCap + ": " + (string.IsNullOrWhiteSpace(rep.FailReason) ? "unavailable." : rep.FailReason.StripTags()));
                }
                CaravanArrivalAction_Enter arrival = new CaravanArrivalAction_Enter(mapParent);
                if (caravan.Tile == mapParent.Tile)
                {
                    arrival.Arrived(caravan);
                }
                else if (!caravan.pather.StartPath(mapParent.Tile, arrival, true, true))
                {
                    throw new CommandException(409, "Caravan could not path to " + mapParent.LabelCap + ".");
                }
                AgentLog.Done("Ordered caravan '" + caravan.Name + "' to enter " + mapParent.LabelCap);
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("action", "enter"),
                    Dto.Field("target", mapParent.LabelCap),
                    Dto.Field("caravan", SerializeCaravan(caravan))));
            }

            throw new CommandException(400, "Unknown action '" + body.Action + "'. Expected move, trade, visit, enter, stop, or inspectGravship.");
        }

        private static object SerializeCaravan(Caravan c)
        {
            return Dto.Obj(
                Dto.Field("id", c.ID),
                Dto.Field("name", c.Name),
                Dto.Field("tileId", c.Tile.tileId),
                Dto.Field("tile", ReadUtil.TileId(c.Tile)),
                Dto.Field("moving", c.pather != null && c.pather.Moving),
                Dto.Field("destinationTileId", c.pather != null && c.pather.Moving && c.pather.Destination.Valid ? (object)c.pather.Destination.tileId : null),
                Dto.Field("arrivalAction", c.pather != null && c.pather.ArrivalAction != null ? c.pather.ArrivalAction.Label : null),
                Dto.Field("pawns", c.PawnsListForReading.Select(p => Dto.Obj(
                    Dto.Field("id", p.ThingID),
                    Dto.Field("label", p.LabelShort))).ToArray()));
        }

        private static List<object> CollectGravshipStatus()
        {
            List<object> list = new List<object>();
            try
            {
                WorldComponent_GravshipController ctrl = Find.World == null ? null : Find.World.GetComponent<WorldComponent_GravshipController>();
                if (Find.Maps != null)
                {
                    foreach (Map m in Find.Maps)
                    {
                        if (m == null || m.listerBuildings == null) continue;
                        foreach (Building_GravEngine eng in m.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>())
                        {
                            if (eng == null) continue;
                            string[] missing = eng.MissingComponents == null
                                ? new string[0]
                                : eng.MissingComponents.Where(c => c != null).Select(c => c.defName).ToArray();
                            list.Add(Dto.Obj(
                               Dto.Field("id", eng.ThingID),
                               Dto.Field("name", eng.RenamableLabel),
                               Dto.Field("mapId", m.uniqueID.ToString()),
                               Dto.Field("position", ReadUtil.Cell(eng.Position)),
                               Dto.Field("totalFuel", Math.Round(eng.TotalFuel, 1)),
                               Dto.Field("maxFuel", Math.Round(eng.MaxFuel, 1)),
                               Dto.Field("maxLaunchDistance", eng.MaxLaunchDistance),
                               Dto.Field("cooldownCompleteTick", eng.cooldownCompleteTick),
                               Dto.Field("missingComponents", missing),
                               Dto.Field("isTravelling", ctrl != null && ctrl.IsGravshipTravelling)));
                        }
                    }
                }
            }
            catch { }
            return list;
        }

        private static PlanetTile ParseTile(string raw, PlanetTile referenceTile)
        {
            if (string.IsNullOrWhiteSpace(raw) || Find.WorldGrid == null) return PlanetTile.Invalid;
            string s = raw.Trim();
            int comma = s.IndexOf(',');
            int tileId;
            if (comma > 0)
            {
                if (!int.TryParse(s.Substring(0, comma), out tileId)) return PlanetTile.Invalid;
            }
            else if (!int.TryParse(s, out tileId))
            {
                return PlanetTile.Invalid;
            }
            if (tileId < 0 || tileId >= Find.WorldGrid.TilesCount) return PlanetTile.Invalid;
            PlanetLayer layer = referenceTile.Valid && referenceTile.Layer != null ? referenceTile.Layer : Find.WorldGrid.Surface;
            return new PlanetTile(tileId, layer);
        }

        private static Settlement ResolveSettlement(int? settlementId, string destTileStr, PlanetTile refTile)
        {
            if (settlementId.HasValue)
            {
                return Find.WorldObjects.Settlements.FirstOrDefault(s => s != null && s.ID == settlementId.Value);
            }
            PlanetTile tile = ParseTile(destTileStr, refTile);
            if (tile.Valid)
            {
                return Find.WorldObjects.SettlementAt(tile);
            }
            return null;
        }

        private static MapParent ResolveMapParent(int? id, string destTileStr, PlanetTile refTile)
        {
            if (id.HasValue)
            {
                return Find.WorldObjects.MapParents.FirstOrDefault(m => m != null && m.ID == id.Value);
            }
            PlanetTile tile = ParseTile(destTileStr, refTile);
            if (tile.Valid)
            {
                return Find.WorldObjects.MapParentAt(tile);
            }
            return null;
        }

        [DataContract]
        private sealed class FormCaravanBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "pawnIds")] public string[] PawnIds { get; set; }
            [DataMember(Name = "destinationTile")] public string DestinationTile { get; set; }
            [DataMember(Name = "itemIds")] public string[] ItemIds { get; set; }
        }

        [DataContract]
        private sealed class OrderCaravanBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "caravanId")] public int? CaravanId { get; set; }
            [DataMember(Name = "action")] public string Action { get; set; }
            [DataMember(Name = "destinationTile")] public string DestinationTile { get; set; }
            [DataMember(Name = "settlementId")] public int? SettlementId { get; set; }
        }
    }
}
