using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avgurenok.Gameplay;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.IMGUI.Controls;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Fuel Catalog: every held item's furnace category and pressure in one sortable table, staged edits with bulk
    /// changes (percent, delta, exact) by scope, the locomotive's fuel-math fields, a live per-leg fuel estimate in a
    /// chosen reference unit, sanity checks, and a markdown report (Docs/Balance/FuelCatalog.md) for agents.
    /// Item edits are staged until Save; train fields apply at once. Both are undoable.
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed class FuelCatalogWindow : EditorWindow
    {
        private const string MENU = "IRON MAW/Balance/Fuel Catalog";
        private const float SplitterHeight = 5f;

        [SerializeField] private float _uiScale = 1.2f;
        [NonSerialized] private float _headerScale;

        private static readonly float[] UiScales = { 1f, 1.1f, 1.2f, 1.35f, 1.5f };
        private static readonly string[] UiScaleLabels = { "100%", "110%", "120%", "135%", "150%" };

        private float S(float v) => Mathf.Round(v * _uiScale);
        private GUILayoutOption W(float width) => GUILayout.Width(S(width));
        private GUILayoutOption H => GUILayout.Height(S(18f));
        private float RowHeight => S(20f);

        private enum Col { Select, Icon, Name, Group, Size, Category, Pressure, Change, Ref, Gauge, Seconds, Meters, Money, MoneyPerPressure, Note }

        [SerializeField] private string _search = "";
        [SerializeField] private int _categoryMask = ~0;
        [SerializeField] private string _group = "";
        [SerializeField] private string _reference = FuelCatalog.DefaultReference;
        [SerializeField] private FuelAssumptions _assumptions = FuelAssumptions.Default;
        [SerializeField] private FuelScope _scope = FuelScope.Selected;
        [SerializeField] private FuelBulkMode _mode = FuelBulkMode.Percent;
        [SerializeField] private float _bulkValue = 10f;
        [SerializeField] private float _roundStep;
        [SerializeField] private bool _linkMeat = true;
        [SerializeField] private float _split = 0.48f;
        [SerializeField] private bool _showTrain = true, _showStats = true, _showChecks = true;
        [SerializeField] private MultiColumnHeaderState _headerState;
        [SerializeField] private List<string> _selectedPaths = new();

        // Domain reload serializes private window fields too, so anything that must not survive it is NonSerialized.
        [NonSerialized] private List<FuelItemRow> _rows;
        [NonSerialized] private readonly List<FuelItemRow> _visible = new();
        [NonSerialized] private readonly HashSet<FuelItemRow> _visibleSet = new();
        [NonSerialized] private FuelTrainSettings _train;
        [NonSerialized] private MultiColumnHeader _header;
        [NonSerialized] private Vector2 _tableScroll, _panelScroll;
        [NonSerialized] private int _lastClicked = -1;
        [NonSerialized] private bool _draggingSplit;
        [NonSerialized] private readonly Dictionary<string, Texture> _icons = new();
        [NonSerialized] private GUIStyle _right, _bold, _mini;

        // Per-repaint snapshot every cell reads.
        [NonSerialized] private FuelMathInputs _inputs;
        [NonSerialized] private ThrottleProfile _medium, _max;
        [NonSerialized] private float _refPressure = 1f, _sparksMin = 10f;

        private static readonly string[] CategoryNames = Enum.GetNames(typeof(FuelCategory));
        private static readonly string[] RoundLabels = { "No rounding", "Round 0.1", "Round 0.5", "Round 1" };
        private static readonly float[] RoundSteps = { 0f, 0.1f, 0.5f, 1f };
        private static readonly int[] QuickPercents = { -25, -10, -5, 5, 10, 25 };

        [MenuItem(MENU)]
        public static void Open() => GetWindow<FuelCatalogWindow>("Fuel Catalog").Show();

        private void OnEnable()
        {
            titleContent = new GUIContent("Fuel Catalog", EditorGUIUtility.IconContent("d_PreMatLight1").image);
            minSize = new Vector2(760f, 480f);
            saveChangesMessage = "The Fuel Catalog has unsaved item edits. Save them to the prefabs?";
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable() => Undo.undoRedoPerformed -= OnUndoRedo;

        private void OnFocus()
        {
            if (_rows != null) Reload(keepEdits: true);
        }

        private void OnUndoRedo()
        {
            Reload(keepEdits: true);
            Repaint();
        }

        public override void SaveChanges()
        {
            Save();
            base.SaveChanges();
        }

        public override void DiscardChanges()
        {
            if (_rows != null) FuelCatalog.Revert(_rows);
            base.DiscardChanges();
        }

        // ─── Data ───────────────────────────────────────────────────────────

        private void Reload(bool keepEdits)
        {
            Dictionary<string, FuelItemRow> old = keepEdits && _rows != null ? _rows.ToDictionary(r => r.Path) : null;
            _rows = FuelCatalog.LoadRows();
            var selected = new HashSet<string>(_selectedPaths);
            foreach (FuelItemRow row in _rows)
            {
                row.Selected = selected.Contains(row.Path);
                if (old == null || !old.TryGetValue(row.Path, out FuelItemRow prev) || !prev.IsDirty) continue;
                row.Category = prev.Category;
                row.Pressure = prev.Pressure;
            }
            _train = FuelTrainSettings.Load();
        }

        private void Save()
        {
            if (_rows == null) return;
            int written = FuelCatalog.Save(_rows, _assumptions);
            ShowNotification(new GUIContent($"Saved {written} prefab(s), report updated"), 1.5f);
        }

        private void StoreSelection() => _selectedPaths = _rows.Where(r => r.Selected).Select(r => r.Path).ToList();

        private void RefreshSnapshot()
        {
            _inputs = _train.Capture();
            float cruise = _assumptions.EffectiveCruise(_inputs);
            _medium = FuelLegEstimator.Profile(_inputs, _inputs.MediumThrottle, cruise);
            _max = FuelLegEstimator.Profile(_inputs, _inputs.MaxThrottle, cruise);
            _refPressure = FuelCatalog.ReferencePressure(_rows, _reference);
            SerializedProperty sparks = _train.Furnace?.FindProperty("_sparksMinPressure");
            _sparksMin = sparks != null ? sparks.floatValue : 10f;
        }

        private void RebuildVisible()
        {
            _visible.Clear();
            foreach (FuelItemRow row in _rows)
            {
                if ((_categoryMask & (1 << (int)row.Category)) == 0) continue;
                if (!string.IsNullOrEmpty(_group) && row.Group != _group) continue;
                if (!string.IsNullOrEmpty(_search)
                    && row.Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0
                    && row.TypeName.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                _visible.Add(row);
            }

            int sorted = _header.sortedColumnIndex;
            if (sorted >= 0)
            {
                bool ascending = _header.IsSortedAscending(sorted);
                Func<FuelItemRow, IComparable> key = SortKey((Col)sorted);
                if (key != null)
                {
                    // Name as the tie-breaker keeps equal values in a stable, readable order.
                    var ordered = ascending
                        ? _visible.OrderBy(key).ThenBy(r => r.Name)
                        : _visible.OrderByDescending(key).ThenBy(r => r.Name);
                    var copy = ordered.ToList();
                    _visible.Clear();
                    _visible.AddRange(copy);
                }
            }

            _visibleSet.Clear();
            _visibleSet.UnionWith(_visible);
        }

        private Func<FuelItemRow, IComparable> SortKey(Col col) => col switch
        {
            Col.Select => r => r.Selected,
            Col.Name => r => r.Name,
            Col.Group => r => r.Group,
            Col.Size => r => r.Size,
            Col.Category => r => r.Category,
            Col.Pressure or Col.Ref or Col.Gauge or Col.Seconds or Col.Meters => r => r.Burns ? FuelCatalog.MaxFeed(r) : -1f,
            Col.Change => r => r.SavedPressure > 0f ? r.Pressure / r.SavedPressure : r.Pressure,
            Col.Money => r => r.Money,
            Col.MoneyPerPressure => r => r.IsRemnant && r.Pressure > 0f ? r.Money / r.Pressure : -1f,
            _ => null,
        };

        // ─── GUI ────────────────────────────────────────────────────────────

        private void OnGUI()
        {
            if (_rows == null) Reload(keepEdits: false);
            EnsureHeader();
            EnsureStyles();
            using (new StyleScaleScope(_uiScale, ScaledStyles()))
                DrawWindow();
        }

        private IEnumerable<GUIStyle> ScaledStyles() => new[]
        {
            EditorStyles.label, EditorStyles.miniLabel, EditorStyles.boldLabel, EditorStyles.miniBoldLabel,
            EditorStyles.centeredGreyMiniLabel, EditorStyles.toolbar, EditorStyles.toolbarButton, EditorStyles.toolbarPopup,
            EditorStyles.toolbarDropDown, EditorStyles.toolbarSearchField, EditorStyles.popup, EditorStyles.numberField,
            EditorStyles.textField, EditorStyles.miniButton, EditorStyles.miniButtonLeft, EditorStyles.miniButtonMid,
            EditorStyles.miniButtonRight, EditorStyles.miniPullDown, EditorStyles.foldoutHeader, EditorStyles.helpBox,
            EditorStyles.toggle, GUI.skin.button, GUI.skin.label, GUI.skin.toggle, GUI.skin.textField,
            MultiColumnHeader.DefaultStyles.columnHeader, _right, _bold, _mini,
        };

        /// <summary>
        /// IMGUI has no per-window font scale, and a GUI.matrix zoom blurs text. So the shared styles grow only
        /// while this window draws and are restored right after, exceptions (ExitGUI) included.
        /// </summary>
        private sealed class StyleScaleScope : IDisposable
        {
            private readonly List<(GUIStyle style, int fontSize, float fixedHeight)> _saved = new();

            public StyleScaleScope(float scale, IEnumerable<GUIStyle> styles)
            {
                if (Mathf.Approximately(scale, 1f)) return;
                foreach (GUIStyle style in styles.Where(s => s != null).Distinct())
                {
                    _saved.Add((style, style.fontSize, style.fixedHeight));
                    if (style.fontSize > 0) style.fontSize = Mathf.RoundToInt(style.fontSize * scale);
                    if (style.fixedHeight > 0f) style.fixedHeight = Mathf.Round(style.fixedHeight * scale);
                }
            }

            public void Dispose()
            {
                foreach ((GUIStyle style, int fontSize, float fixedHeight) in _saved)
                {
                    style.fontSize = fontSize;
                    style.fixedHeight = fixedHeight;
                }
            }
        }

        private void DrawWindow()
        {
            RefreshSnapshot();
            RebuildVisible();
            hasUnsavedChanges = _rows.Any(r => r.IsDirty);

            DrawToolbar();
            DrawSummary();

            float available = position.height - GUILayoutUtility.GetLastRect().yMax;
            float tableHeight = Mathf.Clamp(available * _split, 120f, Mathf.Max(120f, available - 140f));
            DrawTable(tableHeight);
            DrawSplitter(available);

            _panelScroll = EditorGUILayout.BeginScrollView(_panelScroll);
            DrawBulk();
            DrawTrain();
            DrawStats();
            DrawChecks();
            EditorGUILayout.EndScrollView();
        }

        private void EnsureStyles()
        {
            if (_right != null) return;
            _right = new GUIStyle(EditorStyles.label) { alignment = TextAnchor.MiddleRight };
            _bold = new GUIStyle(EditorStyles.boldLabel);
            _mini = new GUIStyle(EditorStyles.miniLabel) { wordWrap = true };
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                _search = EditorGUILayout.TextField(_search, EditorStyles.toolbarSearchField, W(170f));
                _categoryMask = EditorGUILayout.MaskField(_categoryMask, CategoryNames, EditorStyles.toolbarPopup, W(120f));
                if (GUILayout.Button(new GUIContent("Real fuel", "Coal, Wood, Meat"), EditorStyles.toolbarButton))
                    _categoryMask = Bit(FuelCategory.Coal) | Bit(FuelCategory.Wood) | Bit(FuelCategory.Meat);
                if (GUILayout.Button(new GUIContent("Junk & loot", "Trash, Remnant, NonCombustible"), EditorStyles.toolbarButton))
                    _categoryMask = Bit(FuelCategory.Trash) | Bit(FuelCategory.Remnant) | Bit(FuelCategory.NonCombustible);
                if (GUILayout.Button("All", EditorStyles.toolbarButton)) _categoryMask = ~0;

                string[] groups = new[] { "All groups" }.Concat(_rows.Select(r => r.Group).Distinct().OrderBy(g => g)).ToArray();
                int groupIndex = Mathf.Max(0, Array.IndexOf(groups, _group));
                groupIndex = EditorGUILayout.Popup(groupIndex, groups, EditorStyles.toolbarPopup, W(100f));
                _group = groupIndex == 0 ? "" : groups[groupIndex];

                GUILayout.Label(new GUIContent("Unit", "Reference item: the xUnit column and leg numbers count in it."), EditorStyles.miniLabel);
                string[] units = _rows.Where(r => r.Burns && r.Pressure > 0f).Select(r => r.Name).ToArray();
                int unitIndex = Mathf.Max(0, Array.IndexOf(units, _reference));
                if (units.Length > 0)
                    _reference = units[EditorGUILayout.Popup(unitIndex, units, EditorStyles.toolbarPopup, W(110f))];

                GUILayout.FlexibleSpace();

                if (GUILayout.Button(new GUIContent("Reload", "Re-read prefabs, keeping unsaved edits."), EditorStyles.toolbarButton))
                    Reload(keepEdits: true);

                int dirty = _rows.Count(r => r.IsDirty);
                using (new EditorGUI.DisabledScope(dirty == 0))
                {
                    if (GUILayout.Button("Revert", EditorStyles.toolbarButton)) FuelCatalog.Revert(_rows);
                    GUI.backgroundColor = dirty > 0 ? new Color(1f, 0.85f, 0.4f) : Color.white;
                    if (GUILayout.Button($"Save ({dirty})", EditorStyles.toolbarButton, W(70f))) Save();
                    GUI.backgroundColor = Color.white;
                }

                if (EditorGUILayout.DropdownButton(new GUIContent("Report"), FocusType.Passive, EditorStyles.toolbarDropDown))
                    ShowReportMenu();

                int scaleIndex = Array.IndexOf(UiScales, _uiScale);
                if (scaleIndex < 0) scaleIndex = 2;
                _uiScale = UiScales[EditorGUILayout.Popup(new GUIContent("", "Interface size"), scaleIndex,
                    Array.ConvertAll(UiScaleLabels, l => new GUIContent(l)), EditorStyles.toolbarPopup, W(52f))];
            }
        }

        private void ShowReportMenu()
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent($"Write {FuelCatalog.ReportPath}"), false, () =>
            {
                FuelCatalog.WriteReport(_rows, _train, _assumptions, _reference);
                ShowNotification(new GUIContent("Report written"), 1f);
            });
            menu.AddItem(new GUIContent("Copy markdown"), false, () =>
            {
                EditorGUIUtility.systemCopyBuffer = FuelCatalog.BuildReport(_rows, _train, _assumptions, _reference);
                ShowNotification(new GUIContent("Copied"), 1f);
            });
            menu.AddItem(new GUIContent("Open report file"), false, () =>
            {
                FuelCatalog.WriteReport(_rows, _train, _assumptions, _reference);
                EditorUtility.OpenWithDefaultApp(System.IO.Path.GetFullPath(FuelCatalog.ReportPath));
            });
            menu.ShowAsContext();
        }

        private void DrawSummary()
        {
            int Count(FuelCategory c) => _rows.Count(r => r.Category == c);
            string text = $"{_rows.Count} items   coal {Count(FuelCategory.Coal)} · wood {Count(FuelCategory.Wood)} · meat {Count(FuelCategory.Meat)} · " +
                          $"remnant {Count(FuelCategory.Remnant)} · trash {Count(FuelCategory.Trash)} · refused {Count(FuelCategory.NonCombustible)}   |   " +
                          $"shown {_visible.Count} · selected {_rows.Count(r => r.Selected)} · unsaved {_rows.Count(r => r.IsDirty)}   |   " +
                          $"1 {_reference} = {FuelCatalog.F(_refPressure)} pressure = {FuelCatalog.F(_refPressure / Mathf.Max(0.001f, _medium.Drain))} s at MEDIUM";
            EditorGUILayout.LabelField(text, EditorStyles.miniLabel, H);
        }

        // ─── Table ──────────────────────────────────────────────────────────

        private void EnsureHeader()
        {
            if (_header != null && Mathf.Approximately(_headerScale, _uiScale)) return;

            // A new size resets the column widths; otherwise keep the user's widths and sorting.
            if (_header != null) _headerState = null;
            _headerScale = _uiScale;

            MultiColumnHeaderState fresh = CreateHeaderState(_uiScale);
            if (MultiColumnHeaderState.CanOverwriteSerializedFields(_headerState, fresh))
                MultiColumnHeaderState.OverwriteSerializedFields(_headerState, fresh);
            _headerState = fresh;
            _header = new MultiColumnHeader(_headerState) { height = S(22f) };
            _header.ResizeToFit();
            _header.sortingChanged += _ => Repaint();
        }

        private static MultiColumnHeaderState CreateHeaderState(float scale)
        {
            MultiColumnHeaderState.Column C(string title, string tip, float width, bool sortable = true, bool canHide = true) => new()
            {
                headerContent = new GUIContent(title, tip),
                width = Mathf.Round(width * scale),
                minWidth = Mathf.Min(Mathf.Round(width * scale), 24f),
                canSort = sortable,
                allowToggleVisibility = canHide,
                autoResize = false,
                headerTextAlignment = TextAlignment.Left,
            };

            return new MultiColumnHeaderState(new[]
            {
                C("✓", "Selected (shift-click for a range)", 24f, canHide: false),
                C("", "Preview", 24f, false),
                C("Item", "Click: ping, double-click: open prefab", 130f, canHide: false),
                C("Group", "Prefab folder", 80f),
                C("Size", "Item size", 44f),
                C("Category", "What the item is to the furnace", 104f, canHide: false),
                C("Pressure", "Boiler pressure per item (meat: per piece)", 70f, canHide: false),
                C("Δ", "Change against the saved value", 52f),
                C("×Unit", "Whole item in reference units", 56f),
                C("Gauge", "Whole item as a share of the gauge scale", 90f),
                C("s MED", "Seconds of MEDIUM cruise the whole item buys", 52f),
                C("m MED", "Meters of MEDIUM cruise the whole item buys", 56f),
                C("$", "Money at the altar (Remnants)", 50f),
                C("V/press", "Money given up per pressure unit when burned instead of sold", 58f),
                C("Note", "", 160f, false),
            });
        }

        private void DrawTable(float height)
        {
            Rect area = GUILayoutUtility.GetRect(0f, height, GUILayout.ExpandWidth(true));
            var headerRect = new Rect(area.x, area.y, area.width, _header.height);
            var scrollRect = new Rect(area.x, headerRect.yMax, area.width, area.height - _header.height);
            float contentWidth = Mathf.Max(_header.state.widthOfAllVisibleColumns, scrollRect.width - 16f);
            var viewRect = new Rect(0f, 0f, contentWidth, _visible.Count * RowHeight);

            _header.OnGUI(headerRect, _tableScroll.x);
            _tableScroll = GUI.BeginScrollView(scrollRect, _tableScroll, viewRect);

            int first = Mathf.Max(0, Mathf.FloorToInt(_tableScroll.y / RowHeight));
            int last = Mathf.Min(_visible.Count - 1, first + Mathf.CeilToInt(scrollRect.height / RowHeight) + 1);
            for (int i = first; i <= last; i++)
                DrawRow(i, new Rect(0f, i * RowHeight, contentWidth, RowHeight));

            GUI.EndScrollView();

            if (_visible.Count == 0)
                GUI.Label(scrollRect, "No items match the filters.", EditorStyles.centeredGreyMiniLabel);
        }

        private void DrawRow(int index, Rect rowRect)
        {
            FuelItemRow row = _visible[index];
            if (Event.current.type == EventType.Repaint)
            {
                Color bg = row.Selected ? new Color(0.24f, 0.37f, 0.59f, 0.45f)
                         : index % 2 == 0 ? new Color(0f, 0f, 0f, 0.06f) : Color.clear;
                if (row.IsDirty) bg = Color.Lerp(bg, new Color(1f, 0.8f, 0.2f, 0.25f), 0.7f);
                EditorGUI.DrawRect(rowRect, bg);
                EditorGUI.DrawRect(new Rect(rowRect.x, rowRect.y, 3f, rowRect.height), CategoryColor(row.Category));
            }

            int[] columns = _header.state.visibleColumns;
            for (int v = 0; v < columns.Length; v++)
            {
                Rect cell = _header.GetCellRect(v, rowRect);
                cell.y += 1f;
                cell.height -= 2f;
                DrawCell((Col)columns[v], row, index, cell);
            }
        }

        private void DrawCell(Col col, FuelItemRow row, int index, Rect cell)
        {
            float feed = FuelCatalog.MaxFeed(row);
            switch (col)
            {
                case Col.Select:
                    bool selected = EditorGUI.Toggle(new Rect(cell.x + 4f, cell.y, 18f, cell.height), row.Selected);
                    if (selected != row.Selected) ToggleSelection(index, selected);
                    break;

                case Col.Icon:
                    Texture icon = IconFor(row);
                    if (icon != null) GUI.DrawTexture(cell, icon, ScaleMode.ScaleToFit);
                    break;

                case Col.Name:
                    HandleNameClick(row, cell);
                    GUI.Label(cell, new GUIContent(row.Name, $"{row.Path}\n{row.TypeName}"), row.IsDirty ? _bold : EditorStyles.label);
                    break;

                case Col.Group: GUI.Label(cell, row.Group); break;
                case Col.Size: GUI.Label(cell, row.Size.ToString()); break;

                case Col.Category:
                    var category = (FuelCategory)EditorGUI.EnumPopup(cell, row.Category);
                    if (category != row.Category) SetCategory(row, category);
                    break;

                case Col.Pressure:
                    if (!row.Burns)
                    {
                        GUI.Label(cell, "refused", EditorStyles.centeredGreyMiniLabel);
                        break;
                    }
                    float pressure = EditorGUI.FloatField(cell, GUIContent.none, row.Pressure);
                    if (!Mathf.Approximately(pressure, row.Pressure)) SetPressure(row, pressure);
                    break;

                case Col.Change:
                    if (row.IsDirty) GUI.Label(cell, ChangeText(row), _right);
                    break;

                case Col.Ref:
                    if (row.Burns) GUI.Label(cell, "×" + FuelCatalog.F(feed / _refPressure), _right);
                    break;

                case Col.Gauge:
                    if (row.Burns) DrawGauge(cell, feed, row.Category);
                    break;

                case Col.Seconds:
                    if (row.Burns && _medium.Drain > 0f) GUI.Label(cell, FuelCatalog.F(Mathf.Round(feed / _medium.Drain * 10f) / 10f), _right);
                    break;

                case Col.Meters:
                    if (row.Burns && _medium.FuelPerMeter > 0f) GUI.Label(cell, FuelCatalog.F(Mathf.Round(feed / _medium.FuelPerMeter)), _right);
                    break;

                case Col.Money:
                    if (row.IsRemnant) GUI.Label(cell, row.Money.ToString(CultureInfo.InvariantCulture), _right);
                    break;

                case Col.MoneyPerPressure:
                    if (row.IsRemnant && row.Pressure > 0f) GUI.Label(cell, FuelCatalog.F(Mathf.Round(row.Money / row.Pressure * 10f) / 10f), _right);
                    break;

                case Col.Note:
                    GUI.Label(cell, NoteFor(row, feed), EditorStyles.miniLabel);
                    break;
            }
        }

        private void HandleNameClick(FuelItemRow row, Rect cell)
        {
            Event e = Event.current;
            if (e.type != EventType.MouseDown || e.button != 0 || !cell.Contains(e.mousePosition)) return;

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(row.Path);
            if (e.clickCount == 2) AssetDatabase.OpenAsset(asset);
            else
            {
                EditorGUIUtility.PingObject(asset);
                Selection.activeObject = asset;
            }
            e.Use();
        }

        private void ToggleSelection(int index, bool value)
        {
            // Shift-click extends from the last clicked row over the visible order.
            if (Event.current.shift && _lastClicked >= 0 && _lastClicked < _visible.Count)
            {
                int from = Mathf.Min(_lastClicked, index), to = Mathf.Max(_lastClicked, index);
                for (int i = from; i <= to; i++) _visible[i].Selected = value;
            }
            else _visible[index].Selected = value;

            _lastClicked = index;
            StoreSelection();
        }

        private void SetCategory(FuelItemRow row, FuelCategory category)
        {
            row.Category = category;
            // A new meat source takes the shared per-piece value so bodies and pieces stay equal.
            if (category == FuelCategory.Meat && _linkMeat)
            {
                FuelItemRow other = _rows.FirstOrDefault(r => r != row && r.Category == FuelCategory.Meat);
                if (other != null) row.Pressure = other.Pressure;
            }
        }

        private void SetPressure(FuelItemRow row, float pressure)
        {
            row.Pressure = Mathf.Max(0f, pressure);
            if (row.Category == FuelCategory.Meat && _linkMeat) FuelCatalog.SyncMeat(_rows, row.Pressure);
        }

        private static string ChangeText(FuelItemRow row)
        {
            if (row.Category != row.SavedCategory && Mathf.Approximately(row.Pressure, row.SavedPressure)) return "cat.";
            if (row.SavedPressure <= 0f) return "+" + FuelCatalog.F(row.Pressure);
            float percent = (row.Pressure / row.SavedPressure - 1f) * 100f;
            return (percent >= 0f ? "+" : "") + percent.ToString("0", CultureInfo.InvariantCulture) + "%";
        }

        private void DrawGauge(Rect cell, float feed, FuelCategory category)
        {
            float share = feed / Mathf.Max(1f, _inputs.MaxPressure);
            if (Event.current.type == EventType.Repaint)
            {
                EditorGUI.DrawRect(cell, new Color(0f, 0f, 0f, 0.15f));
                Color c = CategoryColor(category);
                c.a = 0.75f;
                EditorGUI.DrawRect(new Rect(cell.x, cell.y, cell.width * Mathf.Clamp01(share), cell.height), c);
            }
            GUI.Label(cell, (share * 100f).ToString("0.#", CultureInfo.InvariantCulture) + "%", _right);
        }

        private string NoteFor(FuelItemRow row, float feed)
        {
            if (!row.Burns) return "never burns; blocks a pouch";
            if (row.IsCorpse) return $"body ×{FuelCatalog.FullBodyPieces} pieces = {FuelCatalog.F(feed)}";
            if (row.IsMeatSource) return "per piece";
            if (row.Pressure <= 0f) return "burns for nothing";
            if (row.Category is FuelCategory.Trash or FuelCategory.Remnant && row.Pressure >= _sparksMin) return "coal sparks";
            return "";
        }

        private Texture IconFor(FuelItemRow row)
        {
            if (_icons.TryGetValue(row.Path, out Texture cached) && cached != null) return cached;

            var asset = AssetDatabase.LoadAssetAtPath<GameObject>(row.Path);
            Texture preview = AssetPreview.GetAssetPreview(asset);
            if (preview == null)
            {
                if (AssetPreview.IsLoadingAssetPreview(asset.GetEntityId())) Repaint();
                return AssetPreview.GetMiniThumbnail(asset);
            }
            _icons[row.Path] = preview;
            return preview;
        }

        private static Color CategoryColor(FuelCategory category) => category switch
        {
            FuelCategory.Coal => new Color(0.35f, 0.45f, 0.6f),
            FuelCategory.Wood => new Color(0.6f, 0.42f, 0.22f),
            FuelCategory.Meat => new Color(0.7f, 0.2f, 0.2f),
            FuelCategory.Remnant => new Color(0.85f, 0.7f, 0.25f),
            FuelCategory.Trash => new Color(0.5f, 0.5f, 0.5f),
            _ => new Color(0.2f, 0.2f, 0.2f),
        };

        private static int Bit(FuelCategory c) => 1 << (int)c;

        private void DrawSplitter(float available)
        {
            Rect r = GUILayoutUtility.GetRect(0f, SplitterHeight, GUILayout.ExpandWidth(true));
            EditorGUI.DrawRect(new Rect(r.x, r.y + 2f, r.width, 1f), new Color(0f, 0f, 0f, 0.4f));
            EditorGUIUtility.AddCursorRect(r, MouseCursor.ResizeVertical);

            Event e = Event.current;
            if (e.type == EventType.MouseDown && r.Contains(e.mousePosition))
            {
                _draggingSplit = true;
                e.Use();
            }
            else if (_draggingSplit && e.type == EventType.MouseDrag)
            {
                _split = Mathf.Clamp(_split + e.delta.y / Mathf.Max(1f, available), 0.15f, 0.85f);
                e.Use();
                Repaint();
            }
            else if (e.type == EventType.MouseUp) _draggingSplit = false;
        }

        // ─── Bulk ───────────────────────────────────────────────────────────

        private int ScopeCount(FuelScope scope) => _rows.Count(r => r.Burns && FuelCatalog.InScope(r, scope, _visibleSet));

        private void DrawBulk()
        {
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                EditorGUILayout.LabelField("Bulk edit (staged until Save; NonCombustible items are never touched)", _bold, H);

                using (new EditorGUILayout.HorizontalScope())
                {
                    string[] scopes =
                    {
                        $"Selected ({ScopeCount(FuelScope.Selected)})",
                        $"Visible ({ScopeCount(FuelScope.Visible)})",
                        $"Real fuel: coal, wood, meat ({ScopeCount(FuelScope.RealFuel)})",
                        $"Not trash: + remnants ({ScopeCount(FuelScope.NotTrash)})",
                        $"All ({ScopeCount(FuelScope.All)})",
                    };
                    _scope = (FuelScope)EditorGUILayout.Popup((int)_scope, scopes, W(210f));

                    string[] modes = { "± percent of current", "± pressure", "= exact pressure" };
                    _mode = (FuelBulkMode)EditorGUILayout.Popup((int)_mode, modes, W(140f));
                    _bulkValue = EditorGUILayout.FloatField(_bulkValue, W(60f), H);
                    GUILayout.Label(_mode == FuelBulkMode.Percent ? "%" : "pressure", W(52f));

                    int roundIndex = Mathf.Max(0, Array.IndexOf(RoundSteps, _roundStep));
                    _roundStep = RoundSteps[EditorGUILayout.Popup(roundIndex, RoundLabels, W(95f))];

                    int count = ScopeCount(_scope);
                    using (new EditorGUI.DisabledScope(count == 0))
                        if (GUILayout.Button($"Apply to {count}", W(90f)))
                            Bulk(_mode, _bulkValue);
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("Quick on scope:", W(95f));
                    foreach (int percent in QuickPercents)
                        if (GUILayout.Button((percent > 0 ? "+" : "") + percent + "%", EditorStyles.miniButton, W(46f)))
                            Bulk(FuelBulkMode.Percent, percent);

                    using (new EditorGUI.DisabledScope(_roundStep <= 0f))
                        if (GUILayout.Button(new GUIContent("Round", "Round the scope to the chosen step"), EditorStyles.miniButton, W(50f)))
                            Bulk(FuelBulkMode.Add, 0f);

                    GUILayout.Space(12f);
                    _linkMeat = GUILayout.Toggle(_linkMeat, new GUIContent("Link meat", "Editing one meat source edits all: a body pays pieces × the loose piece's value."));
                    GUILayout.FlexibleSpace();
                }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.Label("Select:", W(95f));
                    if (GUILayout.Button("Visible", EditorStyles.miniButtonLeft)) SetSelection(r => _visibleSet.Contains(r) || r.Selected);
                    if (GUILayout.Button("None", EditorStyles.miniButtonMid)) SetSelection(_ => false);
                    if (GUILayout.Button("Invert visible", EditorStyles.miniButtonMid)) SetSelection(r => _visibleSet.Contains(r) ? !r.Selected : r.Selected);
                    if (GUILayout.Button("Unsaved", EditorStyles.miniButtonMid)) SetSelection(r => r.IsDirty);
                    if (EditorGUILayout.DropdownButton(new GUIContent("Category"), FocusType.Passive, EditorStyles.miniButtonRight))
                    {
                        var menu = new GenericMenu();
                        foreach (FuelCategory c in Enum.GetValues(typeof(FuelCategory)))
                        {
                            FuelCategory captured = c;
                            menu.AddItem(new GUIContent(c.ToString()), false, () => SetSelection(r => r.Category == captured));
                        }
                        menu.ShowAsContext();
                    }

                    GUILayout.Space(12f);
                    using (new EditorGUI.DisabledScope(_rows.All(r => !r.Selected)))
                    {
                        if (EditorGUILayout.DropdownButton(new GUIContent("Set category of selected"), FocusType.Passive, EditorStyles.miniPullDown))
                        {
                            var menu = new GenericMenu();
                            foreach (FuelCategory c in Enum.GetValues(typeof(FuelCategory)))
                            {
                                FuelCategory captured = c;
                                menu.AddItem(new GUIContent(c.ToString()), false, () =>
                                {
                                    foreach (FuelItemRow r in _rows.Where(r => r.Selected)) SetCategory(r, captured);
                                    Repaint();
                                });
                            }
                            menu.ShowAsContext();
                        }
                    }
                    GUILayout.FlexibleSpace();
                }
            }
        }

        private void Bulk(FuelBulkMode mode, float value)
        {
            int changed = FuelCatalog.ApplyBulk(_rows, _scope, _visibleSet, mode, value, _roundStep);
            // Bulk moves every meat source by the same rule, but a scope may hold only some of them.
            if (_linkMeat)
            {
                FuelItemRow meat = _rows.FirstOrDefault(r => r.Category == FuelCategory.Meat && FuelCatalog.InScope(r, _scope, _visibleSet));
                if (meat != null) FuelCatalog.SyncMeat(_rows, meat.Pressure);
            }
            ShowNotification(new GUIContent($"{changed} item(s) changed (unsaved)"), 1f);
        }

        private void SetSelection(Func<FuelItemRow, bool> rule)
        {
            foreach (FuelItemRow r in _rows) r.Selected = rule(r);
            StoreSelection();
        }

        // ─── Train ──────────────────────────────────────────────────────────

        private void DrawTrain()
        {
            _showTrain = EditorGUILayout.BeginFoldoutHeaderGroup(_showTrain, "Train: Locomotive.prefab fuel math (applies at once, undoable)");
            if (_showTrain)
            {
                if (!string.IsNullOrEmpty(_train.Error)) EditorGUILayout.HelpBox(_train.Error, MessageType.Error);

                float labelWidth = EditorGUIUtility.labelWidth;
                EditorGUIUtility.labelWidth = S(190f);
                using (new EditorGUILayout.HorizontalScope())
                {
                    DrawTrainColumn(FuelTrainSettings.Target.Pressure, "Boiler", 0, 6);
                    DrawTrainColumn(FuelTrainSettings.Target.Pressure, "Boiler (more)", 6, 12);
                    using (new EditorGUILayout.VerticalScope(GUILayout.MinWidth(280f)))
                    {
                        DrawTrainGroup(FuelTrainSettings.Target.Motion, "Motion");
                        DrawTrainGroup(FuelTrainSettings.Target.Station, "Schedule & stations");
                        DrawTrainGroup(FuelTrainSettings.Target.Furnace, "Furnace look");
                    }
                }
                EditorGUIUtility.labelWidth = labelWidth;

                EditorGUILayout.LabelField($"Lever notches STOP / SLOW / MEDIUM / MAX: {string.Join(" / ", _train.NotchThrottles.Select(FuelCatalog.F))} (ThrottleLever)", EditorStyles.miniLabel, H);
                DrawLegs();
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawTrainColumn(FuelTrainSettings.Target target, string title, int from, int to)
        {
            using (new EditorGUILayout.VerticalScope(GUILayout.MinWidth(280f)))
            {
                EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel, H);
                FuelTrainSettings.Field[] fields = FuelTrainSettings.Fields.Where(f => f.Target == target).ToArray();
                for (int i = from; i < Mathf.Min(to, fields.Length); i++) DrawTrainField(fields[i]);
            }
        }

        private void DrawTrainGroup(FuelTrainSettings.Target target, string title)
        {
            EditorGUILayout.LabelField(title, EditorStyles.miniBoldLabel, H);
            foreach (FuelTrainSettings.Field field in FuelTrainSettings.Fields.Where(f => f.Target == target)) DrawTrainField(field);
        }

        private void DrawTrainField(FuelTrainSettings.Field field)
        {
            SerializedProperty p = _train.Find(field);
            if (p == null)
            {
                EditorGUILayout.LabelField(field.Label, "missing", H);
                return;
            }

            // A plain field, not PropertyField: that would also draw the source class's [Header]s and [Range] sliders.
            EditorGUI.BeginChangeCheck();
            float value = EditorGUILayout.FloatField(new GUIContent(field.Label, $"{field.Help}\n{field.Key}"), p.floatValue, W(270f), H);
            if (!EditorGUI.EndChangeCheck()) return;

            p.floatValue = Mathf.Max(0f, value);
            p.serializedObject.ApplyModifiedProperties();
            AssetDatabase.SaveAssetIfDirty(p.serializedObject.targetObject);
        }

        private void DrawLegs()
        {
            EditorGUILayout.LabelField($"Leg schedule: {_inputs.LegsSource}", EditorStyles.miniBoldLabel, H);
            if (_train.Railroad != null)
            {
                EditorGUI.BeginChangeCheck();
                EditorGUILayout.PropertyField(_train.Railroad.FindProperty("_legs"), new GUIContent("Legs (RailroadGenerator)"), true);
                if (EditorGUI.EndChangeCheck()) _train.Railroad.ApplyModifiedProperties();
                return;
            }

            LegSchedule l = _inputs.Legs;
            EditorGUILayout.LabelField($"tutorial {FuelCatalog.F(l.TutorialMeters)} m · legs 1+ from RouteDifficulty.asset · " +
                                       $"jitter ±{FuelCatalog.F(l.JitterMeters)} · clamp {FuelCatalog.F(l.MinMeters)}–{FuelCatalog.F(l.MaxMeters)} m", H);
            if (GUILayout.Button("Open Game.unity additively to edit the legs", W(300f)))
            {
                EditorSceneManager.OpenScene(FuelTrainSettings.GameScenePath, OpenSceneMode.Additive);
                _train = FuelTrainSettings.Load();
            }
        }

        // ─── Stats ──────────────────────────────────────────────────────────

        private void DrawStats()
        {
            _showStats = EditorGUILayout.BeginFoldoutHeaderGroup(_showStats, $"Leg estimate in {_reference} (includes unsaved edits)");
            if (_showStats)
            {
                DrawAssumptions();
                DrawProfiles();
                DrawLegTable();
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }

        private void DrawAssumptions()
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                float cruise = _assumptions.EffectiveCruise(_inputs);
                EditorGUIUtility.labelWidth = S(110f);
                float picked = EditorGUILayout.Slider(new GUIContent("Cruise pressure", "Gauge kept while cruising. Below nominal the train is slower and pays more per meter."),
                    cruise, 1f, Mathf.Max(1f, _inputs.MaxPressure), W(380f), H);
                if (!Mathf.Approximately(picked, cruise)) _assumptions.CruisePressure = picked;
                if (GUILayout.Button(new GUIContent("Nominal", $"Use the prefab's nominal pressure ({FuelCatalog.F(_inputs.NominalPressure)})"), EditorStyles.miniButton, W(60f)))
                    _assumptions.CruisePressure = 0f;

                _assumptions.MaxShare = EditorGUILayout.Slider(new GUIContent("MAX share", "Share of the cruise distance at MAX"), _assumptions.MaxShare, 0f, 1f, W(340f), H);
                EditorGUIUtility.labelWidth = 0f;
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUIUtility.labelWidth = S(110f);
                _assumptions.StationOverheadMeters = Mathf.Max(0f, EditorGUILayout.FloatField(
                    new GUIContent("Station overhead m", "Meters per leg the station autopilot drives with the boiler on hold (one 200 m station tile + arrival trigger)."),
                    _assumptions.StationOverheadMeters, W(200f), H));
                _assumptions.LegCount = EditorGUILayout.IntSlider(new GUIContent("Legs"), _assumptions.LegCount, 1, 20, W(300f), H);
                EditorGUIUtility.labelWidth = 0f;
                if (GUILayout.Button("Reset assumptions", EditorStyles.miniButton, W(130f))) _assumptions = FuelAssumptions.Default;
            }
        }

        private void DrawProfiles()
        {
            Cells(true, ("Lever", 70f), ("Speed m/s", 70f), ("Drain /s", 62f), ("Pressure /km", 84f), ($"{_reference} /km", 96f), ($"1 {_reference} lasts", 110f), ("Full gauge lasts", 140f));
            foreach ((string name, ThrottleProfile p) in new[] { ("MEDIUM", _medium), ("MAX", _max) })
            {
                Cells(false, (name, 70f), (FuelCatalog.F(R(p.Speed)), 70f), (FuelCatalog.F(R(p.Drain)), 62f), (FuelCatalog.F(R(p.FuelPerMeter * 1000f)), 84f),
                    (FuelCatalog.F(R(p.FuelPerMeter * 1000f / _refPressure)), 96f),
                    ($"{FuelCatalog.F(R(_refPressure / p.Drain))} s, {FuelCatalog.F(Mathf.Round(_refPressure / p.FuelPerMeter))} m", 110f),
                    ($"{FuelCatalog.F(Mathf.Round(_inputs.MaxPressure / p.Drain))} s, {FuelCatalog.F(Mathf.Round(_inputs.MaxPressure / p.FuelPerMeter))} m", 140f));
            }
            EditorGUILayout.Space(4f);
        }

        private void DrawLegTable()
        {
            List<LegEstimate> legs = FuelLegEstimator.Estimate(_inputs, _assumptions);
            Cells(true, ("Leg", 64f), ("Meters", 90f), ("Schedule s", 72f), ("MEDIUM", 64f), ("MAX", 64f), ("Mix", 64f), ("Feed (mix)", 72f), ("Mix time s", 72f), ("Slack s", 64f));
            float total = 0f;
            foreach (LegEstimate e in legs)
            {
                total += e.MixFeed;
                string meters = e.Jitter > 0f ? $"{FuelCatalog.F(e.Meters)} ±{FuelCatalog.F(e.Jitter)}" : FuelCatalog.F(e.Meters);
                Color previous = GUI.contentColor;
                if (e.MixSlackSeconds < 0f) GUI.contentColor = new Color(1f, 0.45f, 0.4f);
                Cells(false, ($"S{e.Index} → S{e.Index + 1}", 64f), (meters, 90f), (FuelCatalog.F(Mathf.Round(e.ScheduleSeconds)), 72f),
                    (U(e.MediumFuel), 64f), (U(e.MaxFuel), 64f), (U(e.MixFuel), 64f), (U(e.MixFeed), 72f),
                    (FuelCatalog.F(Mathf.Round(e.MixSeconds)), 72f), (FuelCatalog.F(Mathf.Round(e.MixSlackSeconds)), 64f));
                GUI.contentColor = previous;
            }

            // GUILayout.Label wraps to as many lines as it needs; LabelField is one fixed line.
            GUILayout.Label(
                $"Total feed for {legs.Count} legs at the mix: {U(total)} {_reference} ({FuelCatalog.F(Mathf.Round(total))} pressure). " +
                "Leg 0 also pays raising the boiler from the starting pressure to cruise; later legs inherit the boiler (stations hold it). " +
                "Cold start, horn, overfeed and stops are ignored.", _mini);

            // The same leg in every fuel the crew can actually find.
            LegEstimate shown = legs.Count > 1 ? legs[1] : legs[0];
            IEnumerable<string> parts = _rows
                .Where(r => r.Category is not (FuelCategory.Trash or FuelCategory.NonCombustible) && FuelCatalog.MaxFeed(r) > 0f)
                .OrderBy(r => r.Category).ThenByDescending(FuelCatalog.MaxFeed)
                .Select(r => $"{FuelCatalog.F(R(shown.MixFeed / FuelCatalog.MaxFeed(r)))} {r.Name}{(r.IsCorpse ? " (whole)" : "")}");
            GUILayout.Label($"S{shown.Index} → S{shown.Index + 1} at the mix = " + string.Join(" = ", parts), _mini);
        }

        private string U(float pressure) => FuelCatalog.F(R(pressure / _refPressure));

        private static float R(float v) => Mathf.Round(v * 10f) / 10f;

        private void Cells(bool header, params (string text, float width)[] cells)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                foreach ((string text, float width) in cells)
                    GUILayout.Label(text, header ? EditorStyles.miniBoldLabel : EditorStyles.label, W(width));
                GUILayout.FlexibleSpace();
            }
        }

        // ─── Checks ─────────────────────────────────────────────────────────

        private void DrawChecks()
        {
            List<string> issues = FuelCatalog.Validate(_rows, _inputs);
            _showChecks = EditorGUILayout.BeginFoldoutHeaderGroup(_showChecks, issues.Count == 0 ? "Checks: no issues" : $"Checks: {issues.Count} issue(s)");
            if (_showChecks)
            {
                if (issues.Count == 0) EditorGUILayout.HelpBox("No issues.", MessageType.Info);
                foreach (string issue in issues) EditorGUILayout.HelpBox(issue, MessageType.Warning);
            }
            EditorGUILayout.EndFoldoutHeaderGroup();
        }
    }
}
