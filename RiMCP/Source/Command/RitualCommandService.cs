using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using RimWorld;
using RiMCP.Bridge;
using RiMCP.Read;
using Verse;

namespace RiMCP.Command
{
    // Inspect and drive Ideology/Royalty rituals and Dialog_BeginRitual (role changes,
    // celebrations, bestowing ceremonies, etc.).
    internal static class RitualCommandService
    {
        private const BindingFlags PrivInst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static readonly FieldInfo DlgAssignments = typeof(Dialog_BeginRitual).GetField("assignments", PrivInst);
        private static readonly FieldInfo DlgRitual = typeof(Dialog_BeginRitual).GetField("ritual", PrivInst);
        private static readonly FieldInfo DlgTarget = typeof(Dialog_BeginRitual).GetField("target", PrivInst);
        private static readonly FieldInfo DlgLabel = typeof(Dialog_BeginRitual).GetField("ritualLabel", PrivInst);
        private static readonly MethodInfo DlgBlocking = typeof(Dialog_BeginRitual).GetMethod("BlockingIssues", PrivInst);
        private static readonly MethodInfo DlgStart = typeof(Dialog_BeginRitual).GetMethod("Start", PrivInst);

        private static readonly FieldInfo AssignAllRoles = typeof(RitualRoleAssignments).GetField("allRoles", PrivInst);
        private static readonly FieldInfo AssignRoleMap = typeof(RitualRoleAssignments).GetField("assignedRoles", PrivInst);
        private static readonly FieldInfo AssignSpectators = typeof(RitualRoleAssignments).GetField("spectators", PrivInst);
        private static readonly FieldInfo AssignRoleChange = typeof(RitualRoleAssignments).GetField("roleChangeSelection", PrivInst);

