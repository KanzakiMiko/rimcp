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
        }
    }
}
