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
    // Detects and answers RimWorld text-input dialogs such as Dialog_NamePlayerFactionAndSettlement,
    // Dialog_NamePlayerFaction, Dialog_NamePlayerSettlement, and Dialog_Rename<T>.
    internal static class TextDialogCommandService
    {
        private const BindingFlags PrivInst = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        private static readonly FieldInfo GiveCurName = typeof(Dialog_GiveName).GetField("curName", PrivInst);
        private static readonly FieldInfo GiveCurSecond = typeof(Dialog_GiveName).GetField("curSecondName", PrivInst);
        private static readonly FieldInfo GiveUseSecond = typeof(Dialog_GiveName).GetField("useSecondName", PrivInst);
        private static readonly FieldInfo GiveNameKey = typeof(Dialog_GiveName).GetField("nameMessageKey", PrivInst);
        private static readonly FieldInfo GiveSecondKey = typeof(Dialog_GiveName).GetField("secondNameMessageKey", PrivInst);
        private static readonly FieldInfo GiveNameGen = typeof(Dialog_GiveName).GetField("nameGenerator", PrivInst);
        private static readonly FieldInfo GiveSecondGen = typeof(Dialog_GiveName).GetField("secondNameGenerator", PrivInst);
        private static readonly MethodInfo GiveIsValid = typeof(Dialog_GiveName).GetMethod("IsValidName", PrivInst);
        private static readonly MethodInfo GiveIsValidSecond = typeof(Dialog_GiveName).GetMethod("IsValidSecondName", PrivInst);
        private static readonly MethodInfo GiveNamed = typeof(Dialog_GiveName).GetMethod("Named", PrivInst);
        private static readonly MethodInfo GiveNamedSecond = typeof(Dialog_GiveName).GetMethod("NamedSecond", PrivInst);

        public static object[] ActiveTextDialogs()
        {
            if (Find.WindowStack == null) return null;
            List<object> list = new List<object>();
            IList<Window> windows = Find.WindowStack.Windows;
            for (int i = 0; i < windows.Count; i++)
            {
                Window w = windows[i];
                if (w is Dialog_GiveName gn)
                {
                    list.Add(DescribeGiveName(gn));
                }
                else if (IsGenericRenameDialog(w))
                {
                    list.Add(DescribeRenameDialog(w));
                }
            }
            return list.Count == 0 ? null : list.ToArray();
        }

        public static BridgeResponse AnswerTextDialog(BridgeRequest request, RouteMatch route)
        {
            AnswerTextDialogBody body = CommandUtil.ReadBody<AnswerTextDialogBody>(request);
            CommandContext context = CommandUtil.ContextFor(body.MapId);
            if (Current.ProgramState != ProgramState.Playing || Current.Game == null || Find.WindowStack == null)
            {
                throw new BridgeException(409, "No game is loaded.");
            }

            // Pick the topmost matching text dialog.
            IList<Window> windows = Find.WindowStack.Windows;
            Window target = null;
            for (int i = windows.Count - 1; i >= 0; i--)
            {
                Window w = windows[i];
                if (w is Dialog_GiveName || IsGenericRenameDialog(w))
                {
                    if (string.IsNullOrWhiteSpace(body.DialogType) ||
                        string.Equals(w.GetType().Name, body.DialogType.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        target = w;
                        break;
                    }
                }
            }

            if (target == null)
            {
                throw new CommandException(404, "No active text-input dialog found.");
            }

            if (body.Cancel == true)
            {
                target.Close(true);
                return CommandEnvelope.Ok(context, true, Dto.Obj(
                    Dto.Field("dialogType", target.GetType().Name),
                    Dto.Field("action", "cancelled")));
            }

            if (target is Dialog_GiveName gn)
            {
                return SubmitGiveName(context, gn, body);
            }
            return SubmitRenameDialog(context, target, body);
        }

        private static BridgeResponse SubmitGiveName(CommandContext context, Dialog_GiveName gn, AnswerTextDialogBody body)
        {
            bool useSecond = GiveUseSecond != null && (bool)GiveUseSecond.GetValue(gn);
            string first = body.Text;
            string second = body.SecondText;

            if (body.Randomize == true)
            {
                Func<string> gen1 = GiveNameGen == null ? null : GiveNameGen.GetValue(gn) as Func<string>;
                if (string.IsNullOrWhiteSpace(first) && gen1 != null) first = gen1();
                if (useSecond)
                {
                    Func<string> gen2 = GiveSecondGen == null ? null : GiveSecondGen.GetValue(gn) as Func<string>;
                    if (string.IsNullOrWhiteSpace(second) && gen2 != null) second = gen2();
                }
            }

            if (string.IsNullOrWhiteSpace(first))
            {
                first = GiveCurName == null ? null : GiveCurName.GetValue(gn) as string;
            }
            if (useSecond && string.IsNullOrWhiteSpace(second))
            {
                second = GiveCurSecond == null ? null : GiveCurSecond.GetValue(gn) as string;
            }

            if (string.IsNullOrWhiteSpace(first))
            {
                throw new CommandException(400, "Field 'text' is required (or pass randomize: true / cancel: true).");
            }
            first = first.Trim();

            if (GiveIsValid != null && !(bool)GiveIsValid.Invoke(gn, new object[] { first }))
            {
                throw new CommandException(400, "Rejected invalid name: " + first);
            }
            if (useSecond)
            {
                if (string.IsNullOrWhiteSpace(second))
                {
                    throw new CommandException(400, "This dialog requires 'secondText' as well.");
                }
                second = second.Trim();
                if (GiveIsValidSecond != null && !(bool)GiveIsValidSecond.Invoke(gn, new object[] { second }))
                {
                    throw new CommandException(400, "Rejected invalid second name: " + second);
                }
            }

            GiveCurName?.SetValue(gn, first);
            GiveNamed?.Invoke(gn, new object[] { first });
            if (useSecond)
            {
                GiveCurSecond?.SetValue(gn, second);
                GiveNamedSecond?.Invoke(gn, new object[] { second });
            }
            gn.Close(true);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("dialogType", gn.GetType().Name),
                Dto.Field("action", "submitted"),
                Dto.Field("text", first),
                Dto.Field("secondText", useSecond ? second : null)));
        }

        private static BridgeResponse SubmitRenameDialog(CommandContext context, Window w, AnswerTextDialogBody body)
        {
            Type t = w.GetType();
            FieldInfo curField = FindFieldInHierarchy(t, "curName");
            MethodInfo validMethod = FindMethodInHierarchy(t, "NameIsValid");
            MethodInfo setMethod = FindMethodInHierarchy(t, "OnRenamed");

            string text = body.Text;
            if (string.IsNullOrWhiteSpace(text) && curField != null)
            {
                text = curField.GetValue(w) as string;
            }
            if (string.IsNullOrWhiteSpace(text))
            {
                throw new CommandException(400, "Field 'text' is required.");
            }
            text = text.Trim();

            if (validMethod != null)
            {
                object res = validMethod.Invoke(w, new object[] { text });
                if (res is AcceptanceReport rep && !rep.Accepted)
                {
                    throw new CommandException(400, rep.Reason ?? ("Rejected invalid name: " + text));
                }
                if (res is bool ok && !ok)
                {
                    throw new CommandException(400, "Rejected invalid name: " + text);
                }
            }

            curField?.SetValue(w, text);
            setMethod?.Invoke(w, new object[] { text });
            w.Close(true);

            return CommandEnvelope.Ok(context, true, Dto.Obj(
                Dto.Field("dialogType", t.Name),
                Dto.Field("action", "submitted"),
                Dto.Field("text", text)));
        }

        private static object DescribeGiveName(Dialog_GiveName gn)
        {
            bool useSecond = GiveUseSecond != null && (bool)GiveUseSecond.GetValue(gn);
            string key1 = GiveNameKey == null ? null : GiveNameKey.GetValue(gn) as string;
            string key2 = GiveSecondKey == null ? null : GiveSecondKey.GetValue(gn) as string;
            return Dto.Obj(
                Dto.Field("dialogType", gn.GetType().Name),
                Dto.Field("prompt", string.IsNullOrEmpty(key1) ? null : key1.Translate().ToString().StripTags()),
                Dto.Field("curText", GiveCurName == null ? null : GiveCurName.GetValue(gn) as string),
                Dto.Field("hasSecondField", useSecond),
                Dto.Field("secondPrompt", useSecond && !string.IsNullOrEmpty(key2) ? key2.Translate().ToString().StripTags() : null),
                Dto.Field("curSecondText", useSecond && GiveCurSecond != null ? GiveCurSecond.GetValue(gn) as string : null),
                Dto.Field("canRandomize", GiveNameGen != null && GiveNameGen.GetValue(gn) != null));
        }

        private static object DescribeRenameDialog(Window w)
        {
            FieldInfo curField = FindFieldInHierarchy(w.GetType(), "curName");
            return Dto.Obj(
                Dto.Field("dialogType", w.GetType().Name),
                Dto.Field("curText", curField == null ? null : curField.GetValue(w) as string),
                Dto.Field("hasSecondField", false),
                Dto.Field("canRandomize", false));
        }

        private static bool IsGenericRenameDialog(Window w)
        {
            if (w == null) return false;
            Type t = w.GetType();
            while (t != null && t != typeof(object))
            {
                if (t.Name.StartsWith("Dialog_Rename", StringComparison.Ordinal)) return true;
                t = t.BaseType;
            }
            return false;
        }

        private static FieldInfo FindFieldInHierarchy(Type t, string name)
        {
            while (t != null && t != typeof(object))
            {
                FieldInfo f = t.GetField(name, PrivInst | BindingFlags.DeclaredOnly);
                if (f != null) return f;
                t = t.BaseType;
            }
            return null;
        }

        private static MethodInfo FindMethodInHierarchy(Type t, string name)
        {
            while (t != null && t != typeof(object))
            {
                MethodInfo m = t.GetMethod(name, PrivInst | BindingFlags.DeclaredOnly);
                if (m != null) return m;
                t = t.BaseType;
            }
            return null;
        }

        [DataContract]
        private sealed class AnswerTextDialogBody
        {
            [DataMember(Name = "mapId")] public string MapId { get; set; }
            [DataMember(Name = "dialogType")] public string DialogType { get; set; }
            [DataMember(Name = "text")] public string Text { get; set; }
            [DataMember(Name = "secondText")] public string SecondText { get; set; }
            [DataMember(Name = "randomize")] public bool? Randomize { get; set; }
            [DataMember(Name = "cancel")] public bool? Cancel { get; set; }
        }
    }
}
