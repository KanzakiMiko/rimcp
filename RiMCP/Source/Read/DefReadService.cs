using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RiMCP.Bridge;
using Verse;
using Verse.AI;

namespace RiMCP.Read
{
    internal static class DefReadService
    {
        private static readonly object DefKindLock = new object();
        private static Dictionary<string, DefKind> defKindsByKey;
        private static List<DefKind> defKinds;
        // Only touched from the main thread, like every bridge handler.
        private static readonly Dictionary<Type, DefIndex> indexes = new Dictionary<Type, DefIndex>();
        private static readonly Dictionary<ThingCategory, string> ThingCategoryNames = Enum.GetValues(typeof(ThingCategory))
            .Cast<ThingCategory>()
            .Distinct()
            .ToDictionary(category => category, category => category.ToString());

        public static BridgeResponse SearchDefs(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            string kind = string.IsNullOrWhiteSpace(context.Request.Get("kind")) ? "thing" : context.Request.Get("kind");
            string query = context.Request.Get("query") ?? "";
            string category = context.Request.Get("category");
            string productDefName = context.Request.Get("productDefName");
            if (!string.IsNullOrWhiteSpace(productDefName) && string.IsNullOrWhiteSpace(context.Request.Get("kind")))
            {
                kind = "recipe";
            }

            IEnumerable<Def> source;
            if (IsAllKind(kind))
            {
                source = DatabaseKinds()
                    .OrderBy(item => item.Kind, StringComparer.Ordinal)
                    .SelectMany(DefsForKind);
                kind = "all";
            }
            else
            {
                DefKind resolved;
                if (!TryResolveKind(kind, out resolved))
                {
                    return UnknownKind(kind);
                }
                source = DefsForKind(resolved);
                kind = resolved.Kind;
            }

            // Indexes are already sorted, so the page stops scanning once it is full.
            source = source
                .Where(def => MatchesQuery(def, query))
                .Where(def => MatchesCategory(def, category))
                .Where(def => MatchesProduct(def, productDefName));

            ReadDetail itemDetail = !string.IsNullOrWhiteSpace(productDefName) ? ReadDetail.Full : ReadDetail.Summary;
            Page<Def> page = new Page<Def>(source, context.Request);
            return ReadEnvelope.Ok(context, Dto.Obj(
                Dto.Field("kind", kind),
                Dto.Field("query", query),
                Dto.Field("category", category),
                Dto.Field("productDefName", productDefName),
                Dto.Field("defs", page.Items.Select(def => SerializeDef(def, itemDetail)).ToArray())),
                page.Truncated,
                page.NextCursor);
        }

        public static BridgeResponse GetDef(BridgeRequest request, RouteMatch route)
        {
            ReadContext context = ReadContext.From(request);
            string defName = route["defName"];
            string kind = context.Request.Get("kind");

            IEnumerable<DefKind> kinds;
            if (string.IsNullOrWhiteSpace(kind) || IsAllKind(kind))
            {
                kinds = DatabaseKinds();
            }
            else
            {
                DefKind resolved;
                if (!TryResolveKind(kind, out resolved))
                {
                    return UnknownKind(kind);
                }
                kinds = new[] { resolved };
            }

            Def def = kinds.Select(item => FindNamed(item, defName)).FirstOrDefault(found => found != null);
            if (def == null)
            {
                return BridgeResponse.Error(404, "Def not found.");
            }
            return ReadEnvelope.Ok(context, SerializeDef(def, ReadDetail.Full));
        }

        private static bool TryResolveKind(string kind, out DefKind resolved)
        {
            return DefKindsByKey().TryGetValue(NormalizeKind(kind), out resolved);
        }

        // Kinds that own a DefDatabase. Subclass kinds read their ancestor's database.
        private static IEnumerable<DefKind> DatabaseKinds()
        {
            return DefKinds().Where(kind => kind.Type == kind.DatabaseType);
        }

