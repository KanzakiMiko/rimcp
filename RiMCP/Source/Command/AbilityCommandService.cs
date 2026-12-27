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
    // Structured casting for Royalty psycasts, Ideology role powers (WorkDrive, CombatCommand,
    // Counsel), Biotech gene abilities, and mod abilities.
    internal static class AbilityCommandService
    {
        public static BridgeResponse CastAbility(BridgeRequest request, RouteMatch route)
        {
            CastAbilityBody body = CommandUtil.ReadBody<CastAbilityBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            string pawnId = route["pawnId"];
            Pawn pawn = CommandUtil.ResolvePlayerControlledPawn(context, pawnId);
            if (pawn.abilities == null)
            {
                throw new CommandException(409, "Pawn has no ability tracker.");
            }
            if (string.IsNullOrWhiteSpace(body.AbilityDefName))
            {
                throw new CommandException(400, "Missing required field 'abilityDefName'.");
            }

            string q = body.AbilityDefName.Trim();
            Ability ability = pawn.abilities.AllAbilitiesForReading.FirstOrDefault(a =>
                a != null && a.def != null &&
                (string.Equals(a.def.defName, q, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(a.def.label, q, StringComparison.OrdinalIgnoreCase)));
            if (ability == null)
            {
                string[] known = pawn.abilities.AllAbilitiesForReading
                    .Where(a => a != null && a.def != null)
                    .Select(a => a.def.defName)
                    .ToArray();
                throw new CommandException(404, "Pawn " + pawn.LabelShort + " does not have ability '" + body.AbilityDefName + "'. Available: " + (known.Length > 0 ? string.Join(", ", known) : "none"));
            }

            AgentLog.About("Cast " + ReadUtil.DefLabel(ability.def) + " with " + AgentLog.Name(pawn), pawn);

            string disabledReason;
            if (ability.GizmoDisabled(out disabledReason))
            {
                throw new CommandException(409, "Ability '" + ability.def.defName + "' cannot be cast right now: " + (string.IsNullOrWhiteSpace(disabledReason) ? "disabled." : disabledReason.StripTags()));
            }
            AcceptanceReport canCast = ability.CanCast;
            if (!canCast.Accepted)
            {
                throw new CommandException(409, "Ability '" + ability.def.defName + "' cannot be cast right now: " + (string.IsNullOrWhiteSpace(canCast.Reason) ? "unavailable." : canCast.Reason.StripTags()));
            }
            if (ability.def.targetWorldCell)
            {
                throw new CommandException(409, "World-map targeted ability '" + ability.def.defName + "' is not supported by cast_ability.");
            }

            LocalTargetInfo target = LocalTargetInfo.Invalid;
            if (!ability.def.targetRequired)
            {
                target = new LocalTargetInfo(pawn);
            }
            else if (!string.IsNullOrWhiteSpace(body.TargetId))
            {
                string tid = body.TargetId.Trim();
                Thing targetThing = (Thing)PawnReadService.FindPawn(map, tid)
                    ?? (Thing)BuildingReadService.FindBuilding(map, tid)
                    ?? map.listerThings.AllThings.FirstOrDefault(t => t != null && t.Spawned && !t.Position.Fogged(map) && (t.ThingID == tid || t.GetUniqueLoadID() == tid));
                if (targetThing == null)
                {
                    throw new CommandException(404, "Ability target not found on map: " + body.TargetId);
                }
                target = new LocalTargetInfo(targetThing);
            }
            else if (body.X.HasValue && body.Z.HasValue)
            {
                IntVec3 cell = new IntVec3(body.X.Value, 0, body.Z.Value);
                if (!cell.InBounds(map))
                {
                    throw new CommandException(400, "Target cell (" + cell.x + "," + cell.z + ") is outside the map.");
                }
                target = new LocalTargetInfo(cell);
            }
            else
            {
                throw new CommandException(400, "Ability '" + ability.def.defName + "' requires a target: provide targetId or x and z.");
            }

            LocalTargetInfo dest = LocalTargetInfo.Invalid;
            if (body.DestinationX.HasValue && body.DestinationZ.HasValue)
            {
                IntVec3 dcell = new IntVec3(body.DestinationX.Value, 0, body.DestinationZ.Value);
                if (!dcell.InBounds(map))
                {
                    throw new CommandException(400, "Destination cell (" + dcell.x + "," + dcell.z + ") is outside the map.");
                }
                dest = new LocalTargetInfo(dcell);
            }

            if (ability.def.targetRequired && !ability.CanApplyOn(target))
            {
                throw new CommandException(409, "Ability '" + ability.def.defName + "' cannot be applied to the chosen target.");
            }

            ability.QueueCastingJob(target, dest);
            AgentLog.Done("Queued ability '" + ReadUtil.DefLabel(ability.def) + "' for " + AgentLog.Name(pawn), pawn);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("pawn", CommandUtil.PawnSummary(pawn)),
                Dto.Field("ability", Dto.Obj(
                    Dto.Field("defName", ability.def.defName),
                    Dto.Field("label", ReadUtil.DefLabel(ability.def)))),
                Dto.Field("target", target.HasThing
                    ? (object)SummaryDto.ThingWithPosition(target.Thing)
                    : (target.Cell.IsValid ? (object)ReadUtil.Cell(target.Cell) : null)),
                Dto.Field("destination", dest.IsValid && dest.Cell.IsValid ? ReadUtil.Cell(dest.Cell) : null)));
        }

        [DataContract]
        private sealed class CastAbilityBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "abilityDefName")] public string AbilityDefName { get; set; }
            [DataMember(Name = "targetId")] public string TargetId { get; set; }
            [DataMember(Name = "x")] public int? X { get; set; }
            [DataMember(Name = "z")] public int? Z { get; set; }
            [DataMember(Name = "destinationX")] public int? DestinationX { get; set; }
            [DataMember(Name = "destinationZ")] public int? DestinationZ { get; set; }
        }
    }
}