        public static BridgeResponse ListRituals(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            Map map = context.Map;
            List<object> rituals = new List<object>();

            if (ModsConfig.IdeologyActive && Faction.OfPlayer != null && Faction.OfPlayer.ideos != null)
            {
                Ideo primary = Faction.OfPlayer.ideos.PrimaryIdeo;
                if (primary != null && primary.PreceptsListForReading != null)
                {
                    List<Building> buildings = map == null || map.listerBuildings == null
                        ? new List<Building>()
                        : map.listerBuildings.allBuildingsColonist;

                    foreach (Precept p in primary.PreceptsListForReading)
                    {
                        Precept_Ritual r = p as Precept_Ritual;
                        if (r == null) continue;

                        List<object> validTargets = new List<object>();
                        foreach (Building b in buildings)
                        {
                            if (b == null || !b.Spawned) continue;
                            try
                            {
                                if (r.ShouldShowGizmo(new TargetInfo(b)))
                                {
                                    validTargets.Add(Dto.Obj(
                                        Dto.Field("id", b.ThingID),
                                        Dto.Field("defName", b.def.defName),
                                        Dto.Field("label", b.LabelShort),
                                        Dto.Field("position", Dto.Obj(Dto.Field("x", b.Position.x), Dto.Field("z", b.Position.z)))));
                                    if (validTargets.Count >= 8) break;
                                }
                            }
                            catch { }
                        }

                        rituals.Add(Dto.Obj(
                            Dto.Field("id", r.GetUniqueLoadID()),
                            Dto.Field("defName", r.def == null ? null : r.def.defName),
                            Dto.Field("label", r.Label.ToString()),
                            Dto.Field("isAnytime", r.isAnytime),
                            Dto.Field("repeatPenaltyActive", r.RepeatPenaltyActive),
                            Dto.Field("activeObligations", r.activeObligations == null ? 0 : r.activeObligations.Count),
                            Dto.Field("validTargets", validTargets.ToArray())));
                    }
                }
            }

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("activeDialog", ActiveSummary()),
                Dto.Field("rituals", rituals.ToArray())));
        }

        public static BridgeResponse StartRitual(BridgeRequest request, RouteMatch route)
        {
            StartRitualBody body = CommandUtil.ReadBody<StartRitualBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            Map map = context.Map;

            Dialog_BeginRitual dialog = Find.WindowStack == null ? null : Find.WindowStack.WindowOfType<Dialog_BeginRitual>();

            if (body.Cancel == true)
            {
                if (dialog == null)
                {
                    return CommandEnvelope.Ok(context, false, Dto.Obj(Dto.Field("closed", false)));
                }
                dialog.Close(true);
                return CommandEnvelope.Ok(context, true, Dto.Obj(Dto.Field("closed", true)));
            }

            bool opened = false;
            if (dialog == null)
            {
                if (string.IsNullOrWhiteSpace(body.RitualId) || string.IsNullOrWhiteSpace(body.TargetId))
                {
                    throw new CommandException(400, "No Dialog_BeginRitual is open; provide both 'ritualId' (from list_rituals) and 'targetId' (building or pawn ThingID) to open one.");
                }
                dialog = OpenRitualDialog(map, body.RitualId.Trim(), body.TargetId.Trim());
                opened = true;
            }

            bool changed = opened;
            RitualRoleAssignments assignments = DlgAssignments == null ? null : DlgAssignments.GetValue(dialog) as RitualRoleAssignments;
            List<object> warnings = new List<object>();

            // Optional: select which Ideology role to assign (role change ceremony).
            if (!string.IsNullOrWhiteSpace(body.RoleToChangeToId))
            {
                Precept_Role rolePrecept = FindIdeoRole(body.RoleToChangeToId.Trim());
                if (rolePrecept == null)
                {
                    throw new CommandException(404, "Ideoligion role not found: " + body.RoleToChangeToId);
                }
                dialog.SetRoleToChangeTo(rolePrecept);
                changed = true;
            }

            // Optional: assign pawns to ritual roles.
            if (body.RoleAssignments != null && assignments != null)
            {
                List<RitualRole> roles = AssignAllRoles == null ? null : AssignAllRoles.GetValue(assignments) as List<RitualRole>;
                foreach (RitualRoleAssignBody ra in body.RoleAssignments)
                {
                    if (ra == null || string.IsNullOrWhiteSpace(ra.RoleId) || string.IsNullOrWhiteSpace(ra.PawnId)) continue;
                    Pawn pawn = PawnReadService.FindPawn(map, ra.PawnId);
                    if (pawn == null)
                    {
                        warnings.Add("Pawn not found: " + ra.PawnId);
                        continue;
                    }
                    RitualRole role = roles == null ? null : roles.FirstOrDefault(r =>
                        string.Equals(r.id, ra.RoleId.Trim(), StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(r.Label, ra.RoleId.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (role == null)
                    {
                        warnings.Add("Ritual role not found: " + ra.RoleId);
                        continue;
                    }
                    if (assignments.TryAssign(pawn, role, out var reason))
                    {
                        changed = true;
                    }
                    else
                    {
                        warnings.Add("Could not assign " + pawn.LabelShort + " to " + role.id + ": " + reason);
                    }
                }
            }

            // Optional: add spectators.
            if (body.SpectatorIds != null && assignments != null)
            {
                foreach (string pid in body.SpectatorIds)
                {
                    if (string.IsNullOrWhiteSpace(pid)) continue;
                    Pawn pawn = PawnReadService.FindPawn(map, pid);
                    if (pawn == null)
                    {
                        warnings.Add("Spectator pawn not found: " + pid);
                        continue;
                    }
                    if (assignments.TryAssignSpectate(pawn))
                    {
                        changed = true;
                    }
                }
            }

            bool started = false;
            bool awaitingConfirmation = false;
            string[] blocking = GetBlockingIssues(dialog);
            if (body.Execute == true)
            {
                if (blocking.Length > 0)
                {
                    return CommandEnvelope.Ok(context, changed, Dto.Obj(
                        Dto.Field("opened", opened),
                        Dto.Field("started", false),
                        Dto.Field("awaitingConfirmation", false),
                        Dto.Field("blockingIssues", blocking),
                        Dto.Field("warnings", warnings.Count == 0 ? null : warnings.ToArray()),
                        Dto.Field("activeDialog", ActiveSummary())));
                }
                if (DlgStart == null)
                {
                    throw new CommandException(500, "Could not locate Dialog_BeginRitual.Start().");
                }
                DlgStart.Invoke(dialog, null);
                Dialog_BeginRitual stillOpen = Find.WindowStack == null ? null : Find.WindowStack.WindowOfType<Dialog_BeginRitual>();
                if (stillOpen == null)
                {
                    started = true;
                }
                else
                {
                    awaitingConfirmation = true;
                }
                changed = true;
            }

            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("opened", opened),
                Dto.Field("started", started),
                Dto.Field("awaitingConfirmation", awaitingConfirmation ? (object)true : null),
                Dto.Field("blockingIssues", blocking.Length == 0 ? null : blocking),
                Dto.Field("warnings", warnings.Count == 0 ? null : warnings.ToArray()),
                Dto.Field("activeDialog", ActiveSummary())));
        }

        public static object ActiveSummary()
        {
            if (Find.WindowStack == null) return null;
            Dialog_BeginRitual dialog = Find.WindowStack.WindowOfType<Dialog_BeginRitual>();
            if (dialog == null) return null;

            Precept_Ritual ritual = DlgRitual == null ? null : DlgRitual.GetValue(dialog) as Precept_Ritual;
            RitualRoleAssignments assignments = DlgAssignments == null ? null : DlgAssignments.GetValue(dialog) as RitualRoleAssignments;
            string label = DlgLabel == null ? null : DlgLabel.GetValue(dialog) as string;

            List<object> roleList = new List<object>();
            List<object> spectatorList = new List<object>();
            object roleChangeObj = null;

            if (assignments != null)
            {
                List<RitualRole> roles = AssignAllRoles == null ? null : AssignAllRoles.GetValue(assignments) as List<RitualRole>;
                Dictionary<string, List<Pawn>> assignedMap = AssignRoleMap == null ? null : AssignRoleMap.GetValue(assignments) as Dictionary<string, List<Pawn>>;
                List<Pawn> spectators = AssignSpectators == null ? null : AssignSpectators.GetValue(assignments) as List<Pawn>;
                Precept_Role roleChange = AssignRoleChange == null ? null : AssignRoleChange.GetValue(assignments) as Precept_Role;

                if (roles != null)
                {
                    foreach (RitualRole r in roles)
                    {
                        List<Pawn> pawns = null;
                        if (assignedMap != null) assignedMap.TryGetValue(r.id, out pawns);
                        roleList.Add(Dto.Obj(
                            Dto.Field("id", r.id),
                            Dto.Field("label", r.Label.ToString()),
                            Dto.Field("required", r.required),
                            Dto.Field("maxCount", r.maxCount),
                            Dto.Field("assigned", pawns == null ? new object[0] : pawns.Select(p => Dto.Obj(Dto.Field("id", p.ThingID), Dto.Field("label", p.LabelShort))).ToArray())));
                    }
                }
                if (spectators != null)
                {
                    spectatorList.AddRange(spectators.Select(p => Dto.Obj(Dto.Field("id", p.ThingID), Dto.Field("label", p.LabelShort))));
                }
                if (roleChange != null)
                {
                    roleChangeObj = Dto.Obj(
                        Dto.Field("id", roleChange.GetUniqueLoadID()),
                        Dto.Field("defName", roleChange.def == null ? null : roleChange.def.defName),
                        Dto.Field("label", roleChange.Label.ToString()));
                }
            }

            return Dto.Obj(
                Dto.Field("active", true),
                Dto.Field("label", label ?? (ritual == null ? null : ritual.Label.ToString())),
                Dto.Field("ritualId", ritual == null ? null : ritual.GetUniqueLoadID()),
                Dto.Field("ritualDefName", ritual == null || ritual.def == null ? null : ritual.def.defName),
                Dto.Field("roleChangeSelection", roleChangeObj),
                Dto.Field("roles", roleList.ToArray()),
                Dto.Field("spectators", spectatorList.ToArray()),
                Dto.Field("blockingIssues", GetBlockingIssues(dialog)));
        }

        private static Dialog_BeginRitual OpenRitualDialog(Map map, string ritualId, string targetId)
        {
            if (!ModsConfig.IdeologyActive || Faction.OfPlayer == null || Faction.OfPlayer.ideos == null)
            {
                throw new CommandException(409, "Ideology expansion is not active.");
            }
            Ideo primary = Faction.OfPlayer.ideos.PrimaryIdeo;
            Precept_Ritual ritual = primary == null ? null : primary.PreceptsListForReading
                .OfType<Precept_Ritual>()
                .FirstOrDefault(r =>
                    string.Equals(r.GetUniqueLoadID(), ritualId, StringComparison.OrdinalIgnoreCase) ||
                    (r.def != null && string.Equals(r.def.defName, ritualId, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(r.Label, ritualId, StringComparison.OrdinalIgnoreCase));
            if (ritual == null)
            {
                throw new CommandException(404, "Ritual not found in player ideoligion: " + ritualId);
            }

            Thing target = (Thing)BuildingReadService.FindBuilding(map, targetId) ?? PawnReadService.FindPawn(map, targetId);
            if (target == null)
            {
                throw new CommandException(404, "Ritual target not found: " + targetId);
            }

            TargetInfo ti = new TargetInfo(target);
            Command_Ritual cmd = ritual.GetGizmoFor(ti).OfType<Command_Ritual>().FirstOrDefault();
            if (cmd == null)
            {
                throw new CommandException(409, "Ritual '" + ritual.Label + "' cannot be started at " + target.LabelShort + ".");
            }
            if (cmd.Disabled)
            {
                throw new CommandException(409, "Ritual '" + ritual.Label + "' is disabled: " + (cmd.disabledReason ?? "unavailable").StripTags());
            }
            cmd.ProcessInput(null);
            Dialog_BeginRitual opened = Find.WindowStack.WindowOfType<Dialog_BeginRitual>();
            if (opened == null)
            {
                throw new CommandException(409, "Ritual gizmo ran but did not open Dialog_BeginRitual.");
            }
            return opened;
        }

        private static Precept_Role FindIdeoRole(string roleId)
        {
            if (Faction.OfPlayer == null || Faction.OfPlayer.ideos == null) return null;
            Ideo primary = Faction.OfPlayer.ideos.PrimaryIdeo;
            if (primary == null) return null;
            return primary.PreceptsListForReading
                .OfType<Precept_Role>()
                .FirstOrDefault(r =>
                    string.Equals(r.GetUniqueLoadID(), roleId, StringComparison.OrdinalIgnoreCase) ||
                    (r.def != null && string.Equals(r.def.defName, roleId, StringComparison.OrdinalIgnoreCase)) ||
                    string.Equals(r.Label, roleId, StringComparison.OrdinalIgnoreCase));
        }

        private static string[] GetBlockingIssues(Dialog_BeginRitual dialog)
        {
            if (dialog == null || DlgBlocking == null) return new string[0];
            try
            {
                IEnumerable<string> issues = DlgBlocking.Invoke(dialog, null) as IEnumerable<string>;
                return issues == null ? new string[0] : issues.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s.StripTags()).ToArray();
            }
            catch
            {
                return new string[0];
            }
        }

        [DataContract]
        private sealed class RitualRoleAssignBody
        {
            [DataMember(Name = "roleId")] public string RoleId { get; set; }
            [DataMember(Name = "pawnId")] public string PawnId { get; set; }
        }

        [DataContract]
        private sealed class StartRitualBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "ritualId")] public string RitualId { get; set; }
            [DataMember(Name = "targetId")] public string TargetId { get; set; }
            [DataMember(Name = "roleToChangeToId")] public string RoleToChangeToId { get; set; }
            [DataMember(Name = "roleAssignments")] public RitualRoleAssignBody[] RoleAssignments { get; set; }
            [DataMember(Name = "spectatorIds")] public string[] SpectatorIds { get; set; }
            [DataMember(Name = "execute")] public bool? Execute { get; set; }
            [DataMember(Name = "cancel")] public bool? Cancel { get; set; }
        }
    }
}