        private static IEnumerable<Def> DefsForKind(DefKind kind)
        {
            Def[] sorted = Index(kind.DatabaseType).Sorted;
            return kind.Type == kind.DatabaseType ? sorted : sorted.Where(def => kind.Type.IsInstanceOfType(def));
        }

        private static Def FindNamed(DefKind kind, string defName)
        {
            Def def;
            return defName != null && Index(kind.DatabaseType).ByName.TryGetValue(defName, out def) && kind.Type.IsInstanceOfType(def) ? def : null;
        }

        private static DefIndex Index(Type databaseType)
        {
            IList defs = DatabaseList(databaseType);
            DefIndex index;
            // DefDatabase contents are fixed after load; the count catches late additions.
            if (!indexes.TryGetValue(databaseType, out index) || index.Count != defs.Count)
            {
                index = new DefIndex(defs);
                indexes[databaseType] = index;
            }
            return index;
        }

        private static IList DatabaseList(Type databaseType)
        {
            PropertyInfo property = typeof(DefDatabase<>).MakeGenericType(databaseType)
                .GetProperty("AllDefsListForReading", BindingFlags.Public | BindingFlags.Static);
            return (property == null ? null : property.GetValue(null, null) as IList) ?? new Def[0];
        }

        private static Dictionary<string, DefKind> DefKindsByKey()
        {
            EnsureDefKinds();
            return defKindsByKey;
        }

        private static List<DefKind> DefKinds()
        {
            EnsureDefKinds();
            return defKinds;
        }

        private static void EnsureDefKinds()
        {
            if (defKindsByKey != null)
            {
                return;
            }

            lock (DefKindLock)
            {
                if (defKindsByKey != null)
                {
                    return;
                }

                Dictionary<Type, DefKind> byType = new Dictionary<Type, DefKind>();
                Dictionary<string, DefKind> byKey = new Dictionary<string, DefKind>();
                foreach (Type type in DiscoverDefTypes())
                {
                    DefKind kind = new DefKind(type, DatabaseTypeFor(type), KindForType(type), LegacyKindSortIndex(type));
                    byType[type] = kind;
                    AddKindKey(byKey, kind.Kind, kind);
                    AddKindKey(byKey, type.Name, kind);
                    AddKindKey(byKey, TrimDefSuffix(type.Name), kind);
                }

                AddAlias(byKey, byType, typeof(ResearchProjectDef), "research");
                AddAlias(byKey, byType, typeof(WorkTypeDef), "work");
                AddAlias(byKey, byType, typeof(WorkTypeDef), "work_type");
                AddAlias(byKey, byType, typeof(PawnKindDef), "pawn_kind");
                AddAlias(byKey, byType, typeof(DesignationCategoryDef), "designation");

                defKinds = byType.Values
                    .OrderBy(kind => kind.SortIndex)
                    .ThenBy(kind => kind.Kind)
                    .ToList();
                defKindsByKey = byKey;
            }
        }

        private static IEnumerable<Type> DiscoverDefTypes()
        {
            HashSet<Type> seen = new HashSet<Type>();
            Assembly[] assemblies = AppDomain.CurrentDomain.GetAssemblies();
            foreach (Assembly assembly in assemblies)
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException ex)
                {
                    types = ex.Types;
                }
                catch
                {
                    continue;
                }

