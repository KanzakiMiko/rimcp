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
    // Direct prisoner & slave interaction mode, non-exclusive toggles (e.g. HemogenFarm),
    // food policy toggle, conversion ideoligion, and release controls.
    internal static class PrisonerCommandService
    {
        public static BridgeResponse SetPrisonerMode(BridgeRequest request, RouteMatch route)
        {
            SetPrisonerModeBody body = CommandUtil.ReadBody<SetPrisonerModeBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);

            string pawnId = route["pawnId"];
            Pawn pawn = CommandUtil.ResolveSpawnedPawn(context, pawnId);
            if (pawn.guest == null || (!pawn.IsPrisonerOfColony && !pawn.IsSlaveOfColony))
            {
                throw new CommandException(409, "Pawn must be a colony prisoner or slave.");
            }
            if (body.Release != true &&
                string.IsNullOrWhiteSpace(body.InteractionMode) &&
                string.IsNullOrWhiteSpace(body.ExclusiveInteractionMode) &&
                string.IsNullOrWhiteSpace(body.SlaveInteractionMode) &&
                (body.NonExclusiveInteractions == null || body.NonExclusiveInteractions.Length == 0) &&
                string.IsNullOrWhiteSpace(body.ConversionIdeoId) &&
                !body.GetsFood.HasValue)
            {
                throw new CommandException(400, "Provide at least one setting to change (interactionMode, exclusiveInteractionMode, nonExclusiveInteractions, slaveInteractionMode, getsFood, conversionIdeoId, or release).");
            }
            if (body.Release == true && (!string.IsNullOrWhiteSpace(body.ExclusiveInteractionMode) || !string.IsNullOrWhiteSpace(body.InteractionMode)))
            {
                throw new CommandException(400, "Do not combine release=true with another interactionMode/exclusiveInteractionMode.");
            }

            AgentLog.About("Change prisoner/slave mode for " + AgentLog.Name(pawn), pawn);

            bool changed = false;
            List<string> changes = new List<string>();

            // 1. Release shortcut
            if (body.Release == true)
            {
                if (pawn.IsPrisonerOfColony)
                {
                    if (pawn.guest.ExclusiveInteractionMode != PrisonerInteractionModeDefOf.Release)
                    {
                        pawn.guest.SetExclusiveInteraction(PrisonerInteractionModeDefOf.Release);
                        changed = true;
                        changes.Add("exclusive=Release");
                    }
                }
                else if (pawn.IsSlaveOfColony)
                {
                    SlaveInteractionModeDef emancipate = DefDatabase<SlaveInteractionModeDef>.GetNamedSilentFail("Emancipate");
                    if (emancipate != null && pawn.guest.slaveInteractionMode != emancipate)
                    {
                        pawn.guest.slaveInteractionMode = emancipate;
                        changed = true;
                        changes.Add("slaveMode=Emancipate");
                    }
                }
            }

            // 2. Exclusive prisoner interaction mode (or alias interactionMode)
            string requestedMode = !string.IsNullOrWhiteSpace(body.ExclusiveInteractionMode)
                ? body.ExclusiveInteractionMode.Trim()
                : (!string.IsNullOrWhiteSpace(body.InteractionMode) ? body.InteractionMode.Trim() : null);

            if (requestedMode != null)
            {
                if (pawn.IsSlaveOfColony && !pawn.IsPrisonerOfColony)
                {
                    SlaveInteractionModeDef slaveDef = ResolveSlaveMode(requestedMode);
                    if (pawn.guest.slaveInteractionMode != slaveDef)
                    {
                        pawn.guest.slaveInteractionMode = slaveDef;
                        changed = true;
                        changes.Add("slaveMode=" + slaveDef.defName);
                    }
                }
                else
                {
                    PrisonerInteractionModeDef modeDef = ResolvePrisonerMode(requestedMode);
                    if (modeDef.isNonExclusiveInteraction)
                    {
                        ValidateModeAvailability(pawn, modeDef);
                        if (!pawn.guest.IsInteractionEnabled(modeDef))
                        {
                            pawn.guest.ToggleNonExclusiveInteraction(modeDef, true);
                            changed = true;
                            changes.Add("+" + modeDef.defName);
                        }
                    }
                    else
                    {
                        ValidateModeAvailability(pawn, modeDef);
                        if (pawn.guest.ExclusiveInteractionMode != modeDef)
                        {
                            pawn.guest.SetExclusiveInteraction(modeDef);
                            changed = true;
                            changes.Add("exclusive=" + modeDef.defName);
                        }
                        if (modeDef == PrisonerInteractionModeDefOf.Convert && pawn.guest.ideoForConversion == null)
                        {
                            Ideo primary = Faction.OfPlayer == null || Faction.OfPlayer.ideos == null ? null : Faction.OfPlayer.ideos.PrimaryIdeo;
                            if (primary != null)
                            {
                                pawn.guest.ideoForConversion = primary;
                                changed = true;
                            }
                        }
                    }
                }
            }

            // 3. Explicit slave interaction mode
            if (!string.IsNullOrWhiteSpace(body.SlaveInteractionMode))
            {
                if (!pawn.IsSlaveOfColony)
                {
                    throw new CommandException(409, "Field 'slaveInteractionMode' applies only to colony slaves.");
                }
                SlaveInteractionModeDef slaveDef = ResolveSlaveMode(body.SlaveInteractionMode.Trim());
                if (pawn.guest.slaveInteractionMode != slaveDef)
                {
                    pawn.guest.slaveInteractionMode = slaveDef;
                    changed = true;
                    changes.Add("slaveMode=" + slaveDef.defName);
                }
            }

            // 4. Non-exclusive prisoner interactions (e.g., HemogenFarm, Bloodfeed)
            if (body.NonExclusiveInteractions != null && body.NonExclusiveInteractions.Length > 0)
            {
                if (!pawn.IsPrisonerOfColony)
                {
                    throw new CommandException(409, "Non-exclusive prisoner interactions apply only to prisoners.");
                }
                foreach (NonExclusiveToggleBody item in body.NonExclusiveInteractions)
                {
                    if (item == null || string.IsNullOrWhiteSpace(item.DefName) || !item.Enabled.HasValue) continue;
                    PrisonerInteractionModeDef def = ResolvePrisonerMode(item.DefName.Trim());
                    if (!def.isNonExclusiveInteraction)
                    {
                        throw new CommandException(400, "'" + def.defName + "' is an exclusive mode; pass it in exclusiveInteractionMode instead.");
                    }
                    if (item.Enabled.Value)
                    {
                        ValidateModeAvailability(pawn, def);
                    }
                    bool cur = pawn.guest.IsInteractionEnabled(def);
                    if (cur != item.Enabled.Value)
                    {
                        pawn.guest.ToggleNonExclusiveInteraction(def, item.Enabled.Value);
                        changed = true;
                        changes.Add((item.Enabled.Value ? "+" : "-") + def.defName);
                    }
                }
            }

            // 5. Conversion ideoligion target
            if (!string.IsNullOrWhiteSpace(body.ConversionIdeoId))
            {
                if (!ModsConfig.IdeologyActive || Find.IdeoManager == null)
                {
                    throw new CommandException(409, "Ideology is not active.");
                }
                string id = body.ConversionIdeoId.Trim();
                Ideo ideo = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i =>
                    string.Equals(i.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.id.ToString(), id, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(i.name, id, StringComparison.OrdinalIgnoreCase));
                if (ideo == null)
                {
                    throw new CommandException(404, "Ideoligion not found: " + body.ConversionIdeoId);
                }
                if (pawn.guest.ideoForConversion != ideo)
                {
                    pawn.guest.ideoForConversion = ideo;
                    changed = true;
                    changes.Add("conversionIdeo=" + ideo.name);
                }
            }

            // 6. Gets food toggle (in RimWorld 1.5+, controlled via FoodPolicy Nothing vs default)
            if (body.GetsFood.HasValue)
            {
                if (pawn.foodRestriction == null || Current.Game == null || Current.Game.foodRestrictionDatabase == null)
                {
                    throw new CommandException(409, "Pawn has no configurable food policy tracker.");
                }
                List<FoodPolicy> all = Current.Game.foodRestrictionDatabase.AllFoodRestrictions;
                if (!body.GetsFood.Value)
                {
                    FoodPolicy nothing = all.FirstOrDefault(f => f.filter != null && f.filter.AllowedDefCount == 0)
                        ?? all.FirstOrDefault(f => string.Equals(f.label, "Nothing", StringComparison.OrdinalIgnoreCase));
                    if (nothing == null)
                    {
                        nothing = Current.Game.foodRestrictionDatabase.MakeNewFoodRestriction();
                        nothing.label = "Nothing";
                        nothing.filter.SetDisallowAll();
                    }
                    if (pawn.foodRestriction.CurrentFoodPolicy != nothing)
                    {
                        pawn.foodRestriction.CurrentFoodPolicy = nothing;
                        changed = true;
                        changes.Add("getsFood=false");
                    }
                }
                else
                {
                    FoodPolicy cur = pawn.foodRestriction.CurrentFoodPolicy;
                    if (cur == null || (cur.filter != null && cur.filter.AllowedDefCount == 0))
                    {
                        FoodPolicy fallback = Current.Game.foodRestrictionDatabase.DefaultFoodRestriction();
                        if (fallback == null || (fallback.filter != null && fallback.filter.AllowedDefCount == 0))
                        {
                            fallback = all.FirstOrDefault(f => f.filter != null && f.filter.AllowedDefCount > 0);
                        }
                        if (fallback != null && pawn.foodRestriction.CurrentFoodPolicy != fallback)
                        {
                            pawn.foodRestriction.CurrentFoodPolicy = fallback;
                            changed = true;
                            changes.Add("getsFood=true(" + fallback.label + ")");
                        }
                    }
                }
            }

            if (changed)
            {
                AgentLog.Done("Updated prisoner/slave mode for " + AgentLog.Name(pawn) + ": " + string.Join(", ", changes.ToArray()), pawn);
            }
            else
            {
                AgentLog.NoChange("Prisoner/slave settings for " + AgentLog.Name(pawn) + " were already as requested", pawn);
            }

            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("pawn", CommandUtil.PawnSummary(pawn)),
                Dto.Field("guest", PawnReadService.SerializeGuestInfo(pawn)),
                Dto.Field("changes", changes.ToArray())));
        }

        private static PrisonerInteractionModeDef ResolvePrisonerMode(string name)
        {
            PrisonerInteractionModeDef def = DefDatabase<PrisonerInteractionModeDef>.GetNamedSilentFail(name);
            if (def != null) return def;

            // Friendly aliases matching RimWorld UI terminology
            string norm = name.Replace("_", "").Replace(" ", "").ToLowerInvariant();
            if (norm == "recruit" || norm == "attemptrecruit")
                def = PrisonerInteractionModeDefOf.AttemptRecruit;
            else if (norm == "convert")
                def = PrisonerInteractionModeDefOf.Convert;
            else if (norm == "reduceresistance")
                def = PrisonerInteractionModeDefOf.ReduceResistance;
            else if (norm == "reducewill")
                def = DefDatabase<PrisonerInteractionModeDef>.GetNamedSilentFail("ReduceWill");
            else if (norm == "enslave")
                def = DefDatabase<PrisonerInteractionModeDef>.GetNamedSilentFail("Enslave");
            else if (norm == "release")
                def = PrisonerInteractionModeDefOf.Release;
            else if (norm == "execute" || norm == "execution")
                def = PrisonerInteractionModeDefOf.Execution;
            else if (norm == "nointeraction" || norm == "none" || norm == "maintainonly")
                def = PrisonerInteractionModeDefOf.MaintainOnly;
            else if (norm == "hemogenfarm")
                def = DefDatabase<PrisonerInteractionModeDef>.GetNamedSilentFail("HemogenFarm");
            else if (norm == "bloodfeed")
                def = DefDatabase<PrisonerInteractionModeDef>.GetNamedSilentFail("Bloodfeed");

            if (def == null)
            {
                def = DefDatabase<PrisonerInteractionModeDef>.AllDefsListForReading.FirstOrDefault(d =>
                    string.Equals(d.defName, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.label, name, StringComparison.OrdinalIgnoreCase));
            }
            if (def == null)
            {
                string[] valid = DefDatabase<PrisonerInteractionModeDef>.AllDefsListForReading.Select(d => d.defName).ToArray();
                throw new CommandException(404, "Unknown prisoner interaction mode '" + name + "'. Valid defs: " + string.Join(", ", valid));
            }
            return def;
        }

        private static SlaveInteractionModeDef ResolveSlaveMode(string name)
        {
            SlaveInteractionModeDef def = DefDatabase<SlaveInteractionModeDef>.GetNamedSilentFail(name)
                ?? DefDatabase<SlaveInteractionModeDef>.AllDefsListForReading.FirstOrDefault(d =>
                    string.Equals(d.defName, name, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(d.label, name, StringComparison.OrdinalIgnoreCase));
            if (def == null)
            {
                string[] valid = DefDatabase<SlaveInteractionModeDef>.AllDefsListForReading.Select(d => d.defName).ToArray();
                throw new CommandException(404, "Unknown slave interaction mode '" + name + "'. Valid defs: " + string.Join(", ", valid));
            }
            return def;
        }

        private static void ValidateModeAvailability(Pawn pawn, PrisonerInteractionModeDef mode)
        {
            if (!mode.allowOnWildMan && WildManUtility.IsWildMan(pawn))
                throw new CommandException(409, "Mode '" + mode.defName + "' is not available for wild people.");
            if (mode.hideIfNotRecruitable && !pawn.guest.Recruitable)
                throw new CommandException(409, "Mode '" + mode.defName + "' is not available for unwavering/non-recruitable prisoners.");
            if (mode.hideIfNoBloodfeeders && pawn.MapHeld != null &&
                (!ModsConfig.BiotechActive || !pawn.MapHeld.mapPawns.FreeColonistsAndPrisonersSpawned.Any(p => p.IsBloodfeeder())))
                throw new CommandException(409, "Mode '" + mode.defName + "' requires a bloodfeeder in the colony.");
            if (mode.hideOnHemogenicPawns && ModsConfig.BiotechActive && pawn.genes != null && pawn.genes.HasActiveGene(GeneDefOf.Hemogenic))
                throw new CommandException(409, "Mode '" + mode.defName + "' is not available for hemogenic prisoners.");
            if (!mode.allowInClassicIdeoMode && Find.IdeoManager != null && Find.IdeoManager.classicMode)
                throw new CommandException(409, "Mode '" + mode.defName + "' is not available in classic ideoligion mode.");
            if (ModsConfig.AnomalyActive)
            {
                if (mode.hideIfNotStudiableAsPrisoner)
                {
                    CompStudiable studiable = pawn.TryGetComp<CompStudiable>();
                    if (studiable == null || !studiable.EverStudiable() || !pawn.kindDef.studiableAsPrisoner || pawn.everLostEgo)
                        throw new CommandException(409, "Mode '" + mode.defName + "' requires a prisoner that can be studied.");
                }
                if (mode.hideIfGrayFleshNotAppeared && (Find.Anomaly == null || !Find.Anomaly.hasSeenGrayFlesh))
                    throw new CommandException(409, "Mode '" + mode.defName + "' is not available until gray flesh has appeared.");
            }
        }

        [DataContract]
        private sealed class NonExclusiveToggleBody
        {
            [DataMember(Name = "defName")] public string DefName { get; set; }
            [DataMember(Name = "enabled")] public bool? Enabled { get; set; }
        }

        [DataContract]
        private sealed class SetPrisonerModeBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "interactionMode")] public string InteractionMode { get; set; }
            [DataMember(Name = "exclusiveInteractionMode")] public string ExclusiveInteractionMode { get; set; }
            [DataMember(Name = "nonExclusiveInteractions")] public NonExclusiveToggleBody[] NonExclusiveInteractions { get; set; }
            [DataMember(Name = "slaveInteractionMode")] public string SlaveInteractionMode { get; set; }
            [DataMember(Name = "getsFood")] public bool? GetsFood { get; set; }
            [DataMember(Name = "conversionIdeoId")] public string ConversionIdeoId { get; set; }
            [DataMember(Name = "release")] public bool? Release { get; set; }
        }
    }
}
