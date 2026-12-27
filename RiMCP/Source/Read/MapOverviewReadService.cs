using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using RimWorld;
using RiMCP.Bridge;
using Verse;

namespace RiMCP.Read
{
    // Exports the full current map in one fast call to both an ASCII grid (.txt) and a color-coded
    // PNG minimap (.png), plus structured spatial summaries (rich soil clusters, geysers, unexplored
    // pockets, colony bounds) so agents can plan the whole estate without burning 50 map_view calls.
    internal static class MapOverviewReadService
    {
        public static BridgeResponse ExportMapOverview(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || context.Map == null)
            {
                throw new BridgeException(409, "No map is loaded.");
            }
            Map map = context.Map;
            int w = map.Size.x;
            int h = map.Size.z;
            int scale = Math.Max(1, Math.Min(4, context.Request.OptionalInt("scale") ?? 3));

            char[,] grid = new char[h, w];
            Dictionary<char, int> counts = new Dictionary<char, int>();
            float farmable = GrowingSummary.ZoneMinFertility();

            int colMinX = w, colMaxX = -1, colMinZ = h, colMaxZ = -1;
            int colCount = 0;

            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    IntVec3 cell = new IntVec3(x, 0, z);
                    char sym = ClassifyCell(cell, map, farmable);
                    grid[z, x] = sym;
                    int prev;
                    counts.TryGetValue(sym, out prev);
                    counts[sym] = prev + 1;

