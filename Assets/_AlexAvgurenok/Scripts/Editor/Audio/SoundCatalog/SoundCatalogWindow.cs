using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Avgurenok.Editor
{
    /// <summary>
    /// Sound catalog: every SFXType/UISoundType/MusicType member by group, each one's AudioLibrary clip
    /// (editable here) and preview. To add, drop clips, set name and group, press one button: the enum is
    /// regenerated and the clips bind to AudioLibrary after compilation. Renaming a member also rewrites code
    /// references; values are never touched. The Audit toggle scans scenes/prefabs/SOs for direct clips, unused clips
    /// and dead library entries (SoundUsageAudit); the Music tab also lists the Music Pool.
    /// </summary>
    [NoAutoStaticsCleanup]
    public sealed class SoundCatalogWindow : EditorWindow
    {
        private const string MENU = "IRON MAW/Audio/Sound Catalog";

        [SerializeField] private int _tab;
        [SerializeField] private string _search = "";
        [SerializeField] private bool _onlyMissing;
        [SerializeField] private List<string> _collapsed = new();

        [SerializeField] private List<AudioClip> _newClips = new();
        [SerializeField] private string _newName = "";
        [SerializeField] private string _newGroup = "";
        [SerializeField] private bool _groupEditedByHand;
        [SerializeField] private bool _auditMode;
        [SerializeField] private int _auditView;
        [SerializeField] private bool _showPool = true;

        // Domain reload serializes private window fields too, so anything that must not survive it is NonSerialized.
        [NonSerialized] private Vector2 _scroll;
        [NonSerialized] private Vector2 _newClipsScroll;
        [NonSerialized] private string _error;

        [NonSerialized] private AudioLibrarySO _library;
        [NonSerialized] private Dictionary<int, AudioClip> _clips = new();
        [NonSerialized] private AudioSource _preview;
        [NonSerialized] private TextPrompt _pendingPrompt;
        [NonSerialized] private SoundUsageAudit.Result _audit;
        [NonSerialized] private bool _auditHasDead;
        [NonSerialized] private Vector2 _auditScroll;
        private static readonly string[] AuditViews = { "Direct clips", "Unused clips", "Dead library entries" };

        private SoundEnumDefinition Def => SoundEnumDefinition.All[Mathf.Clamp(_tab, 0, SoundEnumDefinition.All.Length - 1)];

        [MenuItem(MENU)]
        public static void Open() => GetWindow<SoundCatalogWindow>("Sound Catalog").Show();

        private void OnEnable()
        {
            titleContent = new GUIContent("Sound Catalog", EditorGUIUtility.IconContent("AudioSource Icon").image);
            minSize = new Vector2(520f, 400f);
        }

        private void OnDisable()
        {
            if (_preview != null) DestroyImmediate(_preview.gameObject);
        }

        // Closing the window, not a domain reload, compiles the batched edits.
        private void OnDestroy() => SoundEnumCodeGenerator.CompileNow();

        private void Update()
        {
            // Keep repainting during the post-write compile so the waiting banner clears itself.
            if (SoundEnumCodeGenerator.IsBusy || (_preview != null && _preview.isPlaying)) Repaint();
        }

        private void OnGUI()
        {
            if (_library == null) _library = SoundLibraryAccess.FindLibrary();
            if (Event.current.type == EventType.Layout) _clips = SoundLibraryAccess.ReadClips(_library, Def);

            DrawToolbar();

            if (_library == null)
            {
                EditorGUILayout.HelpBox("AudioLibrarySO not found in the project; there is nowhere to store clips.", MessageType.Error);
                return;
            }

            if (_auditMode)
            {
                DrawAudit();
                return;
            }

            DrawStatus();
            if (Def == SoundEnumDefinition.Music) DrawMusicPool();

            using (new EditorGUI.DisabledScope(SoundEnumCodeGenerator.IsBusy))
            {
                _scroll = EditorGUILayout.BeginScrollView(_scroll);
                DrawEntries();
                EditorGUILayout.EndScrollView();

                DrawAddPanel();
            }

            ShowPendingPrompt();
        }

        private void DrawToolbar()
        {
            using (new EditorGUILayout.HorizontalScope(EditorStyles.toolbar))
            {
                int tab = GUILayout.Toolbar(_tab, SoundEnumDefinition.All.Select(d => d.Label).ToArray(), EditorStyles.toolbarButton, GUILayout.Width(210f));
                if (tab != _tab) { _tab = tab; _error = null; }

                GUILayout.Space(8f);
                _onlyMissing = GUILayout.Toggle(_onlyMissing, "Missing clip only", EditorStyles.toolbarButton, GUILayout.Width(120f));
                _auditMode = GUILayout.Toggle(_auditMode, new GUIContent("Usage audit",
                    "Direct clips (AudioSource/fields), unused clips, dead library entries."), EditorStyles.toolbarButton, GUILayout.Width(90f));
                GUILayout.FlexibleSpace();
                _search = GUILayout.TextField(_search, EditorStyles.toolbarSearchField, GUILayout.MinWidth(140f), GUILayout.MaxWidth(260f));
            }
        }

        private void DrawStatus()
        {
            var entries = Def.Entries;
            int missing = entries.Count(e => IsPlayable(e) && !HasClip(e));
            int orphans = _clips.Keys.Count(v => Def.Find(v) == null);

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUILayout.ObjectField(_library, typeof(AudioLibrarySO), false, GUILayout.Width(200f));
                string text = $"{Def.EnumType.Name}: {entries.Count} · missing clip: {missing}";
                if (orphans > 0) text += $" · library entries with unknown values: {orphans}";
                GUILayout.Label(text, EditorStyles.miniLabel);
            }

            if (SoundEnumCodeGenerator.IsBusy)
                EditorGUILayout.HelpBox("Unity is compiling the new enum. Clips will bind automatically afterwards.", MessageType.Info);
            else if (SoundEnumCodeGenerator.HasUncompiled)
            {
                using (new EditorGUILayout.HorizontalScope(EditorStyles.helpBox))
                {
                    GUILayout.Label("Edits are written but not compiled. Compiles on this button, on closing the window or on Play.", EditorStyles.wordWrappedMiniLabel);
                    // Refresh must not run mid-OnGUI layout.
                    if (GUILayout.Button("Compile", GUILayout.Width(80f), GUILayout.Height(24f)))
                        EditorApplication.delayCall += SoundEnumCodeGenerator.CompileNow;
                }
            }
            else if (SoundEnumCodeGenerator.PendingCount > 0)
                EditorGUILayout.HelpBox($"{SoundEnumCodeGenerator.PendingCount} clip(s) are waiting for a successful compile to bind to AudioLibrary.", MessageType.Warning);

            if (!string.IsNullOrEmpty(_error)) EditorGUILayout.HelpBox(_error, MessageType.Error);
        }

        // ---------- Music Pool ----------

        private void DrawMusicPool()
        {
            var pool = _library.MusicTracks;
            _showPool = EditorGUILayout.Foldout(_showPool, $"Music Pool: {pool.Count} tracks (random station music, not enum-bound)", true);
            if (!_showPool) return;
            using (new EditorGUILayout.VerticalScope(EditorStyles.helpBox))
            {
                GUILayout.Label("StationMusicScheduler plays a random pool track at stations (AudioManager.PlayRandomPoolMusic). " +
                                "Pool tracks are Addressable (downloaded on demand): add or remove clips in Audio/Music/Gameready, then run " +
                                "IRON MAW/Audio/Setup Music Addressables. " +
                                "MusicType entries below are separate fixed tracks (AudioManager.PlayMusic: MainMenu, Game); a missing clip there means silence.",
                                EditorStyles.wordWrappedMiniLabel);
                for (int i = 0; i < pool.Count; i++)
                {
                    var clip = pool[i]?.editorAsset;
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        if (GUILayout.Button("▶", EditorStyles.miniButton, GUILayout.Width(24f)) && clip != null) PlayPreview(clip);
                        EditorGUILayout.ObjectField(clip, typeof(AudioClip), false);
                        GUILayout.Label(clip != null ? $"{clip.length / 60f:0.0} min" : "empty", EditorStyles.miniLabel, GUILayout.Width(60f));
                    }
                }
                if (GUILayout.Button("Edit pool in the AudioLibrary inspector", EditorStyles.miniButton)) Selection.activeObject = _library;
            }
        }

        // ---------- Usage audit ----------

        private void DrawAudit()
        {
            EditorGUILayout.HelpBox(
                $"Scans every scene, prefab and ScriptableObject under {SoundUsageAudit.Root} (Obsolete and Editor folders do not count) " +
                "plus AudioLibrary (SFX/UI/Music lists and the Music Pool). Sizes are imported sizes for the active build target " +
                $"({AudioImportTool.ActiveTargetLabel()}).", MessageType.None);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Direct clips", "Clips put straight into an AudioSource or an AudioClip field, bypassing AudioLibrary."), GUILayout.Height(24f)))
                    RunAudit(0, dead: false);
                if (GUILayout.Button(new GUIContent("Unused clips", "Clips under the project folder nothing references: free to bind to a new type or delete."), GUILayout.Height(24f)))
                    RunAudit(1, dead: false);
                if (GUILayout.Button(new GUIContent("Dead library entries", "AudioLibrary entries whose type no code and no serialized field uses. Opens scenes additively; takes a while."), GUILayout.Height(24f)))
                    RunAudit(2, dead: true);
            }
            if (_audit == null) return;

            var labels = new[]
            {
                $"{AuditViews[0]} ({_audit.Direct.Count})",
                $"{AuditViews[1]} ({_audit.Unused.Count})",
                _auditHasDead ? $"{AuditViews[2]} ({_audit.Dead.Count})" : $"{AuditViews[2]} (not scanned)",
            };
            _auditView = GUILayout.Toolbar(_auditView, labels);
            foreach (var note in _audit.Notes) EditorGUILayout.HelpBox(note, MessageType.Warning);

            _auditScroll = EditorGUILayout.BeginScrollView(_auditScroll);
            switch (_auditView)
            {
                case 0: DrawDirect(); break;
                case 1: DrawUnused(); break;
                default: DrawDead(); break;
            }
            EditorGUILayout.EndScrollView();
        }

        private void RunAudit(int view, bool dead)
        {
            _audit = SoundUsageAudit.ScanClips(_library);
            _auditHasDead = false;
            if (dead)
            {
                SoundUsageAudit.ScanDeadEntries(_library, _audit);
                _auditHasDead = true;
            }
            _auditView = view;
            _auditScroll = Vector2.zero;
            GUIUtility.ExitGUI();
        }

        private static string Mb(IEnumerable<int> bytes) => $"{bytes.Sum(b => (long)Math.Max(0, b)) / 1048576f:0.00} MB";

        private static void ClipLine(string path, int bytes, float seconds, string flags)
        {
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label(bytes >= 0 ? $"{bytes / 1024f:0} KB" : "?", EditorStyles.miniBoldLabel, GUILayout.Width(60f));
                GUILayout.Label($"{seconds:0.0} s", EditorStyles.miniLabel, GUILayout.Width(48f));
                if (GUILayout.Button(path.Substring(SoundUsageAudit.Root.Length + 1), EditorStyles.linkLabel))
                    EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(path));
                if (flags.Length > 0) GUILayout.Label(flags, EditorStyles.miniLabel, GUILayout.ExpandWidth(false));
                GUILayout.FlexibleSpace();
            }
        }

        private void DrawDirect()
        {
            var rows = _audit.Direct;
            GUILayout.Label($"{rows.Count} clips referenced directly, {Mb(rows.Select(r => r.Bytes))}. To move one to AudioLibrary: bind it to a type, " +
                            "play that type from code, then clear the field.", EditorStyles.wordWrappedMiniLabel);
            foreach (var r in rows)
            {
                ClipLine(r.ClipPath, r.Bytes, r.Seconds, (r.InBuild ? "[build] " : "[not in build] ") + (r.InLibrary ? "[also in library]" : ""));
                foreach (var h in r.Holders)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        GUILayout.Space(116f);
                        if (GUILayout.Button("← " + h, EditorStyles.miniLabel))
                        {
                            string holder = SoundUsageAudit.Root + "/" + h.Split(new[] { ": ", " (" }, StringSplitOptions.None)[0];
                            EditorGUIUtility.PingObject(AssetDatabase.LoadMainAssetAtPath(holder));
                        }
                    }
                }
            }
        }

        private void DrawUnused()
        {
            var rows = _audit.Unused;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{rows.Count} clips nobody references, {Mb(rows.Select(r => r.Bytes))}. '+' adds a clip to the Add panel to bind it to a new type.",
                                EditorStyles.wordWrappedMiniLabel);
                if (GUILayout.Button("Select all", EditorStyles.miniButton, GUILayout.Width(70f)))
                    Selection.objects = rows.Select(r => AssetDatabase.LoadMainAssetAtPath(r.ClipPath)).ToArray();
            }
            foreach (var r in rows)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("▶", EditorStyles.miniButton, GUILayout.Width(24f)))
                        PlayPreview(AssetDatabase.LoadAssetAtPath<AudioClip>(r.ClipPath));
                    if (GUILayout.Button(new GUIContent("+", "Add to the Add panel (Sound Catalog, current tab)."), EditorStyles.miniButton, GUILayout.Width(22f)))
                    {
                        var clip = AssetDatabase.LoadAssetAtPath<AudioClip>(r.ClipPath);
                        if (clip != null && !_newClips.Contains(clip)) _newClips.Add(clip);
                        ShowNotification(new GUIContent($"Added to the Add panel ({_newClips.Count}); turn Usage audit off to bind"));
                    }
                    ClipLine(r.ClipPath, r.Bytes, r.Seconds, r.InBuild ? "[IN BUILD: held from outside the project folder]" : "");
                }
            }
        }

        private void DrawDead()
        {
            if (!_auditHasDead)
            {
                GUILayout.Label("Press 'Dead library entries' to scan code and serialized data.", EditorStyles.wordWrappedMiniLabel);
                return;
            }
            var rows = _audit.Dead;
            using (new EditorGUILayout.HorizontalScope())
            {
                GUILayout.Label($"{rows.Count} entries no code or serialized field uses, {Mb(rows.Where(r => !r.ClipStillUsed).Select(r => r.Bytes))} would leave the build " +
                                "(clips marked 'still used' stay: something else holds them). Enum members stay; values are never reused.",
                                EditorStyles.wordWrappedMiniLabel);
                using (new EditorGUI.DisabledScope(rows.Count == 0))
                {
                    if (GUILayout.Button("Remove all", GUILayout.Width(90f)) &&
                        EditorUtility.DisplayDialog("Sound Catalog", $"Remove {rows.Count} entries from {_library.name}?", "Remove", "Cancel"))
                    {
                        foreach (var g in rows.GroupBy(r => r.Def))
                            SoundUsageAudit.RemoveEntries(_library, g.Key, g.Select(r => r.Value).ToList());
                        RunAudit(2, dead: true);
                    }
                }
            }
            foreach (var r in rows)
            {
                using (new EditorGUILayout.HorizontalScope())
                {
                    if (GUILayout.Button("Remove", EditorStyles.miniButton, GUILayout.Width(56f)))
                    {
                        SoundUsageAudit.RemoveEntries(_library, r.Def, new[] { r.Value });
                        _audit.Dead.Remove(r);
                        GUIUtility.ExitGUI();
                    }
                    GUILayout.Label($"{r.Def.EnumType.Name}.{r.Name}", EditorStyles.miniBoldLabel, GUILayout.Width(260f));
                    if (r.ClipPath.Length > 0) ClipLine(r.ClipPath, r.Bytes, 0f, r.ClipStillUsed ? "(clip still used elsewhere)" : "");
                    else GUILayout.Label("(no clip)", EditorStyles.miniLabel);
                }
            }
        }

        private void DrawEntries()
        {
            string search = _search.Trim();
            var visible = Def.Entries.Where(e =>
                (!_onlyMissing || (IsPlayable(e) && !HasClip(e))) &&
                (search.Length == 0 ||
                 e.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0 ||
                 e.Group.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0));

            foreach (var group in visible.GroupBy(e => e.Group))
            {
                string title = group.Key.Length > 0 ? group.Key : "(root)";
                int missing = group.Count(e => IsPlayable(e) && !HasClip(e));
                string label = $"{title}   ({group.Count()}{(missing > 0 ? $", missing clip {missing}" : "")})";

                bool open = !_collapsed.Contains(group.Key) || search.Length > 0;
                Rect header = EditorGUILayout.GetControlRect();
                bool newOpen = EditorGUI.Foldout(header, open, label, true, EditorStyles.foldoutHeader);
                if (search.Length == 0 && newOpen != open)
                {
                    if (newOpen) _collapsed.Remove(group.Key); else _collapsed.Add(group.Key);
                }

                if (group.Key.Length > 0 && Event.current.type == EventType.ContextClick && header.Contains(Event.current.mousePosition))
                {
                    ShowGroupMenu(group.Key);
                    Event.current.Use();
                }

                if (!newOpen) continue;
                EditorGUI.indentLevel++;
                foreach (var entry in group) DrawEntry(entry);
                EditorGUI.indentLevel--;
            }
        }

        private void DrawEntry(SoundEnumEntry entry)
        {
            Rect row = EditorGUILayout.GetControlRect();
            row = EditorGUI.IndentedRect(row);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;

            _clips.TryGetValue(entry.Value, out var clip);

            var play = new Rect(row.x, row.y, 22f, row.height);
            var menu = new Rect(row.xMax - 20f, row.y, 20f, row.height);
            var clipRect = new Rect(row.xMax - 20f - 4f - Mathf.Min(260f, row.width * 0.45f), row.y, Mathf.Min(260f, row.width * 0.45f), row.height);
            var value = new Rect(clipRect.x - 44f, row.y, 40f, row.height);
            var name = new Rect(play.xMax + 4f, row.y, value.x - play.xMax - 8f, row.height);

            using (new EditorGUI.DisabledScope(clip == null))
            {
                if (GUI.Button(play, EditorGUIUtility.IconContent("PlayButton"), EditorStyles.iconButton)) PlayPreview(clip);
            }

            var nameStyle = IsPlayable(entry) && clip == null ? MissingStyle : EditorStyles.label;
            EditorGUI.LabelField(name, new GUIContent(entry.Name, SoundEnumDrawer.Tooltip(entry)), nameStyle);
            EditorGUI.LabelField(value, entry.Value.ToString(), EditorStyles.centeredGreyMiniLabel);

            if (IsPlayable(entry))
            {
                EditorGUI.BeginChangeCheck();
                var newClip = (AudioClip)EditorGUI.ObjectField(clipRect, clip, typeof(AudioClip), false);
                if (EditorGUI.EndChangeCheck())
                {
                    SoundLibraryAccess.SetClips(_library, Def, new[] { (entry.Value, newClip) });
                    _clips[entry.Value] = newClip;
                }
            }

            if (GUI.Button(menu, EditorGUIUtility.IconContent("_Menu"), EditorStyles.iconButton)) ShowEntryMenu(entry);

            EditorGUI.indentLevel = indent;
        }

        private static GUIStyle s_missingStyleCache;
        private static GUIStyle MissingStyle => s_missingStyleCache ??= new GUIStyle(EditorStyles.label)
        {
            normal = { textColor = new Color(1f, 0.55f, 0.35f) },
        };

        private bool HasClip(SoundEnumEntry e) => _clips.TryGetValue(e.Value, out var c) && c != null;

        /// <summary>None marks "no sound" and needs no clip.</summary>
        private static bool IsPlayable(SoundEnumEntry e) => e.Name != "None";

        private void ShowEntryMenu(SoundEnumEntry entry)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Rename…"), false, () => Prompt("New name (code references will be rewritten)", entry.Name, name =>
            {
                name = name.Trim();
                if (name == entry.Name) return;
                Apply(e => { if (e.Name == entry.Name) e.Name = name; }, new Dictionary<string, string> { [entry.Name] = name });
            }));
            menu.AddItem(new GUIContent("Move to group…"), false, () => Prompt("Group, separated by /", entry.Group, group =>
                Apply(e => { if (e.Name == entry.Name) e.Group = SoundEnumDefinition.NormalizeGroup(group); })));
            menu.AddItem(new GUIContent("Note…"), false, () => Prompt("Note (inspector tooltip)", entry.Note ?? "", note =>
                Apply(e => { if (e.Name == entry.Name) e.Note = note.Trim(); })));
            menu.AddSeparator("");
            menu.AddItem(new GUIContent($"Copy '{Def.EnumType.Name}.{entry.Name}'"), false,
                () => EditorGUIUtility.systemCopyBuffer = $"{Def.EnumType.Name}.{entry.Name}");
            if (_clips.TryGetValue(entry.Value, out var clip) && clip != null)
                menu.AddItem(new GUIContent("Ping clip in Project"), false, () => EditorGUIUtility.PingObject(clip));
            menu.ShowAsContext();
        }

        private void ShowGroupMenu(string group)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("Rename group…"), false, () => Prompt("New group path (subgroups move too)", group, renamed =>
            {
                renamed = SoundEnumDefinition.NormalizeGroup(renamed);
                Apply(e =>
                {
                    if (e.Group == group) e.Group = renamed;
                    else if (e.Group.StartsWith(group + "/", StringComparison.Ordinal)) e.Group = renamed + e.Group.Substring(group.Length);
                });
            }));
            menu.AddItem(new GUIContent("Add sounds to this group"), false, () => { _newGroup = group; _groupEditedByHand = true; });
            menu.ShowAsContext();
        }

        private void Apply(Action<SoundEnumEntry> edit, IReadOnlyDictionary<string, string> renames = null)
        {
            var entries = Def.Entries.Select(e => e.Clone()).ToList();
            entries.ForEach(edit);
            _error = SoundEnumCodeGenerator.Commit(Def, entries, renames);
            Repaint();
        }

        private void Prompt(string title, string value, Action<string> onOk)
        {
            // PopupWindow.Show needs the window's GUI context and GenericMenu callbacks arrive outside OnGUI, so show it next repaint.
            _pendingPrompt = new TextPrompt(title, value, onOk);
            Repaint();
        }

        private void ShowPendingPrompt()
        {
            if (_pendingPrompt == null || Event.current.type != EventType.Repaint) return;
            var prompt = _pendingPrompt;
            _pendingPrompt = null;
            PopupWindow.Show(new Rect(position.width * 0.5f - 160f, 40f, 0f, 0f), prompt);
        }

        private void DrawAddPanel()
        {
            EditorGUILayout.Space(4f);
            using var box = new EditorGUILayout.VerticalScope(EditorStyles.helpBox);
            GUILayout.Label($"Add sounds to {Def.EnumType.Name}", EditorStyles.boldLabel);

            DrawDropZone();

            if (_newClips.Count > 0)
            {
                _newClipsScroll = EditorGUILayout.BeginScrollView(_newClipsScroll, GUILayout.MaxHeight(90f));
                for (int i = 0; i < _newClips.Count; i++)
                {
                    using (new EditorGUILayout.HorizontalScope())
                    {
                        _newClips[i] = (AudioClip)EditorGUILayout.ObjectField(_newClips[i], typeof(AudioClip), false);
                        if (GUILayout.Button("✕", GUILayout.Width(22f))) { _newClips.RemoveAt(i); GUIUtility.ExitGUI(); }
                    }
                }
                EditorGUILayout.EndScrollView();
            }

            EditorGUI.BeginChangeCheck();
            _newName = EditorGUILayout.TextField(new GUIContent("Name", "No trailing digit: the index 0, 1, 2… is appended automatically and continues existing ones."), _newName);
            if (EditorGUI.EndChangeCheck() && !_groupEditedByHand) _newGroup = GuessGroup(_newName.Trim());

            using (new EditorGUILayout.HorizontalScope())
            {
                EditorGUI.BeginChangeCheck();
                _newGroup = EditorGUILayout.TextField(new GUIContent("Group", "Path separated by /, e.g. Monsters/MeatDog. New groups are created automatically."), _newGroup);
                if (EditorGUI.EndChangeCheck()) _groupEditedByHand = true;

                if (GUILayout.Button("▾", GUILayout.Width(22f))) ShowGroupPicker();
            }

            string baseName = _newName.Trim();
            int count = Mathf.Max(1, _newClips.Count(c => c != null));
            string error = string.IsNullOrEmpty(baseName) ? null : SoundEnumCodeGenerator.ValidateName(baseName + "0")
                                                                   ?? SoundEnumCodeGenerator.ValidateGroup(_newGroup);
            if (error != null) EditorGUILayout.HelpBox(error, MessageType.Warning);

            bool ready = baseName.Length > 0 && error == null;
            if (ready)
            {
                int first = SoundEnumCodeGenerator.NextIndex(Def.Entries, baseName);
                int value = Def.Entries.Max(e => e.Value) + 1;
                string names = count == 1 ? $"{baseName}{first}" : $"{baseName}{first} … {baseName}{first + count - 1}";
                string where = SoundEnumDefinition.NormalizeGroup(_newGroup);
                GUILayout.Label($"Will add: {names}  →  {(where.Length > 0 ? where : "(root)")}  ·  values {value}…{value + count - 1}", EditorStyles.miniLabel);
            }

            string buttonText = baseName.Length == 0 ? "Enter a name"
                : _newClips.Count(c => c != null) == 0 ? $"Add '{baseName}' without a clip"
                : $"Add {count} to {Def.EnumType.Name}";
            using (new EditorGUI.DisabledScope(!ready))
            {
                // Commit writes files, which must not happen mid-OnGUI layout.
                if (GUILayout.Button(buttonText, GUILayout.Height(26f))) EditorApplication.delayCall += () => AddNew(baseName);
            }
        }

        private void DrawDropZone()
        {
            Rect zone = GUILayoutUtility.GetRect(0f, 38f, GUILayout.ExpandWidth(true));
            GUI.Box(zone, "Drop audio clips or folders containing them here", EditorStyles.helpBox);

            var evt = Event.current;
            if (!zone.Contains(evt.mousePosition)) return;
            if (evt.type != EventType.DragUpdated && evt.type != EventType.DragPerform) return;

            var clips = CollectClips(DragAndDrop.objectReferences);
            DragAndDrop.visualMode = clips.Count > 0 ? DragAndDropVisualMode.Copy : DragAndDropVisualMode.Rejected;
            if (evt.type == EventType.DragPerform && clips.Count > 0)
            {
                DragAndDrop.AcceptDrag();
                foreach (var c in clips.Where(c => !_newClips.Contains(c))) _newClips.Add(c);
                if (string.IsNullOrWhiteSpace(_newName))
                {
                    _newName = SoundEnumCodeGenerator.SuggestBaseName(_newClips[0].name);
                    if (!_groupEditedByHand) _newGroup = GuessGroup(_newName);
                }
            }
            evt.Use();
        }

        private static List<AudioClip> CollectClips(UnityEngine.Object[] dropped)
        {
            var result = new List<AudioClip>();
            foreach (var obj in dropped)
            {
                if (obj is AudioClip clip) { result.Add(clip); continue; }

                string path = AssetDatabase.GetAssetPath(obj);
                if (!AssetDatabase.IsValidFolder(path)) continue;
                result.AddRange(AssetDatabase.FindAssets("t:AudioClip", new[] { path })
                    .Select(g => AssetDatabase.LoadAssetAtPath<AudioClip>(AssetDatabase.GUIDToAssetPath(g)))
                    .OrderBy(c => c.name, StringComparer.OrdinalIgnoreCase));
            }
            return result;
        }

        /// <summary>If a BaseName{N} family already exists, new variants go into its group.</summary>
        private string GuessGroup(string baseName)
        {
            if (baseName.Length == 0) return _newGroup;
            var regex = new System.Text.RegularExpressions.Regex("^" + System.Text.RegularExpressions.Regex.Escape(baseName) + @"\d+$");
            return Def.Entries.FirstOrDefault(e => regex.IsMatch(e.Name))?.Group ?? _newGroup;
        }

        private void ShowGroupPicker()
        {
            var menu = new GenericMenu();
            foreach (string group in Def.Groups.OrderBy(g => g, StringComparer.Ordinal))
            {
                string g = group;
                menu.AddItem(new GUIContent(g), g == _newGroup, () => { _newGroup = g; _groupEditedByHand = true; });
            }
            menu.ShowAsContext();
        }

        private void AddNew(string baseName)
        {
            var clips = _newClips.Where(c => c != null).ToList();
            int count = Mathf.Max(1, clips.Count);
            int index = SoundEnumCodeGenerator.NextIndex(Def.Entries, baseName);
            int value = Def.Entries.Max(e => e.Value) + 1;
            string group = SoundEnumDefinition.NormalizeGroup(_newGroup);

            var entries = Def.Entries.Select(e => e.Clone()).ToList();
            var bindings = new List<(string, AudioClip)>();
            for (int i = 0; i < count; i++)
            {
                string name = baseName + (index + i);
                entries.Add(new SoundEnumEntry { Name = name, Value = value + i, Group = group });
                if (i < clips.Count) bindings.Add((name, clips[i]));
            }

            _error = SoundEnumCodeGenerator.Commit(Def, entries, newClips: bindings);
            Repaint();
            if (_error != null) return;

            _newClips.Clear();
            _newName = "";
            _groupEditedByHand = false;
            _collapsed.Remove(group);
        }

        private void PlayPreview(AudioClip clip)
        {
            if (_preview == null)
            {
                var go = new GameObject("SoundCatalogPreview") { hideFlags = HideFlags.HideAndDontSave };
                _preview = go.AddComponent<AudioSource>();
                _preview.playOnAwake = false;
                _preview.spatialBlend = 0f;
            }

            if (_preview.isPlaying && _preview.clip == clip) { _preview.Stop(); return; }
            _preview.clip = clip;
            _preview.Play();
        }

        private sealed class TextPrompt : PopupWindowContent
        {
            private readonly string _title;
            private readonly Action<string> _onOk;
            private string _value;
            private bool _focused;

            public TextPrompt(string title, string value, Action<string> onOk)
            {
                _title = title;
                _value = value;
                _onOk = onOk;
            }

            public override Vector2 GetWindowSize() => new(320f, 70f);

            public override void OnGUI(Rect rect)
            {
                bool enter = Event.current.type == EventType.KeyDown &&
                             (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);

                GUILayout.Label(_title, EditorStyles.miniBoldLabel);
                GUI.SetNextControlName("prompt");
                _value = EditorGUILayout.TextField(_value);
                if (!_focused) { EditorGUI.FocusTextInControl("prompt"); _focused = true; }

                using (new EditorGUILayout.HorizontalScope())
                {
                    GUILayout.FlexibleSpace();
                    if (GUILayout.Button("Cancel", GUILayout.Width(70f))) editorWindow.Close();
                    if (GUILayout.Button("OK", GUILayout.Width(70f)) || enter) Confirm();
                }
            }

            private void Confirm()
            {
                string value = _value;
                editorWindow.Close();
                // Commit writes files, which must not happen inside the popup's OnGUI.
                EditorApplication.delayCall += () => _onOk(value);
            }
        }
    }
}
