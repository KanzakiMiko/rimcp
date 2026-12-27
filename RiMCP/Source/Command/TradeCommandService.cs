using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using RimWorld;
using RiMCP.Bridge;
using RiMCP.Read;
using Verse;
using Verse.AI;

namespace RiMCP.Command
{
    // Read, stage, execute, open, and close RimWorld's live TradeSession / Dialog_Trade.
    internal static class TradeCommandService
    {
        private const int DefaultLimit = 50;
        private const int MaxLimit = 200;

        private static readonly MethodInfo CountChangedMethod =
            typeof(Dialog_Trade).GetMethod("CountToTransferChanged", BindingFlags.Instance | BindingFlags.NonPublic);

        public static BridgeResponse GetTrade(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            RequirePlaying();
            if (!TradeSession.Active || TradeSession.deal == null)
            {
                return ReadEnvelope.Ok(context, Dto.Obj(
                    Dto.Field("active", false)));
            }

            string side = (context.Request.Get("side") ?? "all").Trim().ToLowerInvariant();
            if (side != "all" && side != "buy" && side != "sell" && side != "staged")
            {
                throw new BridgeException(400, "Query 'side' must be all, buy, sell, or staged.");
            }
            string query = context.Request.Get("query");
            string q = string.IsNullOrWhiteSpace(query) ? null : query.Trim().ToLowerInvariant();
            int limit = Math.Max(1, Math.Min(MaxLimit, context.Request.OptionalInt("limit") ?? DefaultLimit));
            int cursor = Math.Max(0, context.Request.OptionalInt("cursor") ?? 0);

            List<Tradeable> all = TradeSession.deal.AllTradeables ?? new List<Tradeable>();
            List<object> matched = new List<object>();
            for (int i = 0; i < all.Count; i++)
            {
                Tradeable tr = all[i];
                if (tr == null || !tr.HasAnyThing || tr.IsCurrency || tr.IsFavor)
                {
                    continue;
                }
                int colonyCount = tr.CountHeldBy(Transactor.Colony);
                int traderCount = tr.CountHeldBy(Transactor.Trader);
                if (side == "buy" && traderCount <= 0) continue;
                if (side == "sell" && colonyCount <= 0) continue;
                if (side == "staged" && tr.CountToTransfer == 0) continue;

                if (q != null)
                {
                    string lbl = (tr.Label ?? string.Empty).ToLowerInvariant();
                    string defName = (tr.ThingDef == null ? string.Empty : tr.ThingDef.defName ?? string.Empty).ToLowerInvariant();
                    if (!lbl.Contains(q) && !defName.Contains(q)) continue;
                }
                matched.Add(DescribeTradeable(i, tr));
            }

            object[] page = matched.Skip(cursor).Take(limit).ToArray();
            int? nextCursor = cursor + page.Length < matched.Count ? (int?)(cursor + page.Length) : null;

            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("active", true),
                Dto.Field("giftMode", TradeSession.giftMode),
                Dto.Field("trader", DescribeTrader(TradeSession.trader)),
                Dto.Field("negotiator", DescribeNegotiator(TradeSession.playerNegotiator)),
                Dto.Field("currency", DescribeCurrency(TradeSession.deal)),
                Dto.Field("totalMatched", matched.Count),
                Dto.Field("nextCursor", nextCursor),
                Dto.Field("items", page)));
        }

        public static BridgeResponse OpenTrade(BridgeRequest request, RouteMatch route)
        {
            OpenTradeBody body = CommandUtil.ReadBody<OpenTradeBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            CommandUtil.RequireCurrentMap(context);
            if (string.IsNullOrWhiteSpace(body.NegotiatorId))
            {
                throw new CommandException(400, "Field 'negotiatorId' is required.");
            }
            if (string.IsNullOrWhiteSpace(body.TraderId))
            {
                throw new CommandException(400, "Field 'traderId' is required.");
            }

            Pawn negotiator = PawnReadService.FindPawn(context.Map, body.NegotiatorId);
            if (negotiator == null || !negotiator.IsColonistPlayerControlled)
            {
                throw new CommandException(404, "Player-controlled negotiator pawn not found: " + body.NegotiatorId);
            }
            if (negotiator.Downed || negotiator.Dead || negotiator.InMentalState)
            {
                throw new CommandException(409, negotiator.LabelShort + " cannot trade right now.");
            }
            if (negotiator.WorkTagIsDisabled(WorkTags.Social) || (negotiator.skills != null && negotiator.skills.GetSkill(SkillDefOf.Social).TotallyDisabled))
            {
                throw new CommandException(409, negotiator.LabelShort + " is incapable of social / trading.");
            }

            Pawn traderPawn = PawnReadService.FindPawn(context.Map, body.TraderId);
            if (traderPawn == null)
            {
                throw new CommandException(404, "Trader pawn not found: " + body.TraderId);
            }
            ITrader trader = traderPawn;
            if (!trader.CanTradeNow)
            {
                throw new CommandException(409, traderPawn.LabelShort + " is not available to trade right now.");
            }

            bool giftMode = body.GiftMode == true;
            if (body.Instant == true)
            {
                Dialog_Trade existing = Find.WindowStack.WindowOfType<Dialog_Trade>();
                if (existing != null)
                {
                    existing.Close(false);
                }
                Find.WindowStack.Add(new Dialog_Trade(negotiator, trader, giftMode));
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("mode", "instant"),
                    Dto.Field("active", TradeSession.Active),
                    Dto.Field("trader", DescribeTrader(trader)),
                    Dto.Field("negotiator", DescribeNegotiator(negotiator))));
            }

            Job job = JobMaker.MakeJob(JobDefOf.TradeWithPawn, traderPawn);
            job.playerForced = true;
            if (!negotiator.jobs.TryTakeOrderedJob(job, JobTag.Misc))
            {
                throw new CommandException(409, negotiator.LabelShort + " could not take the trade job.");
            }
            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("mode", "ordered"),
                Dto.Field("negotiator", DescribeNegotiator(negotiator)),
                Dto.Field("trader", DescribeTrader(trader))));
        }

        public static BridgeResponse TradeItems(BridgeRequest request, RouteMatch route)
        {
            TradeItemsBody body = CommandUtil.ReadBody<TradeItemsBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            RequirePlaying();
            if (!TradeSession.Active || TradeSession.deal == null)
            {
                throw new CommandException(409, "No active trade session. Open a trade window first.");
            }

            TradeDeal deal = TradeSession.deal;
            bool changed = false;
            if (body.Reset == true)
            {
                deal.Reset();
                changed = true;
            }

            List<Tradeable> all = deal.AllTradeables ?? new List<Tradeable>();
            List<object> applied = new List<object>();
            List<object> errors = new List<object>();

            if (body.Transfers != null)
            {
                for (int i = 0; i < body.Transfers.Length; i++)
                {
                    TradeTransferBody item = body.Transfers[i];
                    if (item == null || !item.Index.HasValue || !item.Count.HasValue)
                    {
                        throw new CommandException(400, "Each transfer needs 'index' and 'count'.");
                    }
                    int idx = item.Index.Value;
                    if (idx < 0 || idx >= all.Count)
                    {
                        errors.Add(Dto.Obj(Dto.Field("index", idx), Dto.Field("error", "Index out of range.")));
                        continue;
                    }
                    Tradeable tr = all[idx];
                    if (tr == null || tr.IsCurrency || !tr.Interactive || !tr.TraderWillTrade)
                    {
                        errors.Add(Dto.Obj(Dto.Field("index", idx), Dto.Field("label", tr == null ? null : tr.Label), Dto.Field("error", "Item cannot be traded.")));
                        continue;
                    }
                    int min = tr.GetMinimumToTransfer();
                    int max = tr.GetMaximumToTransfer();
                    int target = Math.Max(min, Math.Min(max, item.Count.Value));
                    AcceptanceReport rep = tr.CanAdjustTo(target);
                    if (!rep.Accepted)
                    {
                        errors.Add(Dto.Obj(Dto.Field("index", idx), Dto.Field("label", tr.Label), Dto.Field("error", rep.Reason ?? "Adjustment rejected.")));
                        continue;
                    }
                    tr.AdjustTo(target);
                    changed = true;
                    applied.Add(Dto.Obj(
                        Dto.Field("index", idx),
                        Dto.Field("label", tr.Label),
                        Dto.Field("countToTransfer", tr.CountToTransfer),
                        Dto.Field("action", tr.ActionToDo.ToString())));
                }
            }

            deal.UpdateCurrencyCount();
            Dialog_Trade dialog = Find.WindowStack.WindowOfType<Dialog_Trade>();
            if (dialog != null && CountChangedMethod != null)
            {
                try { CountChangedMethod.Invoke(dialog, null); } catch { }
            }

            bool executed = false;
            bool actuallyTraded = false;
            string executeError = null;
            if (body.Execute == true)
            {
                if (errors.Count > 0)
                {
                    throw new CommandException(400, "Refusing to execute trade while some transfers had errors.");
                }
                if (!deal.DoesTraderHaveEnoughSilver() && body.AllowTraderShortage != true)
                {
                    executeError = "Trader does not have enough silver to pay the full balance; pass allowTraderShortage: true to accept anyway.";
                }
                else
                {
                    if (deal.TryExecute(out actuallyTraded))
                    {
                        executed = true;
                        changed = true;
                        if (dialog != null)
                        {
                            dialog.Close(true);
                        }
                    }
                    else
                    {
                        executeError = "Trade could not be executed (check colony silver balance or caravan weight).";
                    }
                }
            }

            if (executed && actuallyTraded)
            {
                AgentLog.Done("Completed trade with " + (TradeSession.trader == null ? "trader" : TradeSession.trader.TraderName));
            }
            else if (changed)
            {
                AgentLog.Done("Updated trade staging (" + applied.Count + " item(s))");
            }
            return CommandEnvelope.Ok(context, changed, Dto.Obj(
                Dto.Field("applied", applied.ToArray()),
                Dto.Field("errors", errors.Count == 0 ? null : errors.ToArray()),
                Dto.Field("currency", TradeSession.Active && TradeSession.deal != null ? DescribeCurrency(TradeSession.deal) : null),
                Dto.Field("executed", executed),
                Dto.Field("actuallyTraded", actuallyTraded),
                Dto.Field("executeError", executeError),
                Dto.Field("tradeStillActive", TradeSession.Active)));
        }

        public static BridgeResponse CloseTrade(BridgeRequest request, RouteMatch route)
        {
            CloseTradeBody body = CommandUtil.ReadBody<CloseTradeBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            RequirePlaying();

            Dialog_Trade dialog = Find.WindowStack == null ? null : Find.WindowStack.WindowOfType<Dialog_Trade>();
            bool wasActive = dialog != null || TradeSession.Active;
            if (dialog != null)
            {
                dialog.Close(true);
            }
            if (TradeSession.Active)
            {
                TradeSession.Close();
            }

            return CommandEnvelope.Ok(context, wasActive, Dto.Obj(
                Dto.Field("closed", wasActive),
                Dto.Field("active", TradeSession.Active)));
        }

        public static object ActiveSummary()
        {
            if (!TradeSession.Active || TradeSession.deal == null)
            {
                return null;
            }
            return Dto.Obj(
                Dto.Field("active", true),
                Dto.Field("giftMode", TradeSession.giftMode),
                Dto.Field("trader", DescribeTrader(TradeSession.trader)),
                Dto.Field("negotiator", DescribeNegotiator(TradeSession.playerNegotiator)),
                Dto.Field("currency", DescribeCurrency(TradeSession.deal)));
        }

        private static void RequirePlaying()
        {
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null)
            {
                throw new BridgeException(409, "No game is loaded.");
            }
        }

        private static object DescribeTrader(ITrader trader)
        {
            if (trader == null) return null;
            Pawn p = trader as Pawn;
            return Dto.Obj(
                Dto.Field("name", trader.TraderName),
                Dto.Field("kind", trader.TraderKind == null ? null : trader.TraderKind.defName),
                Dto.Field("kindLabel", trader.TraderKind == null ? null : trader.TraderKind.label),
                Dto.Field("faction", trader.Faction == null ? null : trader.Faction.Name),
                Dto.Field("pawnId", p == null ? null : p.ThingID));
        }

        private static object DescribeNegotiator(Pawn pawn)
        {
            if (pawn == null) return null;
            int social = pawn.skills == null ? 0 : pawn.skills.GetSkill(SkillDefOf.Social).Level;
            return Dto.Obj(
                Dto.Field("id", pawn.ThingID),
                Dto.Field("label", pawn.LabelShort),
                Dto.Field("socialSkill", social));
        }

        private static object DescribeCurrency(TradeDeal deal)
        {
            Tradeable cur = deal.CurrencyTradeable;
            if (cur == null) return null;
            return Dto.Obj(
                Dto.Field("defName", cur.ThingDef == null ? null : cur.ThingDef.defName),
                Dto.Field("colonySilver", cur.CountHeldBy(Transactor.Colony)),
                Dto.Field("traderSilver", cur.CountHeldBy(Transactor.Trader)),
                Dto.Field("deltaForColony", cur.CountToTransfer),
                Dto.Field("postDealColonySilver", cur.CountPostDealFor(Transactor.Colony)),
                Dto.Field("traderHasEnoughSilver", deal.DoesTraderHaveEnoughSilver()));
        }

        private static object DescribeTradeable(int index, Tradeable tr)
        {
            Thing any = tr.AnyThing;
            QualityCategory qc;
            string quality = any != null && any.TryGetQuality(out qc) ? qc.ToString() : null;
            return Dto.Obj(
                Dto.Field("index", index),
                Dto.Field("label", tr.Label),
                Dto.Field("defName", tr.ThingDef == null ? null : tr.ThingDef.defName),
                Dto.Field("stuff", tr.StuffDef == null ? null : tr.StuffDef.defName),
                Dto.Field("quality", quality),
                Dto.Field("colonyCount", tr.CountHeldBy(Transactor.Colony)),
                Dto.Field("traderCount", tr.CountHeldBy(Transactor.Trader)),
                Dto.Field("priceBuy", tr.TraderWillTrade ? (object)Math.Round(tr.GetPriceFor(TradeAction.PlayerBuys), 2) : null),
                Dto.Field("priceSell", tr.TraderWillTrade ? (object)Math.Round(tr.GetPriceFor(TradeAction.PlayerSells), 2) : null),
                Dto.Field("countToTransfer", tr.CountToTransfer),
                Dto.Field("minTransfer", tr.GetMinimumToTransfer()),
                Dto.Field("maxTransfer", tr.GetMaximumToTransfer()),
                Dto.Field("traderWillTrade", tr.TraderWillTrade),
                Dto.Field("interactive", tr.Interactive));
        }

        [DataContract]
        private sealed class OpenTradeBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "negotiatorId")] public string NegotiatorId { get; set; }
            [DataMember(Name = "traderId")] public string TraderId { get; set; }
            [DataMember(Name = "giftMode")] public bool? GiftMode { get; set; }
            [DataMember(Name = "instant")] public bool? Instant { get; set; }
        }

        [DataContract]
        private sealed class TradeTransferBody
        {
            [DataMember(Name = "index")] public int? Index { get; set; }
            [DataMember(Name = "count")] public int? Count { get; set; }
        }

        [DataContract]
        private sealed class TradeItemsBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "reset")] public bool? Reset { get; set; }
            [DataMember(Name = "transfers")] public TradeTransferBody[] Transfers { get; set; }
            [DataMember(Name = "execute")] public bool? Execute { get; set; }
            [DataMember(Name = "allowTraderShortage")] public bool? AllowTraderShortage { get; set; }
        }

        [DataContract]
        private sealed class CloseTradeBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
        }
    }
}
