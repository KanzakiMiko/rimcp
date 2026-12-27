using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RiMCP.Bridge;
using Verse;

namespace RiMCP.Read
{
    // Exposes unfogged natural map features that neither find_things (haulables) nor list_buildings
    // (player-owned buildings) show: steam geysers, mineable ore veins (including modded ores like
    // Medieval Overhaul iron/coal), special landmarks (Anima tree, Void monolith, steles, shrines),
    // and neutral/ancient ruins with exact position and occupied rectangles.
    internal static class MapFeatureReadService
    {
        private const int DefaultLimit = 50;
        private const int MaxLimit = 200;

        public static BridgeResponse ListMapFeatures(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            Map map = context.Map;
            string category = (context.Request.Get("category") ?? "all").Trim().ToLowerInvariant();
            if (category != "all" && category != "geysers" && category != "ores" && category != "landmarks" && category != "ruins")
            {
                throw new BridgeException(400, "Query 'category' must be all, geysers, ores, landmarks, or ruins.");
            }
            string query = context.Request.Get("query");
            string q = string.IsNullOrWhiteSpace(query) ? null : query.Trim().ToLowerInvariant();
            int limit = Math.Max(1, Math.Min(MaxLimit, context.Request.OptionalInt("limit") ?? DefaultLimit));

            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            IntVec3 centre = colonists.Count > 0
                ? new IntVec3((int)Math.Round(colonists.Average(p => p.Position.x)), 0, (int)Math.Round(colonists.Average(p => p.Position.z)))
                : map.Center;

            object[] geysers = (category == "all" || category == "geysers") ? FindGeysers(map, centre, q) : null;
            object[] oreVeins = (category == "all" || category == "ores") ? FindOreVeins(map, centre, q, limit) : null;
            object[] landmarks = (category == "all" || category == "landmarks") ? FindLandmarks(map, centre, q, limit) : null;
            object[] ruins = (category == "all" || category == "ruins") ? FindNeutralRuins(map, centre, q, limit) : null;

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("category", category),
                Dto.Field("referenceCentre", Dto.Obj(Dto.Field("x", centre.x), Dto.Field("z", centre.z))),
                Dto.Field("geysers", geysers),
                Dto.Field("oreVeins", oreVeins),
                Dto.Field("landmarks", landmarks),
                Dto.Field("neutralRuins", ruins)));
        }

        private static object[] FindGeysers(Map map, IntVec3 centre, string q)
        {
            List<Thing> things = map.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser);
            if (things == null) return new object[0];
            List<object> result = new List<object>();
            foreach (Thing g in things.OrderBy(t => Distance(t.Position, centre)))
            {
                if (map.fogGrid.IsFogged(g.Position)) continue;
                if (!MatchesQuery(g.def.defName, g.Label, q)) continue;
                result.Add(DescribeThingFeature(g, centre));
            }
            return result.ToArray();
        }

        private static object[] FindOreVeins(Map map, IntVec3 centre, string q, int limit)
        {
            int w = map.Size.x;
            int h = map.Size.z;
            bool[,] visited = new bool[h, w];
            List<VeinSummary> veins = new List<VeinSummary>();

            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (visited[z, x]) continue;
                    IntVec3 cell = new IntVec3(x, 0, z);
                    if (map.fogGrid.IsFogged(cell)) continue;
                    Building edifice = cell.GetEdifice(map);
                    if (!IsOreRock(edifice)) continue;
                    ThingDef def = edifice.def;
                    string mineableLabel = def.building.mineableThing == null ? null : def.building.mineableThing.label;
                    string mineableDef = def.building.mineableThing == null ? null : def.building.mineableThing.defName;

                    // Flood-fill connected ore vein of the same defName.
                    Queue<IntVec3> queue = new Queue<IntVec3>();
                    queue.Enqueue(cell);
                    visited[z, x] = true;
                    int minX = x, maxX = x, minZ = z, maxZ = z;
                    long sumX = 0, sumZ = 0;
                    int count = 0;

                    while (queue.Count > 0)
                    {
                        IntVec3 cur = queue.Dequeue();
                        count++;
                        sumX += cur.x;
                        sumZ += cur.z;
                        if (cur.x < minX) minX = cur.x;
                        if (cur.x > maxX) maxX = cur.x;
                        if (cur.z < minZ) minZ = cur.z;
                        if (cur.z > maxZ) maxZ = cur.z;

                        for (int dz = -1; dz <= 1; dz++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                if (dx == 0 && dz == 0) continue;
                                int nx = cur.x + dx;
                                int nz = cur.z + dz;
                                if (nx < 0 || nx >= w || nz < 0 || nz >= h || visited[nz, nx]) continue;
                                IntVec3 nc = new IntVec3(nx, 0, nz);
                                if (map.fogGrid.IsFogged(nc)) continue;
                                Building ne = nc.GetEdifice(map);
                                if (ne != null && ne.def == def)
                                {
                                    visited[nz, nx] = true;
                                    queue.Enqueue(nc);
                                }
                            }
                        }
                    }

                    if (!MatchesQuery(def.defName + " " + (mineableDef ?? ""), (def.label ?? "") + " " + (mineableLabel ?? ""), q))
                    {
                        continue;
                    }

                    int cx = (int)Math.Round((double)sumX / count);
                    int cz = (int)Math.Round((double)sumZ / count);
                    veins.Add(new VeinSummary
                    {
                        DefName = def.defName,
                        Label = def.label,
                        MineableDef = mineableDef,
                        MineableLabel = mineableLabel,
                        Cells = count,
                        CX = cx,
                        CZ = cz,
                        MinX = minX,
                        MaxX = maxX,
                        MinZ = minZ,
                        MaxZ = maxZ,
                        Dist = Math.Abs(cx - centre.x) + Math.Abs(cz - centre.z)
                    });
                }
            }

            return veins
                .OrderBy(v => v.Dist)
                .ThenByDescending(v => v.Cells)
                .Take(limit)
                .Select(v => Dto.Obj(
                    Dto.Field("defName", v.DefName),
                    Dto.Field("label", v.Label),
                    Dto.Field("mineableThing", v.MineableDef == null ? null : Dto.Obj(Dto.Field("defName", v.MineableDef), Dto.Field("label", v.MineableLabel))),
                    Dto.Field("cellCount", v.Cells),
                    Dto.Field("center", Dto.Obj(Dto.Field("x", v.CX), Dto.Field("z", v.CZ))),
                    Dto.Field("occupies", Dto.Obj(Dto.Field("x", v.MinX), Dto.Field("z", v.MinZ), Dto.Field("width", v.MaxX - v.MinX + 1), Dto.Field("height", v.MaxZ - v.MinZ + 1))),
                    Dto.Field("distance", v.Dist)))
                .ToArray();
        }

        private static object[] FindLandmarks(Map map, IntVec3 centre, string q, int limit)
        {
            List<Thing> hits = new List<Thing>();
            foreach (Building b in map.listerBuildings.allBuildingsNonColonist)
            {
                if (b == null || !b.Spawned || map.fogGrid.IsFogged(b.Position)) continue;
                if (b.def == ThingDefOf.SteamGeyser) continue;
                if (b.def.building != null && b.def.building.isNaturalRock) continue;
                if (b.def.defName == "Wall" || b is Building_Door || b.def.passability == Traversability.Impassable && b.def.size.x == 1 && b.def.size.z == 1 && b.def.defName.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }
                if (!MatchesQuery(b.def.defName, b.Label, q)) continue;
                hits.Add(b);
            }

            // Special natural plants (Anima tree, Gauranlen tree, Polux tree, Harbinger tree, etc.).
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Plant))
            {
                if (t == null || !t.Spawned || map.fogGrid.IsFogged(t.Position)) continue;
                string dn = t.def.defName ?? string.Empty;
                bool special = dn.IndexOf("Anima", StringComparison.OrdinalIgnoreCase) >= 0
                    || dn.IndexOf("Gauranlen", StringComparison.OrdinalIgnoreCase) >= 0
                    || dn.IndexOf("Polux", StringComparison.OrdinalIgnoreCase) >= 0
                    || dn.IndexOf("Harbinger", StringComparison.OrdinalIgnoreCase) >= 0
                    || dn.IndexOf("Archean", StringComparison.OrdinalIgnoreCase) >= 0;
                if (!special) continue;
                if (!MatchesQuery(dn, t.Label, q)) continue;
                hits.Add(t);
            }

            return hits
                .OrderBy(t => Distance(t.Position, centre))
                .Take(limit)
                .Select(t => DescribeThingFeature(t, centre))
                .ToArray();
        }

        private static object[] FindNeutralRuins(Map map, IntVec3 centre, string q, int limit)
        {
            List<Building> wallBuildings = new List<Building>();
            foreach (Building b in map.listerBuildings.allBuildingsNonColonist)
            {
                if (b == null || !b.Spawned || map.fogGrid.IsFogged(b.Position)) continue;
                if (b.Faction != null && b.Faction == Faction.OfPlayer) continue;
                if (b.def.building != null && b.def.building.isNaturalRock) continue;
                if (b.def.defName == "Wall" || b is Building_Door || b.def.defName.IndexOf("Wall", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    wallBuildings.Add(b);
                }
            }

            // Cluster nearby neutral ruin walls within 4 cells into compact ruin bounding boxes.
            HashSet<int> used = new HashSet<int>();
            List<object> clusters = new List<object>();
            for (int i = 0; i < wallBuildings.Count; i++)
            {
                if (used.Contains(i)) continue;
                Queue<int> queue = new Queue<int>();
                queue.Enqueue(i);
                used.Add(i);
                int minX = int.MaxValue, maxX = int.MinValue, minZ = int.MaxValue, maxZ = int.MinValue;
                int count = 0;
                string sampleStuff = null;
                while (queue.Count > 0)
                {
                    int idx = queue.Dequeue();
                    Building cur = wallBuildings[idx];
                    count++;
                    if (sampleStuff == null && cur.Stuff != null) sampleStuff = cur.Stuff.defName;
                    if (cur.Position.x < minX) minX = cur.Position.x;
                    if (cur.Position.x > maxX) maxX = cur.Position.x;
                    if (cur.Position.z < minZ) minZ = cur.Position.z;
                    if (cur.Position.z > maxZ) maxZ = cur.Position.z;

                    for (int j = 0; j < wallBuildings.Count; j++)
                    {
                        if (used.Contains(j)) continue;
                        IntVec3 p = wallBuildings[j].Position;
                        if (Math.Abs(p.x - cur.Position.x) <= 4 && Math.Abs(p.z - cur.Position.z) <= 4)
                        {
                            used.Add(j);
                            queue.Enqueue(j);
                        }
                    }
                }
                if (count < 3) continue;
                int cx = (minX + maxX) / 2;
                int cz = (minZ + maxZ) / 2;
                if (!MatchesQuery("ruin " + (sampleStuff ?? ""), "ruin", q)) continue;
                clusters.Add(Dto.Obj(
                    Dto.Field("wallCount", count),
                    Dto.Field("material", sampleStuff),
                    Dto.Field("center", Dto.Obj(Dto.Field("x", cx), Dto.Field("z", cz))),
                    Dto.Field("occupies", Dto.Obj(Dto.Field("x", minX), Dto.Field("z", minZ), Dto.Field("width", maxX - minX + 1), Dto.Field("height", maxZ - minZ + 1))),
                    Dto.Field("distance", Math.Abs(cx - centre.x) + Math.Abs(cz - centre.z))));
            }
            return clusters.Take(limit).ToArray();
        }

        internal static bool IsOreRock(Building edifice)
        {
            if (edifice == null || edifice.def.building == null) return false;
            if (!edifice.def.building.isNaturalRock) return false;
            return edifice.def.building.isResourceRock;
        }

        private static object DescribeThingFeature(Thing t, IntVec3 centre)
        {
            CellRect rect = t.OccupiedRect();
            return Dto.Obj(
                Dto.Field("id", t.ThingID),
                Dto.Field("defName", t.def.defName),
                Dto.Field("label", t.LabelCap.ToString()),
                Dto.Field("faction", t.Faction == null ? null : t.Faction.Name),
                Dto.Field("position", Dto.Obj(Dto.Field("x", t.Position.x), Dto.Field("z", t.Position.z))),
                Dto.Field("occupies", Dto.Obj(
                    Dto.Field("x", rect.minX),
                    Dto.Field("z", rect.minZ),
                    Dto.Field("width", rect.Width),
                    Dto.Field("height", rect.Height))),
                Dto.Field("distance", Distance(t.Position, centre)));
        }

        private static int Distance(IntVec3 a, IntVec3 b)
        {
            return Math.Abs(a.x - b.x) + Math.Abs(a.z - b.z);
        }

        private static bool MatchesQuery(string defText, string labelText, string q)
        {
            if (q == null) return true;
            return (defText != null && defText.ToLowerInvariant().Contains(q))
                || (labelText != null && labelText.ToLowerInvariant().Contains(q));
        }

        private sealed class VeinSummary
        {
            public string DefName, Label, MineableDef, MineableLabel;
            public int Cells, CX, CZ, MinX, MaxX, MinZ, MaxZ, Dist;
        }
    }
}