                foreach (Type type in types)
                {
                    if (type == null || type.IsAbstract || !typeof(Def).IsAssignableFrom(type) || type == typeof(Def))
                    {
                        continue;
                    }
                    if (seen.Add(type))
                    {
                        yield return type;
                    }
                }
            }
        }

        // Mirrors GenDefDatabase.AllDefTypesWithDatabases: a def type owns a database unless a
        // non-abstract ancestor does, in which case its defs live in the topmost such ancestor's.
        private static Type DatabaseTypeFor(Type type)
        {
            Type database = type;
            for (Type ancestor = type.BaseType; ancestor != null && ancestor != typeof(Def); ancestor = ancestor.BaseType)
            {
                if (!ancestor.IsAbstract)
                {
                    database = ancestor;
                }
            }
            return database;
        }

        private static void AddAlias(Dictionary<string, DefKind> byKey, Dictionary<Type, DefKind> byType, Type type, string alias)
        {
            DefKind kind;
            if (byType.TryGetValue(type, out kind))
            {
                AddKindKey(byKey, alias, kind);
            }
        }

        private static void AddKindKey(Dictionary<string, DefKind> byKey, string key, DefKind kind)
        {
            string normalized = NormalizeKind(key);
            if (normalized.Length > 0 && !byKey.ContainsKey(normalized))
            {
                byKey[normalized] = kind;
            }
        }

        private static string NormalizeKind(string kind)
        {
            string text = TrimDefSuffix(kind ?? "");
            string normalized = "";
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (c != '_' && c != '-' && !char.IsWhiteSpace(c))
                {
                    normalized += char.ToLowerInvariant(c);
                }
            }
            return normalized;
        }

        private static string TrimDefSuffix(string text)
        {
            return text != null && text.EndsWith("Def", StringComparison.OrdinalIgnoreCase)
                ? text.Substring(0, text.Length - 3)
                : (text ?? "");
        }

        private static bool IsAllKind(string kind)
        {
            return string.Equals(kind, "all", StringComparison.OrdinalIgnoreCase);
        }

        private static BridgeResponse UnknownKind(string kind)
        {
            string examples = string.Join(", ", DefKinds().Take(12).Select(item => item.Kind).ToArray());
            return BridgeResponse.Error(400, "Unknown def kind '" + kind + "'. Use any loaded Def type name without the Def suffix, or one of: all, " + examples + ".");
        }

        private static bool MatchesQuery(Def def, string query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return true;
            }
            return ContainsIgnoreCase(def.defName, query) ||
                   ContainsIgnoreCase(def.label, query) ||
                   ContainsIgnoreCase(def.description, query);
        }

        private static bool MatchesCategory(Def def, string category)
        {
            if (string.IsNullOrWhiteSpace(category))
            {
                return true;
            }
            ThingDef thing = def as ThingDef;
            if (thing != null)
            {
                string categoryName;
                if (ThingCategoryNames.TryGetValue(thing.category, out categoryName) && ContainsIgnoreCase(categoryName, category))
                {
                    return true;
                }
                return thing.thingCategories != null && thing.thingCategories.Any(cat => ContainsIgnoreCase(cat.defName, category));
            }
            return ContainsIgnoreCase(def.GetType().Name, category);
        }

        private static bool ContainsIgnoreCase(string text, string needle)
        {
            return text != null && text.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static object SerializeDef(Def def, ReadDetail detail)
        {
            Dictionary<string, object> dto = Dto.Obj(
                Dto.Field("kind", KindForDef(def)),
                Dto.Field("typeName", def.GetType().FullName),
                Dto.Field("defName", def.defName),
                Dto.Field("label", ReadUtil.DefLabel(def)),
                Dto.Field("description", detail == ReadDetail.Summary ? null : def.description));

            if (def.modContentPack != null)
            {
                dto["sourceMod"] = Dto.Obj(
                    Dto.Field("packageId", def.modContentPack.PackageId),
                    Dto.Field("name", def.modContentPack.Name));
            }

            ThingDef thing = def as ThingDef;
            if (thing != null)
            {
                dto["thing"] = SerializeThingDef(thing, detail);
            }
            RecipeDef recipe = def as RecipeDef;
            if (recipe != null)
            {
                dto["recipe"] = SerializeRecipeDef(recipe, detail);
            }
            ResearchProjectDef research = def as ResearchProjectDef;
            if (research != null)
            {
                dto["research"] = ResearchReadService.SerializeProject(research, detail);
            }
            WorkTypeDef workType = def as WorkTypeDef;
            if (workType != null)
            {
                dto["workType"] = Dto.Obj(
                    Dto.Field("naturalPriority", workType.naturalPriority),
                    Dto.Field("workTags", workType.workTags.ToString()));
            }
            StatDef stat = def as StatDef;
            if (stat != null)
            {
                dto["stat"] = Dto.Obj(
                    Dto.Field("category", stat.category == null ? null : stat.category.defName),
                    Dto.Field("toStringStyle", stat.toStringStyle.ToString()));
            }
            TerrainDef terrain = def as TerrainDef;
            if (terrain != null)
            {
                dto["terrain"] = Dto.Obj(
                    Dto.Field("fertility", terrain.fertility),
                    Dto.Field("pathCost", terrain.pathCost),
                    Dto.Field("affordances", terrain.affordances == null ? new object[0] : terrain.affordances.Select(a => a.defName).ToArray()));
            }
            return dto;
        }

        private static object SerializeThingDef(ThingDef def, ReadDetail detail)
        {
            Dictionary<string, object> dto = Dto.Obj(
                Dto.Field("category", def.category.ToString()),
                Dto.Field("thingCategories", def.thingCategories == null ? new object[0] : def.thingCategories.Select(cat => cat.defName).OrderBy(name => name).ToArray()),
                Dto.Field("size", Dto.Obj(Dto.Field("x", def.size.x), Dto.Field("z", def.size.z))),
                Dto.Field("selectable", def.selectable),
                Dto.Field("haulable", def.EverHaulable),
                Dto.Field("nutrition", ResourceReadService.NutritionPerUnit(def)));

            if (detail != ReadDetail.Summary)
            {
                dto["race"] = def.race == null ? null : Dto.Obj(
                    Dto.Field("humanlike", def.race.Humanlike),
                    Dto.Field("animal", def.race.Animal),
                    Dto.Field("fleshType", def.race.FleshType == null ? null : def.race.FleshType.defName));
                dto["plant"] = def.plant == null ? null : Dto.Obj(
                    Dto.Field("sowTags", def.plant.sowTags),
                    Dto.Field("harvestYield", def.plant.harvestYield),
                    Dto.Field("growDays", def.plant.growDays));
                dto["building"] = def.building == null ? null : Dto.Obj(
                    Dto.Field("isEdifice", def.building.isEdifice),
                    Dto.Field("buildingTags", def.building.buildingTags));
                dto["statBases"] = def.statBases == null
                    ? new object[0]
                    : def.statBases.OrderBy(stat => stat.stat.defName).Select(stat => Dto.Obj(
                        Dto.Field("stat", stat.stat.defName),
                        Dto.Field("value", stat.value))).ToArray();
                object[] ammoHints = ExtractModAmmoHints(def);
                if (ammoHints != null && ammoHints.Length > 0)
                {
                    dto["modAmmoHints"] = ammoHints;
                }
            }
            return dto;
        }

        internal static object[] ExtractModAmmoHints(ThingDef def)
        {
            if (def == null) return null;
            List<object> hints = new List<object>();
            List<object> containers = new List<object>();
            if (def.comps != null) containers.AddRange(def.comps.Cast<object>());
            if (def.modExtensions != null) containers.AddRange(def.modExtensions.Cast<object>());

            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            foreach (object obj in containers)
            {
                if (obj == null) continue;
                Type t = obj.GetType();
                string typeName = t.Name;
                bool ammoTyped = typeName.IndexOf("Ammo", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf("Reload", StringComparison.OrdinalIgnoreCase) >= 0
                    || typeName.IndexOf("Magazine", StringComparison.OrdinalIgnoreCase) >= 0;

                foreach (FieldInfo f in t.GetFields(flags))
                {
                    string fn = f.Name;
                    bool interesting = ammoTyped
                        || fn.IndexOf("ammo", StringComparison.OrdinalIgnoreCase) >= 0
                        || fn.IndexOf("magazine", StringComparison.OrdinalIgnoreCase) >= 0
                        || fn.IndexOf("caliber", StringComparison.OrdinalIgnoreCase) >= 0
                        || fn.IndexOf("cartridge", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (!interesting) continue;
                    object val = null;
                    try { val = f.GetValue(obj); } catch { continue; }
                    if (val == null) continue;
                    if (val is Def d)
                    {
                        hints.Add(Dto.Obj(Dto.Field("source", typeName), Dto.Field("field", fn), Dto.Field("defName", d.defName), Dto.Field("label", d.label)));
                    }
                    else if (val is string s && !string.IsNullOrWhiteSpace(s))
                    {
                        hints.Add(Dto.Obj(Dto.Field("source", typeName), Dto.Field("field", fn), Dto.Field("value", s)));
                    }
                    else if (val is int iv || val is float fv)
                    {
                        hints.Add(Dto.Obj(Dto.Field("source", typeName), Dto.Field("field", fn), Dto.Field("value", val)));
                    }
                    else if (val is IEnumerable en && !(val is string))
                    {
                        List<string> defs = new List<string>();
                        foreach (object item in en)
                        {
                            if (item is Def idf) defs.Add(idf.defName + (string.IsNullOrEmpty(idf.label) ? "" : " (" + idf.label + ")"));
                            else if (item is ThingDefCountClass tdc && tdc.thingDef != null) defs.Add(tdc.thingDef.defName + " x" + tdc.count);
                            if (defs.Count >= 12) break;
                        }
                        if (defs.Count > 0)
                        {
                            hints.Add(Dto.Obj(Dto.Field("source", typeName), Dto.Field("field", fn), Dto.Field("items", defs.ToArray())));
                        }
                    }
                    if (hints.Count >= 20) break;
                }
            }
            return hints.Count == 0 ? null : hints.ToArray();
        }

        private static bool MatchesProduct(Def def, string productDefName)
        {
            if (string.IsNullOrWhiteSpace(productDefName)) return true;
            RecipeDef recipe = def as RecipeDef;
            if (recipe == null || recipe.products == null) return false;
            string q = productDefName.Trim();
            return recipe.products.Any(p => p != null && p.thingDef != null &&
                (string.Equals(p.thingDef.defName, q, StringComparison.OrdinalIgnoreCase) ||
                 p.thingDef.defName.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (p.thingDef.label != null && p.thingDef.label.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0)));
        }

        private static object SerializeRecipeDef(RecipeDef recipe, ReadDetail detail)
        {
            Dictionary<string, object> dto = Dto.Obj(
                Dto.Field("workAmount", recipe.WorkAmountTotal(null)),
                Dto.Field("workSkill", recipe.workSkill == null ? null : recipe.workSkill.defName),
                Dto.Field("workSpeedStat", recipe.workSpeedStat == null ? null : recipe.workSpeedStat.defName));
            if (detail != ReadDetail.Summary)
            {
                dto["products"] = recipe.products == null
                    ? new object[0]
                    : recipe.products.Select(product => Dto.Obj(
                        Dto.Field("defName", product.thingDef == null ? null : product.thingDef.defName),
                        Dto.Field("label", product.thingDef == null ? null : product.thingDef.label),
                        Dto.Field("count", product.count))).ToArray();
                dto["ingredients"] = recipe.ingredients == null
                    ? new object[0]
                    : recipe.ingredients.Select(ingredient => Dto.Obj(
                        Dto.Field("count", ingredient.GetBaseCount()),
                        Dto.Field("filterSummary", ingredient.filter == null ? null : ingredient.filter.Summary))).ToArray();
                dto["recipeUsers"] = recipe.AllRecipeUsers == null
                    ? new object[0]
                    : recipe.AllRecipeUsers.Where(u => u != null).Select(u => Dto.Obj(
                        Dto.Field("defName", u.defName),
                        Dto.Field("label", u.label))).ToArray();
                List<ResearchProjectDef> reqs = new List<ResearchProjectDef>();
                if (recipe.researchPrerequisite != null) reqs.Add(recipe.researchPrerequisite);
                if (recipe.researchPrerequisites != null) reqs.AddRange(recipe.researchPrerequisites.Where(r => r != null && !reqs.Contains(r)));
                dto["researchPrerequisites"] = reqs.Select(r => Dto.Obj(
                    Dto.Field("defName", r.defName),
                    Dto.Field("label", r.label),
                    Dto.Field("finished", r.IsFinished))).ToArray();
            }
            return dto;
        }

        private static string KindForDef(Def def)
        {
            if (def is ThingDef) return "thing";
            if (def is RecipeDef) return "recipe";
            if (def is ResearchProjectDef) return "research";
            if (def is WorkTypeDef) return "workType";
            if (def is StatDef) return "stat";
            if (def is TerrainDef) return "terrain";
            if (def is BiomeDef) return "biome";
            if (def is PawnKindDef) return "pawnKind";
            if (def is DesignationCategoryDef) return "designation";
            if (def is JobDef) return "job";
            if (def is WeatherDef) return "weather";
            return KindForType(def.GetType());
        }

        private static string KindForType(Type type)
        {
            if (type == typeof(ThingDef)) return "thing";
            if (type == typeof(RecipeDef)) return "recipe";
            if (type == typeof(ResearchProjectDef)) return "research";
            if (type == typeof(WorkTypeDef)) return "workType";
            if (type == typeof(StatDef)) return "stat";
            if (type == typeof(TerrainDef)) return "terrain";
            if (type == typeof(BiomeDef)) return "biome";
            if (type == typeof(PawnKindDef)) return "pawnKind";
            if (type == typeof(DesignationCategoryDef)) return "designation";
            if (type == typeof(JobDef)) return "job";
            if (type == typeof(WeatherDef)) return "weather";

            string name = TrimDefSuffix(type.Name);
            return name.Length == 0 ? type.Name : char.ToLowerInvariant(name[0]) + name.Substring(1);
        }

        private static int LegacyKindSortIndex(Type type)
        {
            if (type == typeof(ThingDef)) return 0;
            if (type == typeof(RecipeDef)) return 1;
            if (type == typeof(ResearchProjectDef)) return 2;
            if (type == typeof(WorkTypeDef)) return 3;
            if (type == typeof(StatDef)) return 4;
            if (type == typeof(TerrainDef)) return 5;
            if (type == typeof(BiomeDef)) return 6;
            if (type == typeof(PawnKindDef)) return 7;
            if (type == typeof(DesignationCategoryDef)) return 8;
            if (type == typeof(JobDef)) return 9;
            if (type == typeof(WeatherDef)) return 10;
            return 1000;
        }

        private sealed class DefKind
        {
            public readonly Type Type;
            public readonly Type DatabaseType;
            public readonly string Kind;
            public readonly int SortIndex;

            public DefKind(Type type, Type databaseType, string kind, int sortIndex)
            {
                Type = type;
                DatabaseType = databaseType;
                Kind = kind;
                SortIndex = sortIndex;
            }
        }

        private sealed class DefIndex
        {
            public readonly int Count;
            public readonly Def[] Sorted;
            public readonly Dictionary<string, Def> ByName = new Dictionary<string, Def>(StringComparer.Ordinal);

            public DefIndex(IList defs)
            {
                Count = defs.Count;
                Sorted = defs.OfType<Def>().OrderBy(def => def.defName, StringComparer.Ordinal).ToArray();
                foreach (Def def in Sorted)
                {
                    if (def.defName != null && !ByName.ContainsKey(def.defName))
                    {
                        ByName[def.defName] = def;
                    }
                }
            }
        }
    }
}
