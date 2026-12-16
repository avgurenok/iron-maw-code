using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Avgurenok.Gameplay;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>One held item prefab as the Fuel Catalog sees it. Edits are staged here until Save.</summary>
    public sealed class FuelItemRow
    {
        public string Path, Name, Group, TypeName;
        public ItemSize Size;
        public bool IsMeatSource, IsCorpse, IsRemnant;
        public int Money;

        public FuelCategory Category, SavedCategory;
        public float Pressure, SavedPressure;
        public bool Selected;

        public bool IsDirty => Category != SavedCategory || !Mathf.Approximately(Pressure, SavedPressure);
        public bool Burns => Category != FuelCategory.NonCombustible;
    }

    /// <summary>Which rows a bulk operation touches.</summary>
    public enum FuelScope { Selected, Visible, RealFuel, NotTrash, All }

    public enum FuelBulkMode { Percent, Add, Set }

    /// <summary>
    /// Model and scripting API of the Fuel Catalog: loads every held item prefab under Prefabs/, stages edits,
    /// bulk-edits, validates, saves to the prefabs (undoable) and writes Docs/Balance/FuelCatalog.md.
    /// Agent use: unity command script eval 'return Avgurenok.Editor.FuelCatalog.Report();' and Set/Bulk/SetTrain.
    /// </summary>
    public static class FuelCatalog
    {
        public const string PrefabRoot = "Assets/_AlexAvgurenok/Prefabs";
        public const string ReportPath = "Docs/Balance/FuelCatalog.md";
        public const string DefaultReference = "CoalSmall";

        // ─── Loading and saving ─────────────────────────────────────────────

        public static List<FuelItemRow> LoadRows()
        {
            var rows = new List<FuelItemRow>();
            foreach (string guid in AssetDatabase.FindAssets("t:Prefab", new[] { PrefabRoot }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (IsObsolete(path)) continue;
                var go = AssetDatabase.LoadAssetAtPath<GameObject>(path);
                if (go == null || !go.TryGetComponent(out HeldItemBase item)) continue;

                rows.Add(new FuelItemRow
                {
                    Path = path,
                    Name = go.name,
                    Group = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(path)),
                    TypeName = item.GetType().Name,
                    Size = item.Size,
                    IsMeatSource = item is IMeatSource,
                    IsCorpse = item is MeatCorpse,
                    IsRemnant = item is Remnant,
                    Money = item is Remnant remnant ? remnant.Money : 0,
                    Category = item.FuelCategory,
                    SavedCategory = item.FuelCategory,
                    Pressure = item.FuelPressure,
                    SavedPressure = item.FuelPressure,
                });
            }
            rows.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));
            return rows;
        }

        /// <summary>Parked prefabs ("Prefabs/Obsolete &amp; Not in Use/...") are not in the game, so not in the balance.</summary>
        public static bool IsObsolete(string path) =>
            path.Split('/').Any(segment => segment.StartsWith("Obsolete", StringComparison.OrdinalIgnoreCase));

        /// <summary>Writes every dirty row to its prefab (one undo group), saves, refreshes the report. Returns rows written.</summary>
        public static int Save(IReadOnlyList<FuelItemRow> rows, FuelAssumptions assumptions)
        {
            int written = 0;
            Undo.SetCurrentGroupName("Fuel Catalog: save");
            int group = Undo.GetCurrentGroup();

            foreach (FuelItemRow row in rows)
            {
                if (!row.IsDirty) continue;

                var go = AssetDatabase.LoadAssetAtPath<GameObject>(row.Path);
                if (go == null || !go.TryGetComponent(out HeldItemBase item))
                {
                    Debug.LogError($"[FuelCatalog] {row.Path} no longer has a HeldItemBase; its edit was not saved.");
                    continue;
                }

                var so = new SerializedObject(item);
                so.FindProperty("_fuelCategory").enumValueIndex = (int)row.Category;
                so.FindProperty("_fuelPressure").floatValue = row.Pressure;
                so.ApplyModifiedProperties();
                EditorUtility.SetDirty(go);

                row.SavedCategory = row.Category;
                row.SavedPressure = row.Pressure;
                written++;
            }

            Undo.CollapseUndoOperations(group);
            if (written > 0) AssetDatabase.SaveAssets();
            WriteReport(rows, FuelTrainSettings.Load(), assumptions);
            return written;
        }

        public static void Revert(IEnumerable<FuelItemRow> rows)
        {
            foreach (FuelItemRow row in rows)
            {
                row.Category = row.SavedCategory;
                row.Pressure = row.SavedPressure;
            }
        }

        // ─── Editing ────────────────────────────────────────────────────────

        public static bool InScope(FuelItemRow row, FuelScope scope, ISet<FuelItemRow> visible) => scope switch
        {
            FuelScope.Selected => row.Selected,
            FuelScope.Visible => visible == null || visible.Contains(row),
            FuelScope.RealFuel => row.Category.IsRealFuel(),
            FuelScope.NotTrash => row.Category is not (FuelCategory.Trash or FuelCategory.NonCombustible),
            FuelScope.All => row.Burns,
            _ => false,
        };

        /// <summary>
        /// Applies one bulk change to the rows in scope (NonCombustible rows are never touched) and returns how many
        /// changed. <paramref name="roundStep"/> 0 = no rounding. Results never go below 0.
        /// </summary>
        public static int ApplyBulk(IEnumerable<FuelItemRow> rows, FuelScope scope, ISet<FuelItemRow> visible,
            FuelBulkMode mode, float value, float roundStep)
        {
            int changed = 0;
            foreach (FuelItemRow row in rows)
            {
                if (!row.Burns || !InScope(row, scope, visible)) continue;

                float next = mode switch
                {
                    FuelBulkMode.Percent => row.Pressure * (1f + value / 100f),
                    FuelBulkMode.Add => row.Pressure + value,
                    _ => value,
                };
                next = Round(Mathf.Max(0f, next), roundStep);
                if (Mathf.Approximately(next, row.Pressure)) continue;

                row.Pressure = next;
                changed++;
            }
            return changed;
        }

        public static float Round(float value, float step) =>
            step > 0f ? Mathf.Round(value / step) * step : value;

        /// <summary>A meat piece is worth the same everywhere: a body pays pieces x the same value as the loose piece.</summary>
        public static void SyncMeat(IEnumerable<FuelItemRow> rows, float perPiece)
        {
            foreach (FuelItemRow row in rows)
                if (row.Category == FuelCategory.Meat) row.Pressure = perPiece;
        }

        // ─── Derived numbers ────────────────────────────────────────────────

        /// <summary>Most an item can feed at once: a whole body for meat sources (4 pieces, see PlayerHealth.MeatPiecesFor).</summary>
        public const int FullBodyPieces = 4;

        public static float MaxFeed(FuelItemRow row) =>
            row.IsCorpse ? row.Pressure * FullBodyPieces : row.Pressure;

        public static FuelItemRow Find(IEnumerable<FuelItemRow> rows, string name) =>
            rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));

        public static float ReferencePressure(IReadOnlyList<FuelItemRow> rows, string reference)
        {
            FuelItemRow r = Find(rows, reference) ?? Find(rows, DefaultReference);
            return r != null && r.Pressure > 0f ? r.Pressure : 1f;
        }

        // ─── Validation ─────────────────────────────────────────────────────

        public static List<string> Validate(IReadOnlyList<FuelItemRow> rows, in FuelMathInputs train)
        {
            var issues = new List<string>();

            List<FuelItemRow> real = rows.Where(r => r.Category.IsRealFuel()).ToList();
            List<FuelItemRow> trash = rows.Where(r => r.Category == FuelCategory.Trash).ToList();
            if (real.Count > 0 && trash.Count > 0)
            {
                FuelItemRow weakestReal = real.OrderBy(r => r.Pressure).First();
                foreach (FuelItemRow t in trash.Where(t => t.Pressure >= weakestReal.Pressure))
                    issues.Add($"Trash {t.Name} ({F(t.Pressure)}) feeds at least as much as real fuel {weakestReal.Name} ({F(weakestReal.Pressure)}).");
            }

            foreach (FuelItemRow small in rows.Where(r => r.Name.EndsWith("Small", StringComparison.Ordinal)))
            {
                FuelItemRow big = Find(rows, small.Name[..^"Small".Length] + "Big");
                if (big != null && big.Pressure < small.Pressure)
                    issues.Add($"{big.Name} ({F(big.Pressure)}) is weaker than {small.Name} ({F(small.Pressure)}).");
            }

            List<float> meat = rows.Where(r => r.Category == FuelCategory.Meat).Select(r => r.Pressure).Distinct().ToList();
            if (meat.Count > 1)
                issues.Add($"Meat per-piece values differ ({string.Join(", ", meat.Select(F))}): butchering a body changes its worth.");

            foreach (FuelItemRow r in rows)
            {
                if (r.IsMeatSource && r.Category != FuelCategory.Meat)
                    issues.Add($"{r.Name} is an IMeatSource but category {r.Category}: the value would still be paid per piece.");
                if (r.IsRemnant && r.Category != FuelCategory.Remnant)
                    issues.Add($"{r.Name} is a Remnant but category {r.Category}.");
                if (!r.IsRemnant && r.Category == FuelCategory.Remnant)
                    issues.Add($"{r.Name} has category Remnant but sells nothing (not a Remnant).");
                if (r.Category.IsRealFuel() && r.Pressure <= 0f)
                    issues.Add($"{r.Name} is real fuel ({r.Category}) but feeds 0.");
                if (MaxFeed(r) > train.MaxPressure + train.OverflowCapacity)
                    issues.Add($"{r.Name} feeds {F(MaxFeed(r))}, more than the boiler holds ({F(train.MaxPressure + train.OverflowCapacity)}): the rest is lost.");
                else if (MaxFeed(r) > train.OverflowCapacity)
                    issues.Add($"{r.Name} feeds {F(MaxFeed(r))}, over the overflow capacity: thrown into a full boiler it partly whistles away.");
            }

            if (train.StartingPressure > train.MaxPressure)
                issues.Add("Starting pressure is above the gauge scale.");
            return issues;
        }

        // ─── Report (agent-readable) ────────────────────────────────────────

        public static string F(float v) => v.ToString(v % 1f == 0f ? "0" : "0.##", CultureInfo.InvariantCulture);

        public static string BuildReport(IReadOnlyList<FuelItemRow> rows, FuelTrainSettings settings, FuelAssumptions a, string reference = DefaultReference)
        {
            FuelMathInputs train = settings.Capture();
            float refPressure = ReferencePressure(rows, reference);
            float cruise = a.EffectiveCruise(train);
            ThrottleProfile medium = FuelLegEstimator.Profile(train, train.MediumThrottle, cruise);
            ThrottleProfile max = FuelLegEstimator.Profile(train, train.MaxThrottle, cruise);

            var sb = new StringBuilder();
            sb.AppendLine("# Fuel Catalog");
            sb.AppendLine();
            sb.AppendLine("Generated by IRON MAW -> Balance -> Fuel Catalog (also `Avgurenok.Editor.FuelCatalog.Report()`). Do not edit by hand.");
            sb.AppendLine($"Pressure is boiler units on the 0-{F(train.MaxPressure)} gauge. Reference unit: {reference} = {F(refPressure)}.");
            if (!string.IsNullOrEmpty(settings.Error)) sb.AppendLine($"\n**Error:** {settings.Error}");
            int dirty = rows.Count(r => r.IsDirty);
            if (dirty > 0) sb.AppendLine($"\n**Includes {dirty} unsaved item edit(s).**");
            sb.AppendLine();

            sb.AppendLine("## Items");
            sb.AppendLine();
            sb.AppendLine($"| Item | Group | Size | Category | Pressure | x{reference} | Seconds at MEDIUM | Meters at MEDIUM | Money | Money per pressure |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            foreach (FuelItemRow r in rows.OrderBy(r => r.Category).ThenByDescending(r => r.Pressure))
            {
                string pressure = r.Burns ? F(r.Pressure) + (r.IsCorpse ? $"/piece ({F(MaxFeed(r))} whole)" : r.IsMeatSource ? "/piece" : "") : "refused";
                string seconds = r.Burns && medium.Drain > 0f ? F(MaxFeed(r) / medium.Drain) : "-";
                string meters = r.Burns ? F(MaxFeed(r) / medium.FuelPerMeter) : "-";
                string money = r.IsRemnant ? r.Money.ToString(CultureInfo.InvariantCulture) : "";
                string perPressure = r.IsRemnant && r.Pressure > 0f ? F(r.Money / r.Pressure) : "";
                sb.AppendLine($"| {r.Name} | {r.Group} | {r.Size} | {r.Category} | {pressure} | {F(MaxFeed(r) / refPressure)} | {seconds} | {meters} | {money} | {perPressure} |");
            }
            sb.AppendLine();

            sb.AppendLine("## Train (Locomotive.prefab)");
            sb.AppendLine();
            sb.AppendLine("| Key | Label | Value |");
            sb.AppendLine("|---|---|---|");
            settings.Update();
            foreach (FuelTrainSettings.Field field in FuelTrainSettings.Fields)
            {
                SerializedProperty p = settings.Find(field);
                sb.AppendLine($"| {field.Key} | {field.Label} | {(p != null ? F(p.floatValue) : "missing")} |");
            }
            sb.AppendLine($"| ThrottleLever._notchThrottles | STOP / SLOW / MEDIUM / MAX | {string.Join(" / ", settings.NotchThrottles.Select(F))} |");
            sb.AppendLine();
            sb.AppendLine($"Legs ({train.LegsSource}): tutorial {F(train.Legs.TutorialMeters)} m, legs 1+ and schedules from " +
                          $"{FuelTrainSettings.RouteDifficultyPath} (fuel x its cold drain), jitter +/-{F(train.Legs.JitterMeters)}, " +
                          $"clamp {F(train.Legs.MinMeters)}-{F(train.Legs.MaxMeters)} m.");
            sb.AppendLine();

            sb.AppendLine("## Cruise");
            sb.AppendLine();
            sb.AppendLine($"Assumptions: cruise pressure {F(cruise)}{(a.CruisePressure > 0f ? "" : " (nominal)")}, MAX share {F(a.MaxShare * 100f)} % of the distance, " +
                          $"station overhead {F(a.StationOverheadMeters)} m per leg (boiler on hold).");
            sb.AppendLine();
            sb.AppendLine("| Lever | Speed m/s | Drain /s | Pressure per km | " + reference + " per km | Full gauge lasts |");
            sb.AppendLine("|---|---|---|---|---|---|");
            foreach ((string name, ThrottleProfile p) in new[] { ("MEDIUM", medium), ("MAX", max) })
                sb.AppendLine($"| {name} | {F(p.Speed)} | {F(p.Drain)} | {F(p.FuelPerMeter * 1000f)} | {F(p.FuelPerMeter * 1000f / refPressure)} | " +
                              $"{F(train.MaxPressure / p.Drain)} s, {F(train.MaxPressure / p.FuelPerMeter)} m |");
            sb.AppendLine();

            sb.AppendLine("## Legs");
            sb.AppendLine();
            sb.AppendLine($"| Leg | Meters | Cruise m | Schedule s | MEDIUM: {reference} | MAX: {reference} | Mix: {reference} | Mix feed: {reference} | Mix time s | Mix slack s |");
            sb.AppendLine("|---|---|---|---|---|---|---|---|---|---|");
            float total = 0f;
            foreach (LegEstimate e in FuelLegEstimator.Estimate(train, a))
            {
                total += e.MixFeed;
                string meters = e.Jitter > 0f ? $"{F(e.Meters)} +/-{F(e.Jitter)}" : F(e.Meters);
                sb.AppendLine($"| S{e.Index} -> S{e.Index + 1} | {meters} | {F(e.CruiseMeters)} | {F(e.ScheduleSeconds)} | {F(e.MediumFuel / refPressure)} | " +
                              $"{F(e.MaxFuel / refPressure)} | {F(e.MixFuel / refPressure)} | {F(e.MixFeed / refPressure)} | {F(e.MixSeconds)} | {F(e.MixSlackSeconds)} |");
            }
            sb.AppendLine();
            sb.AppendLine($"Total feed for {a.LegCount} legs at the mix: {F(total)} pressure = {F(total / refPressure)} {reference}. " +
                          "Leg 0 feed includes raising the boiler from the starting pressure to the cruise pressure.");
            sb.AppendLine();

            sb.AppendLine("## Mix feed per leg in each fuel");
            sb.AppendLine();
            List<LegEstimate> legs = FuelLegEstimator.Estimate(train, a);
            sb.AppendLine("| Fuel | " + string.Join(" | ", legs.Select(e => $"S{e.Index}->S{e.Index + 1}")) + " |");
            sb.AppendLine("|---|" + string.Concat(legs.Select(_ => "---|")));
            foreach (FuelItemRow r in rows.Where(r => r.Category is not (FuelCategory.Trash or FuelCategory.NonCombustible) && MaxFeed(r) > 0f)
                         .OrderBy(r => r.Category).ThenByDescending(MaxFeed))
                sb.AppendLine($"| {r.Name}{(r.IsCorpse ? " (whole)" : "")} | " + string.Join(" | ", legs.Select(e => F(e.MixFeed / MaxFeed(r)))) + " |");
            sb.AppendLine();

            List<string> issues = Validate(rows, train);
            FuelTutorialLegCheck.Append(sb, issues, rows, train, a);

            sb.AppendLine("## Checks");
            sb.AppendLine();
            if (issues.Count == 0) sb.AppendLine("No issues.");
            foreach (string issue in issues) sb.AppendLine("- " + issue);
            return sb.ToString();
        }

        public static void WriteReport(IReadOnlyList<FuelItemRow> rows, FuelTrainSettings settings, FuelAssumptions a, string reference = DefaultReference)
        {
            string full = System.IO.Path.GetFullPath(ReportPath);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
            File.WriteAllText(full, BuildReport(rows, settings, a, reference).Replace("\r\n", "\n"));
        }

        // ─── Scripting API (unity command script eval) ──────────────────────

        /// <summary>Saved state as markdown; also rewrites Docs/Balance/FuelCatalog.md.</summary>
        public static string Report()
        {
            List<FuelItemRow> rows = LoadRows();
            FuelTrainSettings settings = FuelTrainSettings.Load();
            WriteReport(rows, settings, FuelAssumptions.Default);
            return BuildReport(rows, settings, FuelAssumptions.Default);
        }

        /// <summary>Sets one item's pressure (and optionally category) and saves. Meat sources stay in sync.</summary>
        public static string Set(string itemName, float pressure, FuelCategory? category = null)
        {
            List<FuelItemRow> rows = LoadRows();
            FuelItemRow row = Find(rows, itemName);
            if (row == null) return $"No held item prefab named '{itemName}'. Known: {string.Join(", ", rows.Select(r => r.Name))}.";

            if (category.HasValue) row.Category = category.Value;
            row.Pressure = Mathf.Max(0f, pressure);
            if (row.Category == FuelCategory.Meat) SyncMeat(rows, row.Pressure);
            int written = Save(rows, FuelAssumptions.Default);
            return $"{row.Name}: {row.Category} {F(row.Pressure)} ({written} prefab(s) written).";
        }

        /// <summary>
        /// Bulk change and save. scope: Visible means all here; or pass names to limit (comma-separated).
        /// Example: Bulk(FuelScope.RealFuel, FuelBulkMode.Percent, 10f) = real fuel +10 %.
        /// </summary>
        public static string Bulk(FuelScope scope, FuelBulkMode mode, float value, float roundStep = 0f, string names = null)
        {
            List<FuelItemRow> rows = LoadRows();
            if (!string.IsNullOrWhiteSpace(names))
            {
                var wanted = new HashSet<string>(names.Split(',').Select(n => n.Trim()), StringComparer.OrdinalIgnoreCase);
                foreach (FuelItemRow r in rows) r.Selected = wanted.Contains(r.Name);
                scope = FuelScope.Selected;
            }

            int changed = ApplyBulk(rows, scope, null, mode, value, roundStep);
            int written = Save(rows, FuelAssumptions.Default);
            return $"{changed} item(s) changed, {written} prefab(s) written.";
        }

        /// <summary>Sets a Locomotive.prefab field by key, e.g. SetTrain("Pressure._baseDrainRate", 1.3f).</summary>
        public static string SetTrain(string key, float value)
        {
            FuelTrainSettings settings = FuelTrainSettings.Load();
            if (!settings.TrySet(key, value, out string error)) return error;
            WriteReport(LoadRows(), settings, FuelAssumptions.Default);
            return $"{key} = {F(value)}.";
        }
    }
}
