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
    // Pawn medical bills (surgeries, prosthetics, hemogen extraction, drug administration,
    // euthanasia) plus 1-call medical care & self-tend configuration.
    internal static class MedicalCommandService
    {
        public static BridgeResponse ListMedicalBills(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.FromMap(request);
            string pawnId = route["pawnId"];
            Pawn pawn = PawnReadService.FindPawn(context.Map, pawnId);
            if (pawn == null)
            {
                return BridgeResponse.Error(404, "Pawn not found.");
            }

            List<object> activeBills = new List<object>();
            if (pawn.BillStack != null)
            {
                foreach (Bill bill in pawn.BillStack.Bills)
                {
                    Bill_Medical med = bill as Bill_Medical;
                    activeBills.Add(Dto.Obj(
                        Dto.Field("id", bill.GetUniqueLoadID()),
                        Dto.Field("recipeDefName", bill.recipe == null ? null : bill.recipe.defName),
                        Dto.Field("label", bill.LabelCap),
                        Dto.Field("suspended", bill.suspended),
                        Dto.Field("part", med == null || med.Part == null ? null : med.Part.LabelCap),
                        Dto.Field("partDefName", med == null || med.Part == null || med.Part.def == null ? null : med.Part.def.defName)));
                }
            }

            List<object> availableRecipes = new List<object>();
            if (pawn.def != null && pawn.def.AllRecipes != null)
            {
                foreach (RecipeDef recipe in pawn.def.AllRecipes)
                {
                    if (recipe == null) continue;
                    bool available = false;
                    try
                    {
                        available = recipe.AvailableNow && recipe.AvailableOnNow(pawn);
                    }
                    catch
                    {
                        continue;
                    }
                    if (!available) continue;

                    List<object> parts = new List<object>();
                    bool targetsPart = recipe.targetsBodyPart;
                    if (targetsPart && recipe.Worker != null)
                    {
                        try
                        {
                            int idx = 0;
                            foreach (BodyPartRecord part in recipe.Worker.GetPartsToApplyOn(pawn, recipe))
                            {
                                if (part == null) continue;
                                parts.Add(Dto.Obj(
                                    Dto.Field("index", idx++),
                                    Dto.Field("label", part.LabelCap),
                                    Dto.Field("defName", part.def == null ? null : part.def.defName)));
                                if (parts.Count >= 20) break;
                            }
                        }
                        catch { }
                        if (parts.Count == 0) continue;
                    }

                    availableRecipes.Add(Dto.Obj(
                        Dto.Field("defName", recipe.defName),
                        Dto.Field("label", ReadUtil.DefLabel(recipe)),
                        Dto.Field("targetsBodyPart", targetsPart),
                        Dto.Field("parts", targetsPart ? parts.ToArray() : null)));
                }
            }

            Pawn_PlayerSettings settings = pawn.playerSettings;
            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("pawn", SummaryDto.Pawn(pawn)),
                Dto.Field("medicalCare", settings == null ? null : settings.medCare.ToString()),
                Dto.Field("selfTend", settings == null ? (object)null : settings.selfTend),
                Dto.Field("activeBills", activeBills.ToArray()),
                Dto.Field("availableRecipes", availableRecipes.ToArray())));
        }

        public static BridgeResponse AddMedicalBill(BridgeRequest request, RouteMatch route)
        {
            AddMedicalBillBody body = CommandUtil.ReadBody<AddMedicalBillBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);

            string pawnId = route["pawnId"];
            Pawn pawn = CommandUtil.ResolveSpawnedPawn(context, pawnId);
            if (pawn.Dead)
            {
                throw new CommandException(409, "Cannot add medical bills to a dead pawn.");
            }
            if (pawn.BillStack == null)
            {
                throw new CommandException(409, "Pawn does not support medical bills.");
            }
            if (string.IsNullOrWhiteSpace(body.RecipeDefName))
            {
                throw new CommandException(400, "Missing required field 'recipeDefName'.");
            }
            if (pawn.BillStack.Count >= BillStack.MaxCount)
            {
                throw new CommandException(409, "Pawn already has the maximum of " + BillStack.MaxCount + " medical bills.");
            }

            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(body.RecipeDefName.Trim());
            if (recipe == null)
            {
                throw new CommandException(404, "RecipeDef not found: " + body.RecipeDefName);
            }
            if (pawn.def == null || pawn.def.AllRecipes == null || !pawn.def.AllRecipes.Contains(recipe))
            {
                throw new CommandException(409, "Recipe '" + recipe.defName + "' is not a valid medical recipe for " + pawn.LabelShort + ".");
            }
            if (!recipe.AvailableNow || !recipe.AvailableOnNow(pawn))
            {
                throw new CommandException(409, "Medical recipe '" + recipe.defName + "' is not currently available for " + pawn.LabelShort + ".");
            }

            BodyPartRecord targetPart = null;
            if (recipe.targetsBodyPart)
            {
                List<BodyPartRecord> validParts = recipe.Worker == null
                    ? new List<BodyPartRecord>()
                    : recipe.Worker.GetPartsToApplyOn(pawn, recipe).Where(p => p != null).ToList();
                if (validParts.Count == 0)
                {
                    throw new CommandException(409, "No valid body parts on " + pawn.LabelShort + " for '" + recipe.defName + "'.");
                }
                if (body.BodyPartIndex.HasValue)
                {
                    int idx = body.BodyPartIndex.Value;
                    if (idx < 0 || idx >= validParts.Count)
                    {
                        throw new CommandException(400, "Field 'bodyPartIndex' out of range (0.." + (validParts.Count - 1) + ").");
                    }
                    targetPart = validParts[idx];
                }
                else if (!string.IsNullOrWhiteSpace(body.BodyPart))
                {
                    string q = body.BodyPart.Trim();
                    targetPart = validParts.FirstOrDefault(p =>
                        string.Equals(p.Label, q, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(p.LabelCap, q, StringComparison.OrdinalIgnoreCase) ||
                        (p.def != null && string.Equals(p.def.defName, q, StringComparison.OrdinalIgnoreCase)) ||
                        p.Label.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                    if (targetPart == null)
                    {
                        string[] names = validParts.Take(10).Select(p => p.Label).ToArray();
                        throw new CommandException(404, "Body part '" + body.BodyPart + "' not valid for this recipe. Valid parts: " + string.Join(", ", names));
                    }
                }
                else if (validParts.Count == 1)
                {
                    targetPart = validParts[0];
                }
                else
                {
                    string[] names = validParts.Take(10).Select(p => p.Label).ToArray();
                    throw new CommandException(400, "This recipe targets a body part; specify 'bodyPart' or 'bodyPartIndex'. Valid parts: " + string.Join(", ", names));
                }
            }

            Bill_Medical bill = new Bill_Medical(recipe, null);
            if (targetPart != null)
            {
                bill.Part = targetPart;
            }
            pawn.BillStack.AddBill(bill);

            AgentLog.Done("Added medical bill '" + bill.LabelCap + "' on " + AgentLog.Name(pawn), pawn);
            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("pawn", CommandUtil.PawnSummary(pawn)),
                Dto.Field("bill", Dto.Obj(
                    Dto.Field("id", bill.GetUniqueLoadID()),
                    Dto.Field("recipeDefName", recipe.defName),
                    Dto.Field("label", bill.LabelCap),
                    Dto.Field("part", bill.Part == null ? null : bill.Part.LabelCap)))));
        }

        public static BridgeResponse CancelMedicalBill(BridgeRequest request, RouteMatch route)
        {
            CancelMedicalBillBody body = CommandUtil.ReadBody<CancelMedicalBillBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);

            string pawnId = route["pawnId"];
            Pawn pawn = CommandUtil.ResolveSpawnedPawn(context, pawnId);
            if (pawn.BillStack == null)
            {
                throw new CommandException(409, "Pawn has no medical bill stack.");
            }
            if (string.IsNullOrWhiteSpace(body.BillId))
            {
                throw new CommandException(400, "Missing required field 'billId'.");
            }

            string id = body.BillId.Trim();
            Bill bill = pawn.BillStack.Bills.FirstOrDefault(b => string.Equals(b.GetUniqueLoadID(), id, StringComparison.OrdinalIgnoreCase));
            if (bill == null)
            {
                throw new CommandException(404, "Medical bill not found on " + pawn.LabelShort + ": " + body.BillId);
            }

            string label = bill.LabelCap;
            pawn.BillStack.Delete(bill);
            AgentLog.Done("Cancelled medical bill '" + label + "' on " + AgentLog.Name(pawn), pawn);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("deleted", true),
                Dto.Field("billId", id),
                Dto.Field("label", label),
                Dto.Field("pawn", CommandUtil.PawnSummary(pawn))));
        }

        public static BridgeResponse SetMedicalSettings(BridgeRequest request, RouteMatch route)
        {
            SetMedicalSettingsBody body = CommandUtil.ReadBody<SetMedicalSettingsBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireMap(context);

            string pawnId = route["pawnId"];
            Pawn pawn = CommandUtil.ResolveSpawnedPawn(context, pawnId);
            if (!pawn.IsPlayerControlled && !pawn.IsPrisonerOfColony && !pawn.IsColonyAnimal)
            {
                throw new CommandException(409, "Pawn is not managed by the colony.");
            }
            if (pawn.playerSettings == null)
            {
                throw new CommandException(409, "Pawn has no player medical settings.");
            }
            if (string.IsNullOrWhiteSpace(body.MedicalCare) && !body.SelfTend.HasValue)
            {
                throw new CommandException(400, "Provide 'medicalCare' and/or 'selfTend'.");
            }

            bool changed = false;
            List<string> changes = new List<string>();
            string warning = null;

            if (!string.IsNullOrWhiteSpace(body.MedicalCare))
            {
                string match = Enum.GetNames(typeof(MedicalCareCategory))
                    .FirstOrDefault(n => string.Equals(n, body.MedicalCare.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match == null)
                {
                    throw new CommandException(400, "Invalid medicalCare. Expected one of: " + string.Join(", ", Enum.GetNames(typeof(MedicalCareCategory))));
                }
                MedicalCareCategory care = (MedicalCareCategory)Enum.Parse(typeof(MedicalCareCategory), match);
                if (pawn.playerSettings.medCare != care)
                {
                    pawn.playerSettings.medCare = care;
                    changed = true;
                    changes.Add("medicalCare=" + care);
                }
            }

            if (body.SelfTend.HasValue)
            {
                if (!pawn.IsColonist || pawn.DevelopmentalStage.Baby())
                {
                    throw new CommandException(409, "Self-tend is only available for non-baby colonists.");
                }
                if (body.SelfTend.Value && pawn.WorkTypeIsDisabled(WorkTypeDefOf.Doctor))
                {
                    throw new CommandException(409, "Pawn is incapable of Doctor work, so self-tend cannot be enabled.");
                }
                if (pawn.playerSettings.selfTend != body.SelfTend.Value)
                {
                    pawn.playerSettings.selfTend = body.SelfTend.Value;
                    changed = true;
                    changes.Add("selfTend=" + body.SelfTend.Value);
                }
                if (pawn.playerSettings.selfTend && pawn.workSettings != null && pawn.workSettings.EverWork && pawn.workSettings.GetPriority(WorkTypeDefOf.Doctor) == 0)
                {
                    warning = "Doctor work priority is currently 0; raise Doctor priority so this pawn actually self-tends.";
                }
            }

            if (changed)
            {
                AgentLog.Done("Updated medical settings for " + AgentLog.Name(pawn) + ": " + string.Join(", ", changes.ToArray()), pawn);
            }

            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("pawn", CommandUtil.PawnSummary(pawn)),
                Dto.Field("medicalCare", pawn.playerSettings.medCare.ToString()),
                Dto.Field("selfTend", pawn.playerSettings.selfTend),
                Dto.Field("warning", warning)));
        }

        [DataContract]
        private sealed class AddMedicalBillBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "recipeDefName")] public string RecipeDefName { get; set; }
            [DataMember(Name = "bodyPart")] public string BodyPart { get; set; }
            [DataMember(Name = "bodyPartIndex")] public int? BodyPartIndex { get; set; }
        }

        [DataContract]
        private sealed class CancelMedicalBillBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "billId")] public string BillId { get; set; }
        }

        [DataContract]
        private sealed class SetMedicalSettingsBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "medicalCare")] public string MedicalCare { get; set; }
            [DataMember(Name = "selfTend")] public bool? SelfTend { get; set; }
        }
    }
}