                    if (sym == '#' || sym == '+' || sym == '=' || sym == '%' || sym == 'x')
                    {
                        Building b = cell.GetEdifice(map);
                        Zone zn = map.zoneManager.ZoneAt(cell);
                        bool owned = (b != null && b.Faction == Faction.OfPlayer) || zn != null || sym == 'x';
                        if (owned)
                        {
                            if (x < colMinX) colMinX = x;
                            if (x > colMaxX) colMaxX = x;
                            if (z < colMinZ) colMinZ = z;
                            if (z > colMaxZ) colMaxZ = z;
                            colCount++;
                        }
                    }
                }
            }

            // Overlay colonists for crisp visibility on the minimap.
            List<Pawn> colonists = map.mapPawns.FreeColonistsSpawned.ToList();
            IntVec3 centre = colonists.Count > 0
                ? new IntVec3((int)Math.Round(colonists.Average(p => p.Position.x)), 0, (int)Math.Round(colonists.Average(p => p.Position.z)))
                : map.Center;
            foreach (Pawn p in colonists)
            {
                if (p.Position.InBounds(map))
                {
                    grid[p.Position.z, p.Position.x] = 'C';
                }
            }

            // Find steam geysers (unfogged only).
            List<object> geysers = new List<object>();
            List<Thing> geyserThings = map.listerThings.ThingsOfDef(ThingDefOf.SteamGeyser);
            if (geyserThings != null)
            {
                foreach (Thing g in geyserThings)
                {
                    if (!map.fogGrid.IsFogged(g.Position))
                    {
                        int dist = Math.Abs(g.Position.x - centre.x) + Math.Abs(g.Position.z - centre.z);
                        geysers.Add(Dto.Obj(
                            Dto.Field("x", g.Position.x),
                            Dto.Field("z", g.Position.z),
                            Dto.Field("distance", dist)));
                    }
                }
            }

            // Find top rich-soil 10x10 clusters sorted by distance from colony centre.
            List<RichCluster> richClusters = new List<RichCluster>();
            for (int bz = 0; bz < h; bz += 10)
            {
                for (int bx = 0; bx < w; bx += 10)
                {
                    int rich = 0;
                    for (int z = bz; z < Math.Min(h, bz + 10); z++)
                    {
                        for (int x = bx; x < Math.Min(w, bx + 10); x++)
                        {
                            if (grid[z, x] == ':') rich++;
                        }
                    }
                    if (rich >= 15)
                    {
                        int dist = Math.Abs(bx + 5 - centre.x) + Math.Abs(bz + 5 - centre.z);
                        richClusters.Add(new RichCluster { X = bx, Z = bz, Cells = rich, Dist = dist });
                    }
                }
            }
            object[] topRich = richClusters
                .OrderBy(c => c.Dist)
                .Take(12)
                .Select(c => Dto.Obj(Dto.Field("x", c.X), Dto.Field("z", c.Z), Dto.Field("width", 10), Dto.Field("height", 10), Dto.Field("richCells", c.Cells), Dto.Field("distance", c.Dist)))
                .ToArray();

            // Write outputs under <SaveDataFolder>/RiMCP/
            string outDir = Path.Combine(GenFilePaths.SaveDataFolderPath, "RiMCP");
            Directory.CreateDirectory(outDir);
            string stem = "map_overview_" + map.uniqueID;
            string txtPath = Path.Combine(outDir, stem + ".txt");
            string pngPath = Path.Combine(outDir, stem + ".png");

            using (StreamWriter sw = new StreamWriter(txtPath, false, Encoding.UTF8))
            {
                for (int z = h - 1; z >= 0; z--)
                {
                    char[] line = new char[w];
                    for (int x = 0; x < w; x++) line[x] = grid[z, x];
                    sw.WriteLine(line);
                }
            }

            WriteColorPng(pngPath, grid, w, h, scale);

            Dictionary<string, object> countDto = new Dictionary<string, object>();
            foreach (KeyValuePair<char, int> kv in counts.OrderByDescending(p => p.Value))
            {
                countDto[kv.Key.ToString()] = kv.Value;
            }

            object colonyBounds = colCount > 0
                ? Dto.Obj(Dto.Field("minX", colMinX), Dto.Field("maxX", colMaxX), Dto.Field("minZ", colMinZ), Dto.Field("maxZ", colMaxZ))
                : null;

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("width", w),
                Dto.Field("height", h),
                Dto.Field("scale", scale),
                Dto.Field("txtPath", txtPath),
                Dto.Field("pngPath", pngPath),
                Dto.Field("colonistCentre", Dto.Obj(Dto.Field("x", centre.x), Dto.Field("z", centre.z))),
                Dto.Field("colonyBounds", colonyBounds),
                Dto.Field("counts", countDto),
                Dto.Field("steamGeysers", geysers.ToArray()),
                Dto.Field("nearestRichSoil", topRich)));
        }

        private static char ClassifyCell(IntVec3 cell, Map map, float farmable)
        {
            if (map.fogGrid.IsFogged(cell))
            {
                return '?';
            }
            Building edifice = cell.GetEdifice(map);
            if (edifice != null)
            {
                if (edifice.def == ThingDefOf.SteamGeyser) return 'G';
                if (edifice.def.building != null && edifice.def.building.isNaturalRock)
                {
                    return edifice.def.building.isResourceRock ? 'O' : '^';
                }
                if (edifice is Frame) return 'x';
                if (edifice is Building_Door) return '+';
                if (edifice.def.passability == Traversability.Impassable) return '#';
                return 'b';
            }
            List<Thing> things = cell.GetThingList(map);
            bool hasItem = false;
            bool hasTree = false;
            for (int i = 0; i < things.Count; i++)
            {
                Thing t = things[i];
                if (t is Blueprint || t is Frame) return 'x';
                if (t is Plant pl && pl.def.plant != null && pl.def.plant.IsTree) hasTree = true;
                else if (t.def.category == ThingCategory.Item) hasItem = true;
            }
            if (hasTree) return 't';
            if (hasItem) return '*';

            Zone zone = map.zoneManager.ZoneAt(cell);
            if (zone is Zone_Stockpile) return '=';
            if (zone is Zone_Growing) return '%';

            TerrainDef terrain = cell.GetTerrain(map);
            if (terrain != null)
            {
                if (terrain.IsWater) return terrain.passability == Traversability.Impassable ? 'w' : '~';
                float fert = map.fertilityGrid.FertilityAt(cell);
                if (fert >= 1.35f) return ':';
                if (fert >= farmable) return '.';
                if (fert > 0f) return ',';
            }
            return '_';
        }

        private static void WriteColorPng(string path, char[,] grid, int w, int h, int scale)
        {
            int pw = w * scale;
            int ph = h * scale;
            int stride = 1 + pw * 3;
            byte[] raw = new byte[ph * stride];

            for (int py = 0; py < ph; py++)
            {
                int rowStart = py * stride;
                raw[rowStart] = 0; // PNG filter type None
                int z = h - 1 - (py / scale);
                bool gridZ = (z % 25 == 0) && (py % scale == 0);
                for (int px = 0; px < pw; px++)
                {
                    int x = px / scale;
                    byte r, g, b;
                    ColorFor(grid[z, x], out r, out g, out b);
                    if (gridZ || ((x % 25 == 0) && (px % scale == 0)))
                    {
                        r = (byte)(r * 72 / 100);
                        g = (byte)(g * 72 / 100);
                        b = (byte)(b * 72 / 100);
                    }
                    int idx = rowStart + 1 + px * 3;
                    raw[idx] = r;
                    raw[idx + 1] = g;
                    raw[idx + 2] = b;
                }
            }

            byte[] zlibData = ZlibCompress(raw);
            using (FileStream fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                fs.Write(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }, 0, 8);
                byte[] ihdr = new byte[13];
                WriteBE32(ihdr, 0, pw);
                WriteBE32(ihdr, 4, ph);
                ihdr[8] = 8; // bit depth
                ihdr[9] = 2; // RGB
                WriteChunk(fs, "IHDR", ihdr);
                WriteChunk(fs, "IDAT", zlibData);
                WriteChunk(fs, "IEND", new byte[0]);
            }
        }

        private static void ColorFor(char ch, out byte r, out byte g, out byte b)
        {
            switch (ch)
            {
                case '.': r = 138; g = 122; b = 92; return;
                case ',': r = 152; g = 140; b = 112; return;
                case ':': r = 46; g = 204; b = 64; return;
                case 't': r = 76; g = 132; b = 62; return;
                case '_': r = 110; g = 106; b = 102; return;
                case '^': r = 72; g = 68; b = 76; return;
                case 'O': r = 255; g = 190; b = 40; return;
                case 'G': r = 255; g = 60; b = 220; return;
                case '?': r = 28; g = 18; b = 42; return;
                case '~': r = 45; g = 130; b = 220; return;
                case 'w': r = 20; g = 75; b = 175; return;
                case '#': r = 245; g = 245; b = 245; return;
                case '+': r = 255; g = 155; b = 30; return;
                case 'b': r = 90; g = 210; b = 230; return;
                case 'x': r = 0; g = 220; b = 255; return;
                case '=': r = 235; g = 200; b = 60; return;
                case '%': r = 120; g = 230; b = 90; return;
                case '*': r = 195; g = 165; b = 110; return;
                case 'C': r = 255; g = 50; b = 50; return;
                default: r = 180; g = 180; b = 180; return;
            }
        }

        private static byte[] ZlibCompress(byte[] data)
        {
            using (MemoryStream ms = new MemoryStream())
            {
                // Standard zlib header (deflate, 32K window)
                ms.WriteByte(0x78);
                ms.WriteByte(0x9C);
                using (DeflateStream ds = new DeflateStream(ms, CompressionLevel.Fastest, true))
                {
                    ds.Write(data, 0, data.Length);
                }
                uint adler = Adler32(data);
                byte[] tail = new byte[4];
                WriteBE32(tail, 0, (int)adler);
                ms.Write(tail, 0, 4);
                return ms.ToArray();
            }
        }

        private static uint Adler32(byte[] data)
        {
            const uint mod = 65521;
            uint s1 = 1, s2 = 0;
            for (int i = 0; i < data.Length; i++)
            {
                s1 = (s1 + data[i]) % mod;
                s2 = (s2 + s1) % mod;
            }
            return (s2 << 16) | s1;
        }

        private static void WriteChunk(Stream s, string tag, byte[] data)
        {
            byte[] len = new byte[4];
            WriteBE32(len, 0, data.Length);
            byte[] tagBytes = Encoding.ASCII.GetBytes(tag);
            s.Write(len, 0, 4);
            s.Write(tagBytes, 0, 4);
            if (data.Length > 0) s.Write(data, 0, data.Length);
            uint crc = Crc32(tagBytes, data);
            byte[] crcBytes = new byte[4];
            WriteBE32(crcBytes, 0, (int)crc);
            s.Write(crcBytes, 0, 4);
        }

        private static void WriteBE32(byte[] buf, int off, int val)
        {
            buf[off] = (byte)((val >> 24) & 0xFF);
            buf[off + 1] = (byte)((val >> 16) & 0xFF);
            buf[off + 2] = (byte)((val >> 8) & 0xFF);
            buf[off + 3] = (byte)(val & 0xFF);
        }

        private static uint Crc32(byte[] a, byte[] b)
        {
            uint crc = 0xFFFFFFFFu;
            crc = CrcUpdate(crc, a);
            crc = CrcUpdate(crc, b);
            return crc ^ 0xFFFFFFFFu;
        }

        private static uint CrcUpdate(uint crc, byte[] data)
        {
            for (int i = 0; i < data.Length; i++)
            {
                crc ^= data[i];
                for (int k = 0; k < 8; k++)
                {
                    crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : (crc >> 1);
                }
            }
            return crc;
        }

        private sealed class RichCluster
        {
            public int X, Z, Cells, Dist;
        }
    }
}
