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
    // Live in-memory pawn customization (gated under GameSetup / Full control).
    // Supports renaming, age, traits, skills, relations, needs, and clearing specific memories
    // without touching save XML or reloading.
    internal static class PawnEditCommandService
    {
        private const long TicksPerYear = 3600000L;

        public static BridgeResponse EditPawn(BridgeRequest request, RouteMatch route)
        {
            if (!BridgeRuntime.EditorToolsAllowed)
            {
                throw new CommandException(403, "Live pawn editing is disabled. Enable 'Editor / Dev tools (live pawn editing)' in Mod Settings -> RimMCP -> Safety.");
            }
            EditPawnBody body = CommandUtil.ReadBody<EditPawnBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);

            string pawnId = route["pawnId"];
            Pawn pawn = PawnReadService.FindPawn(context.Map, pawnId);
            if (pawn == null)
            {
                throw new CommandException(404, "Pawn not found: " + pawnId);
            }

            List<string> changes = new List<string>();

            // 1. Name
            if (!string.IsNullOrEmpty(body.SingleName))
            {
                pawn.Name = new NameSingle(body.SingleName.Trim());
                changes.Add("singleName=" + pawn.Name.ToStringShort);
            }
            else if (body.FirstName != null || body.NickName != null || body.LastName != null)
            {
                NameTriple cur = pawn.Name as NameTriple;
                string first = body.FirstName ?? (cur != null ? cur.First : pawn.LabelShort);
                string nick = body.NickName ?? (cur != null ? cur.Nick : first);
                string last = body.LastName ?? (cur != null ? cur.Last : string.Empty);
                pawn.Name = new NameTriple(first, nick, last);
                changes.Add("name=" + pawn.Name.ToStringFull);
            }

            // 2. Biological age
            if (body.AgeYears.HasValue)
            {
                if (body.AgeYears.Value < 0 || body.AgeYears.Value > 1000)
                {
                    throw new CommandException(400, "Field 'ageYears' must be between 0 and 1000.");
                }
                pawn.ageTracker.AgeBiologicalTicks = (long)Math.Round(body.AgeYears.Value * TicksPerYear);
                changes.Add("ageYears=" + pawn.ageTracker.AgeBiologicalYears);
            }

            // 3. Traits
            if (body.RemoveTraits != null && pawn.story != null && pawn.story.traits != null)
            {
                foreach (string defName in body.RemoveTraits)
                {
                    if (string.IsNullOrWhiteSpace(defName)) continue;
                    TraitDef td = DefDatabase<TraitDef>.GetNamedSilentFail(defName.Trim());
                    if (td == null) continue;
                    Trait existing = pawn.story.traits.GetTrait(td);
                    if (existing != null)
                    {
                        pawn.story.traits.RemoveTrait(existing, true);
                        changes.Add("-trait:" + td.defName);
                    }
                }
            }
            if (body.AddTraits != null && pawn.story != null && pawn.story.traits != null)
            {
                foreach (TraitSpecBody spec in body.AddTraits)
                {
                    if (spec == null || string.IsNullOrWhiteSpace(spec.DefName)) continue;
                    TraitDef td = DefDatabase<TraitDef>.GetNamedSilentFail(spec.DefName.Trim());
                    if (td == null)
                    {
                        throw new CommandException(400, "Unknown TraitDef: " + spec.DefName);
                    }
                    int degree = spec.Degree ?? 0;
                    Trait existing = pawn.story.traits.GetTrait(td);
                    if (existing != null)
                    {
                        pawn.story.traits.RemoveTrait(existing, true);
                    }
                    pawn.story.traits.GainTrait(new Trait(td, degree, forced: true), true);
                    changes.Add("+trait:" + td.defName + (spec.Degree.HasValue ? "(" + degree + ")" : ""));
                }
            }

            // 4. Skills
            if (body.Skills != null && pawn.skills != null)
            {
                foreach (SkillSpecBody sk in body.Skills)
                {
                    if (sk == null || string.IsNullOrWhiteSpace(sk.DefName)) continue;
                    SkillDef sd = DefDatabase<SkillDef>.GetNamedSilentFail(sk.DefName.Trim());
                    if (sd == null)
                    {
                        throw new CommandException(400, "Unknown SkillDef: " + sk.DefName);
                    }
                    SkillRecord rec = pawn.skills.GetSkill(sd);
                    if (rec == null) continue;
                    if (sk.Level.HasValue)
                    {
                        rec.levelInt = Math.Max(0, Math.Min(20, sk.Level.Value));
                        rec.xpSinceLastLevel = 0f;
                    }
                    if (!string.IsNullOrWhiteSpace(sk.Passion))
                    {
                        Passion parsed;
                        if (!Enum.TryParse(sk.Passion.Trim(), true, out parsed))
                        {
                            throw new CommandException(400, "Unknown passion: " + sk.Passion + " (use None, Minor, or Major).");
                        }
                        rec.passion = parsed;
                    }
                    changes.Add("skill:" + sd.defName + "=" + rec.levelInt + "/" + rec.passion);
                }
                pawn.skills.Notify_SkillDisablesChanged();
            }

            // 5. Direct relations
            if (body.RemoveRelations != null && pawn.relations != null)
            {
                foreach (RelationSpecBody rel in body.RemoveRelations)
                {
                    if (rel == null || string.IsNullOrWhiteSpace(rel.DefName) || string.IsNullOrWhiteSpace(rel.OtherPawnId)) continue;
                    PawnRelationDef rd = DefDatabase<PawnRelationDef>.GetNamedSilentFail(rel.DefName.Trim());
                    Pawn other = PawnReadService.FindPawn(context.Map, rel.OtherPawnId);
                    if (rd != null && other != null && pawn.relations.TryRemoveDirectRelation(rd, other))
                    {
                        changes.Add("-rel:" + rd.defName + ":" + other.LabelShort);
                    }
                }
            }
            if (body.AddRelations != null && pawn.relations != null)
            {
                foreach (RelationSpecBody rel in body.AddRelations)
                {
                    if (rel == null || string.IsNullOrWhiteSpace(rel.DefName) || string.IsNullOrWhiteSpace(rel.OtherPawnId)) continue;
                    PawnRelationDef rd = DefDatabase<PawnRelationDef>.GetNamedSilentFail(rel.DefName.Trim());
                    if (rd == null) throw new CommandException(400, "Unknown PawnRelationDef: " + rel.DefName);
                    Pawn other = PawnReadService.FindPawn(context.Map, rel.OtherPawnId);
                    if (other == null) throw new CommandException(404, "Other pawn not found: " + rel.OtherPawnId);
                    if (!pawn.relations.DirectRelationExists(rd, other))
                    {
                        pawn.relations.AddDirectRelation(rd, other);
                        changes.Add("+rel:" + rd.defName + ":" + other.LabelShort);
                    }
                }
            }

            // 6. Needs
            if (body.Needs != null && pawn.needs != null)
            {
                foreach (NeedSpecBody ns in body.Needs)
                {
                    if (ns == null || string.IsNullOrWhiteSpace(ns.DefName) || !ns.Level.HasValue) continue;
                    NeedDef nd = DefDatabase<NeedDef>.GetNamedSilentFail(ns.DefName.Trim());
                    if (nd == null) throw new CommandException(400, "Unknown NeedDef: " + ns.DefName);
                    Need need = pawn.needs.TryGetNeed(nd);
                    if (need != null)
                    {
                        need.CurLevelPercentage = Math.Max(0f, Math.Min(1f, ns.Level.Value));
                        changes.Add("need:" + nd.defName + "=" + Math.Round(need.CurLevelPercentage, 2));
                    }
                }
            }

            // 7. Remove specific mood memories
            if (body.RemoveMemories != null && pawn.needs != null && pawn.needs.mood != null && pawn.needs.mood.thoughts != null && pawn.needs.mood.thoughts.memories != null)
            {
                foreach (string defName in body.RemoveMemories)
                {
                    if (string.IsNullOrWhiteSpace(defName)) continue;
                    ThoughtDef td = DefDatabase<ThoughtDef>.GetNamedSilentFail(defName.Trim());
                    if (td != null)
                    {
                        pawn.needs.mood.thoughts.memories.RemoveMemoriesOfDef(td);
                        changes.Add("-memory:" + td.defName);
                    }
                }
            }

            // 8. Heal all injuries/diseases/missing parts (editor/dev helper)
            if (body.HealAll == true)
            {
                int healed = HealPawnCompletely(pawn);
                changes.Add("healAll(" + healed + ")");
            }

            // 9. Clear active mental state
            if (body.ClearMentalState == true && pawn.mindState != null && pawn.mindState.mentalStateHandler != null && pawn.InMentalState)
            {
                string prevState = pawn.MentalStateDef == null ? "mentalState" : pawn.MentalStateDef.defName;
                pawn.mindState.mentalStateHandler.Reset();
                changes.Add("clearMentalState(" + prevState + ")");
            }

            if (changes.Count > 0)
            {
                AgentLog.Done("Edited pawn " + pawn.LabelShort + ": " + string.Join(", ", changes.Take(4).ToArray()), pawn);
            }
            return CommandEnvelope.Ok(context, changes.Count > 0, Dto.Obj(
                Dto.Field("pawn", Dto.Obj(
                    Dto.Field("id", pawn.ThingID),
                    Dto.Field("label", pawn.LabelShort),
                    Dto.Field("name", pawn.Name == null ? null : pawn.Name.ToStringFull),
                    Dto.Field("ageBiologicalYears", pawn.ageTracker.AgeBiologicalYears))),
                Dto.Field("changes", changes.ToArray())));
        }

        public static BridgeResponse ResurrectPawn(BridgeRequest request, RouteMatch route)
        {
            if (!BridgeRuntime.EditorToolsAllowed)
            {
                throw new CommandException(403, "Pawn resurrection is disabled. Enable 'Editor / Dev tools (live pawn editing)' in Mod Settings -> RimMCP -> Safety.");
            }
            ResurrectPawnBody body = CommandUtil.ReadBody<ResurrectPawnBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (string.IsNullOrWhiteSpace(body.PawnId))
            {
                throw new CommandException(400, "Missing required field 'pawnId'.");
            }

            string query = body.PawnId.Trim();
            Corpse foundCorpse = null;
            Pawn pawn = null;

            // 1. Search spawned corpses on the map
            foreach (Thing t in map.listerThings.ThingsInGroup(ThingRequestGroup.Corpse))
            {
                Corpse c = t as Corpse;
                if (c == null || c.InnerPawn == null) continue;
                if (MatchesPawnQuery(c.InnerPawn, query) || string.Equals(c.ThingID, query, StringComparison.OrdinalIgnoreCase))
                {
                    foundCorpse = c;
                    pawn = c.InnerPawn;
                    break;
                }
            }

            // 1b. Search buried corpses inside graves / sarcophagi
            if (pawn == null && map.listerBuildings != null)
            {
                foreach (Building b in map.listerBuildings.allBuildingsColonist)
                {
                    Building_CorpseCasket casket = b as Building_CorpseCasket;
                    if (casket == null || !casket.HasCorpse || casket.Corpse == null || casket.Corpse.InnerPawn == null) continue;
                    if (MatchesPawnQuery(casket.Corpse.InnerPawn, query) || string.Equals(casket.Corpse.ThingID, query, StringComparison.OrdinalIgnoreCase))
                    {
                        Corpse buried = casket.Corpse;
                        casket.EjectContents();
                        foundCorpse = buried;
                        pawn = buried.InnerPawn;
                        break;
                    }
                }
            }

            // 2. Search world dead pawns (covers eaten/destroyed corpses)
            if (pawn == null && Find.WorldPawns != null)
            {
                pawn = Find.WorldPawns.AllPawnsDead.FirstOrDefault(p => MatchesPawnQuery(p, query));
            }

            // 3. Check if already alive on map
            if (pawn == null)
            {
                Pawn alive = PawnReadService.FindPawn(map, query);
                if (alive != null && !alive.Dead)
                {
                    throw new CommandException(409, "Pawn '" + alive.LabelShort + "' is already alive.");
                }
                throw new CommandException(404, "Dead pawn or corpse not found on map or in WorldPawns: " + body.PawnId);
            }

            bool healAll = body.HealAll ?? true;
            bool clearMemories = body.ClearDeathMemories ?? true;
            IntVec3 desiredSpot = ResolveSpawnSpot(map, body.X, body.Z, foundCorpse != null ? (IntVec3?)foundCorpse.Position : null);

            bool corpseWasMissing = foundCorpse == null;
            if (pawn.Discarded)
            {
                // Eaten/destroyed corpses can leave the inner Pawn marked Discarded, which
                // causes ResurrectionUtility.TryResurrect to refuse unless reset to Unspawned.
                pawn.ForceSetStateToUnspawned();
            }
            ResurrectionParams parms = new ResurrectionParams
            {
                restoreMissingParts = true,
                removeDiedThoughts = clearMemories,
                noLord = true,
                dontSpawn = corpseWasMissing,
                gettingScarsChance = 0f
            };

            bool ok = ResurrectionUtility.TryResurrect(pawn, parms);
            if (!ok && pawn.Dead)
            {
                throw new CommandException(500, "ResurrectionUtility.TryResurrect failed for " + pawn.LabelShort + ".");
            }

            if (healAll)
            {
                HealPawnCompletely(pawn);
            }

            if (!pawn.Spawned)
            {
                if (Find.WorldPawns != null && Find.WorldPawns.Contains(pawn))
                {
                    Find.WorldPawns.RemovePawn(pawn);
                }
                GenSpawn.Spawn(pawn, desiredSpot, map, WipeMode.Vanish);
            }
            else if (body.X.HasValue && body.Z.HasValue)
            {
                pawn.Position = desiredSpot;
                if (pawn.pather != null) pawn.pather.StopDead();
            }

            int clearedMemories = 0;
            if (clearMemories)
            {
                clearedMemories = ClearColonyDeathMemories(map);
            }

            AgentLog.Done("Resurrected " + pawn.LabelShort + (corpseWasMissing ? " (restored from WorldPawns)" : ""), pawn);
            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("pawn", SummaryDto.Pawn(pawn)),
                Dto.Field("position", ReadUtil.Cell(pawn.Position)),
                Dto.Field("corpseWasMissing", corpseWasMissing),
                Dto.Field("healedAll", healAll),
                Dto.Field("clearedDeathMemories", clearedMemories)));
        }

        public static BridgeResponse SpawnPawn(BridgeRequest request, RouteMatch route)
        {
            if (!BridgeRuntime.EditorToolsAllowed)
            {
                throw new CommandException(403, "Pawn spawning is disabled. Enable 'Editor / Dev tools (live pawn editing)' in Mod Settings -> RimMCP -> Safety.");
            }
            SpawnPawnBody body = CommandUtil.ReadBody<SpawnPawnBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            if (string.IsNullOrWhiteSpace(body.PawnKindDefName))
            {
                throw new CommandException(400, "Missing required field 'pawnKindDefName'.");
            }
            PawnKindDef kind = DefDatabase<PawnKindDef>.GetNamedSilentFail(body.PawnKindDefName.Trim());
            if (kind == null)
            {
                throw new CommandException(404, "Unknown PawnKindDef: " + body.PawnKindDefName);
            }

            Faction faction = ResolveSpawnFaction(body.Faction);
            Gender? gender = null;
            if (!string.IsNullOrWhiteSpace(body.Gender))
            {
                Gender parsed;
                if (!Enum.TryParse(body.Gender.Trim(), true, out parsed))
                {
                    throw new CommandException(400, "Unknown gender '" + body.Gender + "' (use Male, Female, or None).");
                }
                gender = parsed;
            }

            // Validate bondToPawnId before generating/spawning so an invalid id never leaks a pawn.
            Pawn bondMaster = null;
            if (!string.IsNullOrWhiteSpace(body.BondToPawnId))
            {
                bondMaster = PawnReadService.FindPawn(map, body.BondToPawnId.Trim());
                if (bondMaster == null)
                {
                    throw new CommandException(404, "Bond target pawn not found: " + body.BondToPawnId);
                }
            }

            IntVec3 spot = ResolveSpawnSpot(map, body.X, body.Z, null);
            PawnGenerationRequest genReq = new PawnGenerationRequest(
                kind,
                faction,
                PawnGenerationContext.NonPlayer,
                tile: map.Tile,
                forceGenerateNewPawn: true,
                allowDead: false,
                allowDowned: false,
                canGeneratePawnRelations: false,
                fixedBiologicalAge: body.AgeYears.HasValue ? (float?)body.AgeYears.Value : null,
                fixedGender: gender);

            Pawn pawn = PawnGenerator.GeneratePawn(genReq);
            if (pawn == null)
            {
                throw new CommandException(500, "PawnGenerator returned null for " + kind.defName + ".");
            }

            if (!string.IsNullOrWhiteSpace(body.Name))
            {
                string trimmed = body.Name.Trim();
                if (pawn.RaceProps != null && pawn.RaceProps.Humanlike && trimmed.Contains(" "))
                {
                    string[] parts = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                    pawn.Name = new NameTriple(parts[0], parts[0], parts[parts.Length - 1]);
                }
                else
                {
                    pawn.Name = new NameSingle(trimmed);
                }
            }

            GenSpawn.Spawn(pawn, spot, map, WipeMode.Vanish);

            bool bonded = false;
            if (bondMaster != null)
            {
                if (pawn.relations != null && !pawn.relations.DirectRelationExists(PawnRelationDefOf.Bond, bondMaster))
                {
                    pawn.relations.AddDirectRelation(PawnRelationDefOf.Bond, bondMaster);
                    bonded = true;
                }
                if (pawn.playerSettings != null && pawn.IsColonyAnimal)
                {
                    pawn.playerSettings.Master = bondMaster;
                }
            }

            AgentLog.Done("Spawned " + pawn.LabelShort + " (" + kind.defName + ")", pawn);
            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("pawn", SummaryDto.Pawn(pawn)),
                Dto.Field("kindDef", ReadUtil.Def(kind)),
                Dto.Field("position", ReadUtil.Cell(pawn.Position)),
                Dto.Field("bonded", bonded)));
        }

        private static int HealPawnCompletely(Pawn pawn)
        {
            if (pawn == null || pawn.health == null || pawn.health.hediffSet == null) return 0;
            int removed = 0;
            List<Hediff> snapshot = pawn.health.hediffSet.hediffs.ToList();
            foreach (Hediff h in snapshot)
            {
                if (h == null) continue;
                bool isBad = h is Hediff_Injury || h is Hediff_MissingPart || (h.def != null && (h.def.isBad || h.def.makesSickThought || h.def.lethalSeverity > 0f));
                if (isBad)
                {
                    pawn.health.RemoveHediff(h);
                    removed++;
                }
            }
            pawn.health.hediffSet.DirtyCache();
            if (pawn.health.capacities != null)
            {
                pawn.health.capacities.Notify_CapacityLevelsDirty();
            }
            return removed;
        }

        private static int ClearColonyDeathMemories(Map map)
        {
            string[] deathThoughtDefs =
            {
                "BondedAnimalDied", "ColonistDied", "KnowColonistDied",
                "MySonDied", "MyDaughterDied", "MyLoverDied", "MySpouseDied",
                "MyHusbandDied", "MyWifeDied", "PawnWithGoodOpinionDied"
            };
            List<ThoughtDef> defs = deathThoughtDefs
                .Select(n => DefDatabase<ThoughtDef>.GetNamedSilentFail(n))
                .Where(d => d != null)
                .ToList();
            int count = 0;
            if (map == null || map.mapPawns == null) return 0;
            foreach (Pawn c in map.mapPawns.FreeColonistsSpawned)
            {
                MemoryThoughtHandler mem = c.needs == null || c.needs.mood == null || c.needs.mood.thoughts == null ? null : c.needs.mood.thoughts.memories;
                if (mem == null) continue;
                foreach (ThoughtDef td in defs)
                {
                    int before = mem.Memories.Count;
                    mem.RemoveMemoriesOfDef(td);
                    count += Math.Max(0, before - mem.Memories.Count);
                }
            }
            return count;
        }

        private static bool MatchesPawnQuery(Pawn p, string query)
        {
            if (p == null) return false;
            return string.Equals(p.ThingID, query, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p.GetUniqueLoadID(), query, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(p.LabelShort, query, StringComparison.OrdinalIgnoreCase) ||
                   (p.Name != null && string.Equals(p.Name.ToStringFull, query, StringComparison.OrdinalIgnoreCase));
        }

        private static IntVec3 ResolveSpawnSpot(Map map, int? x, int? z, IntVec3? fallback)
        {
            IntVec3 root;
            if (x.HasValue && z.HasValue)
            {
                root = new IntVec3(x.Value, 0, z.Value);
                if (!root.InBounds(map))
                {
                    throw new CommandException(400, "Spawn coordinates (" + x.Value + "," + z.Value + ") are outside the map.");
                }
            }
            else if (fallback.HasValue && fallback.Value.InBounds(map))
            {
                root = fallback.Value;
            }
            else
            {
                Pawn first = map.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                root = first != null ? first.Position : map.Center;
            }
            if (root.Standable(map)) return root;
            IntVec3 found;
            if (CellFinder.TryFindRandomCellNear(root, map, 8, c => c.InBounds(map) && c.Standable(map) && !c.Fogged(map), out found))
            {
                return found;
            }
            return root;
        }

        private static Faction ResolveSpawnFaction(string name)
        {
            if (string.IsNullOrWhiteSpace(name) || string.Equals(name.Trim(), "player", StringComparison.OrdinalIgnoreCase))
            {
                return Faction.OfPlayer;
            }
            string q = name.Trim();
            if (string.Equals(q, "none", StringComparison.OrdinalIgnoreCase) || string.Equals(q, "wild", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
            if (Find.FactionManager != null)
            {
                Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(cand =>
                    string.Equals(cand.Name, q, StringComparison.OrdinalIgnoreCase) ||
                    (cand.def != null && string.Equals(cand.def.defName, q, StringComparison.OrdinalIgnoreCase)));
                if (f != null) return f;
            }
            throw new CommandException(404, "Faction not found: " + name + " (use 'player', 'none', or an existing faction name/defName).");
        }

        [DataContract]
        private sealed class TraitSpecBody
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "degree")] public int? Degree { get; set; }
        }

        [DataContract]
        private sealed class SkillSpecBody
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "level")] public int? Level { get; set; }
            [DataMember(Name = "passion")] public string Passion { get; set; }
        }

        [DataContract]
        private sealed class RelationSpecBody
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "otherPawnId")] public string OtherPawnId { get; set; }
        }

        [DataContract]
        private sealed class NeedSpecBody
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "level")] public float? Level { get; set; }
        }

        [DataContract]
        private sealed class EditPawnBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "firstName")] public string FirstName { get; set; }
            [DataMember(Name = "nickName")] public string NickName { get; set; }
            [DataMember(Name = "lastName")] public string LastName { get; set; }
            [DataMember(Name = "singleName")] public string SingleName { get; set; }
            [DataMember(Name = "ageYears")] public double? AgeYears { get; set; }
            [DataMember(Name = "addTraits")] public TraitSpecBody[] AddTraits { get; set; }
            [DataMember(Name = "removeTraits")] public string[] RemoveTraits { get; set; }
            [DataMember(Name = "skills")] public SkillSpecBody[] Skills { get; set; }
            [DataMember(Name = "addRelations")] public RelationSpecBody[] AddRelations { get; set; }
            [DataMember(Name = "removeRelations")] public RelationSpecBody[] RemoveRelations { get; set; }
            [DataMember(Name = "needs")] public NeedSpecBody[] Needs { get; set; }
            [DataMember(Name = "removeMemories")] public string[] RemoveMemories { get; set; }
            [DataMember(Name = "healAll")] public bool? HealAll { get; set; }
            [DataMember(Name = "clearMentalState")] public bool? ClearMentalState { get; set; }
        }

        [DataContract]
        private sealed class ResurrectPawnBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "pawnId")] public string PawnId { get; set; }
            [DataMember(Name = "x")] public int? X { get; set; }
            [DataMember(Name = "z")] public int? Z { get; set; }
            [DataMember(Name = "healAll")] public bool? HealAll { get; set; }
            [DataMember(Name = "clearDeathMemories")] public bool? ClearDeathMemories { get; set; }
        }

        [DataContract]
        private sealed class SpawnPawnBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "pawnKindDefName")] public string PawnKindDefName { get; set; }
            [DataMember(Name = "x")] public int? X { get; set; }
            [DataMember(Name = "z")] public int? Z { get; set; }
            [DataMember(Name = "faction")] public string Faction { get; set; }
            [DataMember(Name = "name")] public string Name { get; set; }
            [DataMember(Name = "gender")] public string Gender { get; set; }
            [DataMember(Name = "ageYears")] public float? AgeYears { get; set; }
            [DataMember(Name = "bondToPawnId")] public string BondToPawnId { get; set; }
        }
    }
}
