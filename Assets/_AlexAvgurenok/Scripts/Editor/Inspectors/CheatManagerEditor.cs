using Unity.Scripting.LifecycleManagement;
using Avgurenok.Boot;
using Avgurenok.Boot.Cheats;
using UnityEditor;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Avgurenok.Editor
{
    /// <summary>Cheat buttons in the CheatManager inspector: one section per module, active only in Play Mode.</summary>
    [CustomEditor(typeof(CheatManager))]
    [NoAutoStaticsCleanup]
    public class CheatManagerEditor : UnityEditor.Editor
    {
        private const float ButtonHeight = 24f;

        private static float _warmthAmount = 25f;
        private static int _damageAmount = 25;
        private static float _pressure = 60f;
        private static float _teleportMeters = 50f;
        private static Vector3 _aimPoint;
        private static GameObject _aimTarget;
        private static int _skipLegs = 1;
        private static float _warpMeters = 200f;
        private static float _legFraction = 0.5f;
        private static string _itemName = "CoalBig";
        private static int _itemCount = 1;
        private static string _command = "help";
        private static string _simScript = "face 0 0 | walk 2 | jump | wait 0.5 | shot test";
        private static string _mouseX = "50%";
        private static string _mouseY = "50%";

        public override void OnInspectorGUI()
        {
            var cheats = (CheatManager)target;
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                DrawRestart(cheats.Restart);
                DrawPlayers(cheats.Players);
                DrawWarmth(cheats.Warmth);
                DrawHunter(cheats.Hunter);
                DrawDogs(cheats.Dogs);
                DrawOwl(cheats.Owl);
                DrawTrain(cheats.Train);
                DrawPersecutor(cheats.Persecutor);
                DrawBlockages(cheats.Blockages);
                DrawAnomalies(cheats.Anomalies);
                DrawConditions(cheats.Conditions);
                DrawWeather(cheats.Weather);
                DrawRender(cheats.Render);
                DrawEconomy(cheats.Economy);
                DrawTeleport(cheats.Teleport);
                DrawItems(cheats.Items);
                DrawTime(cheats.Time);
                DrawInput(cheats.Input);
                DrawMouse(cheats.Mouse);
                DrawPaper(cheats.Paper);
                DrawLoc(cheats);
                DrawNet(cheats);
                DrawFpBody(cheats);
                DrawUi(cheats);
                DrawProfile(cheats.Profile);
                DrawMeta(cheats.Meta);
                DrawConsole(cheats);
            }

            EditorGUILayout.Space();
            EditorGUILayout.HelpBox(
                Application.isPlaying ? cheats.Status() : "Available in Play Mode. Almost everything is host-only.",
                MessageType.None);

            if (Application.isPlaying) Repaint();
        }

        private static void DrawRestart(RestartCheats restart)
        {
            Header("Restart (Game scene stays loaded)");
            if (Button("Restart Same Seed")) restart.SameSeed();
            if (Button("Restart New Seed")) restart.NewSeed();
            if (Button("Restart Previous Seed  (" + restart.PreviousSeedText + ")")) restart.PreviousSeed();
            using (new EditorGUILayout.HorizontalScope())
            {
                restart.SeedInput = EditorGUILayout.TextField(restart.SeedInput);
                if (GUILayout.Button("Restart With Seed", GUILayout.Height(18), GUILayout.Width(140))) restart.WithSeed(restart.SeedInput);
            }

            Header("Restart via MainMenu (full reload; seed field above, empty = random)");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Offline Host")) restart.ViaMenu(Avgurenok.API.MenuRestartMode.Offline, restart.SeedInput);
                if (Button("Empty Lobby")) restart.ViaMenu(Avgurenok.API.MenuRestartMode.EmptyLobby, restart.SeedInput);
            }
        }

        private static void DrawInput(InputCheats input)
        {
            Header("Input Simulation (sim.do, '|' between steps)");
            _simScript = EditorGUILayout.TextField(_simScript);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Run Script")) Debug.Log("[Cheats] " + input.Run(_simScript));
                if (Button("Stop")) input.Stop();
                if (Button("Screenshot")) input.Screenshot(null);
            }
        }

        private static void DrawMouse(MouseCheats mouse)
        {
            Header("Mouse (mouse.click / rclick / clicktext / ui)");
            using (new EditorGUILayout.HorizontalScope())
            {
                _mouseX = EditorGUILayout.TextField("X", _mouseX);
                _mouseY = EditorGUILayout.TextField("Y", _mouseY);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Left Click")) Debug.Log("[Cheats] " + mouse.ClickAt(_mouseX, _mouseY, PointerEventData.InputButton.Left));
                if (Button("Right Click")) Debug.Log("[Cheats] " + mouse.ClickAt(_mouseX, _mouseY, PointerEventData.InputButton.Right));
            }
        }

        private static void DrawPlayers(PlayerCheats players)
        {
            Header("Players");
            using (new EditorGUILayout.HorizontalScope())
            {
                _damageAmount = EditorGUILayout.IntField("Damage", _damageAmount);
                if (GUILayout.Button("Damage Local", GUILayout.Height(18), GUILayout.Width(140))) players.DamageLocal(_damageAmount);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                players.God = EditorGUILayout.ToggleLeft("God Mode", players.God);
                players.InfiniteStamina = EditorGUILayout.ToggleLeft("Infinite Stamina", players.InfiniteStamina);
            }
            float speed = EditorGUILayout.Slider("Speed x", players.Speed, 0.1f, 20f);
            if (!Mathf.Approximately(speed, players.Speed)) players.Speed = speed;
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Ghost Local")) players.GhostLocal();
                if (Button("Kill Local")) players.KillLocal();
                if (Button("Kill All")) players.KillAll();
                if (Button("Revive All")) players.ReviveAll();
            }
        }

        private static void DrawWarmth(WarmthCheats warmth)
        {
            Header("Warmth");
            warmth.EternalWarmth = EditorGUILayout.Toggle("Eternal Warmth", warmth.EternalWarmth);
            using (new EditorGUILayout.HorizontalScope())
            {
                _warmthAmount = EditorGUILayout.FloatField("Amount", _warmthAmount);
                if (GUILayout.Button("Lose Local", GUILayout.Height(18), GUILayout.Width(80))) warmth.LoseLocal(_warmthAmount);
                if (GUILayout.Button("Lose All", GUILayout.Height(18), GUILayout.Width(80))) warmth.LoseAll(_warmthAmount);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Warm All")) warmth.WarmAll();
                if (Button("Drain Local To Death")) warmth.DrainLocalToDeath();
                if (Button("Cool Corpses")) warmth.CoolCorpses(_warmthAmount);
            }
        }

        private static void DrawHunter(HunterCheats hunter)
        {
            Header("Hunter");
            hunter.Disabled = !EditorGUILayout.Toggle("Auto Hunts", !hunter.Disabled);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Force Hunt All")) hunter.ForceHuntAll();
                if (Button("Strike Local")) hunter.StrikeLocal();
                if (Button("Strike All")) hunter.StrikeAll();
            }
        }

        private static void DrawDogs(CreatureCheats dogs)
        {
            Header("Dogs");
            dogs.SpawnAlongRouteDisabled = !EditorGUILayout.Toggle("Spawn Along Route", !dogs.SpawnAlongRouteDisabled);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Spawn Herd")) dogs.SpawnHerd();
                if (Button("Panic All")) dogs.PanicAll();
                if (Button("Wound All")) dogs.WoundAll();
                if (Button("Clear")) dogs.ClearAll();
            }
        }

        private static void DrawBlockages(BlockageCheats blockages)
        {
            Header("Track Blockages");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Pile Ahead")) Debug.Log(blockages.Spawn(Avgurenok.Gameplay.TrackBlockageKind.SnowPile));
                if (Button("Wreck Ahead")) Debug.Log(blockages.Spawn(Avgurenok.Gameplay.TrackBlockageKind.Wreck));
                if (Button("Clear All")) Debug.Log(blockages.ClearAll());
            }
        }

        private static void DrawAnomalies(AnomalyCheats anomalies)
        {
            Header("Anomalous Remnants");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Spawn All Types")) Debug.Log(anomalies.SpawnAll());
                if (Button("Clear")) Debug.Log($"cleared {anomalies.ClearAll()}");
                if (Button("Status")) Debug.Log(anomalies.Status());
            }
        }

        private static void DrawConditions(ConditionCheats conditions)
        {
            Header("Leg Conditions");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Reroll")) Debug.Log(conditions.Reroll());
                if (Button("Starfall")) Debug.Log(conditions.Starfall());
                if (Button("Status")) Debug.Log(conditions.Status());
            }
        }

        private static void DrawOwl(OwlCheats owl)
        {
            Header("Owl");
            owl.AutoDisabled = !EditorGUILayout.Toggle("Auto Visits", !owl.AutoDisabled);
            owl.Window = EditorGUILayout.Slider("Window (0 = normal)", owl.Window, 0f, 2f);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Spawn")) owl.Spawn();
                if (Button("Attack Now")) owl.AttackNow();
                if (Button("Leave")) owl.Leave();
                if (Button("Kill")) owl.Kill();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Force Dive")) owl.ForcedAttack = Avgurenok.Gameplay.OwlAttack.Dive;
                if (Button("Force Skim")) owl.ForcedAttack = Avgurenok.Gameplay.OwlAttack.Skim;
                if (Button("Random Kind")) owl.ForcedAttack = null;
            }
        }

        private static void DrawTrain(TrainCheats train)
        {
            Header("Train");
            train.InfiniteFuel = EditorGUILayout.Toggle("Infinite Fuel", train.InfiniteFuel);
            train.SpeedMultiplier = EditorGUILayout.Slider("Speed ×", train.SpeedMultiplier, 0f, 10f);
            using (new EditorGUILayout.HorizontalScope())
            {
                _pressure = EditorGUILayout.FloatField("Pressure", _pressure);
                if (GUILayout.Button("Set", GUILayout.Height(18), GUILayout.Width(80))) train.SetPressure(_pressure);
                if (GUILayout.Button("Fill", GUILayout.Height(18), GUILayout.Width(80))) train.FillBoiler();
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Throttle -1")) train.SetThrottle(-1f);
                if (Button("Throttle 0")) train.SetThrottle(0f);
                if (Button("Throttle +1")) train.SetThrottle(1f);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Pause Timer")) train.PauseTimer(true);
                if (Button("Resume Timer")) train.PauseTimer(false);
            }
            if (Button("Depart Station")) train.Depart();

            using (new EditorGUILayout.HorizontalScope())
            {
                _skipLegs = EditorGUILayout.IntField("Legs", _skipLegs);
                if (GUILayout.Button("Skip Legs", GUILayout.Height(18), GUILayout.Width(80))) train.SkipLegs(_skipLegs);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _warpMeters = EditorGUILayout.FloatField("Warp m", _warpMeters);
                if (GUILayout.Button("Warp", GUILayout.Height(18), GUILayout.Width(80))) train.Warp(_warpMeters);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _legFraction = EditorGUILayout.Slider("Leg Fraction", _legFraction, 0f, 1f);
                if (GUILayout.Button("Jump", GUILayout.Height(18), GUILayout.Width(80))) train.Warp(0f, _legFraction);
            }
        }

        private static void DrawPersecutor(PersecutorCheats persecutor)
        {
            Header("Persecutor");
            persecutor.Disabled = EditorGUILayout.Toggle("Disabled", persecutor.Disabled);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Despawn")) persecutor.Despawn();
                if (Button("Frustrate")) persecutor.Frustrate();
            }
        }

        private static void DrawPaper(PaperCheats paper)
        {
            Header("Paper");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Report")) paper.Print(Avgurenok.Gameplay.PaperKind.LegReport);
                if (Button("Dispatch")) paper.Print(Avgurenok.Gameplay.PaperKind.Dispatch);
                if (Button("Doodle")) paper.Print(Avgurenok.Gameplay.PaperKind.Doodle);
                if (Button("Clear")) paper.Clear();
            }
        }

        private static void DrawLoc(CheatManager cheats)
        {
            Header("Localization");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("English")) cheats.Run("loc.en");
                if (Button("Russian")) cheats.Run("loc.ru");
                if (Button("Reload")) cheats.Run("loc.reload");
                if (Button("Missing")) cheats.Run("loc.missing");
            }
        }

        private static void DrawNet(CheatManager cheats)
        {
            Header("Crew (MPPM: host on one instance, join on the others)");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Host")) cheats.Run("net.host");
                if (Button("Join")) cheats.Run("net.join");
                if (Button("Start")) cheats.Run("net.start");
            }
        }

        private static void DrawUi(CheatManager cheats)
        {
            Header("Menus (console: ui.menu, ui.open <sheet>, ui.close)");
            EditorGUILayout.LabelField(cheats.Ui.Status(), EditorStyles.wordWrappedMiniLabel);
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("To Main Menu")) cheats.Run("ui.menu");
                if (Button("Pause")) cheats.Run("ui.open pause");
                if (Button("Settings")) cheats.Run("ui.open settings");
                if (Button("Wardrobe")) cheats.Run("ui.open wardrobe");
                if (Button("Close")) cheats.Run("ui.close");
            }
        }

        private static void DrawFpBody(CheatManager cheats)
        {
            Header("First-person body");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("On")) cheats.Run("fpbody.on");
                if (Button("Off")) cheats.Run("fpbody.off");
            }
        }

        private static void DrawProfile(ProfileCheats profile)
        {
            Header("Profile (main menu only)");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Reset All User Data")) profile.Reset();
                if (Button("Remove Name")) profile.Unsign();
            }
            if (Button("Wipe Progress (keep sign-in)")) profile.Wipe();
        }

        private static void DrawMeta(MetaCheats meta)
        {
            Header("Meta shop (console: meta.sov, meta.own, meta.buy)");
            EditorGUILayout.LabelField(meta.Status(), EditorStyles.wordWrappedMiniLabel);
        }

        private static void DrawWeather(WeatherCheats weather)
        {
            Header("Weather (local)");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Auto")) weather.Auto();
                if (Button("Calm")) weather.ForceStorm(0f);
                if (Button("Half")) weather.ForceStorm(0.5f);
                if (Button("Storm")) weather.ForceStorm(1f);
            }
        }

        private static void DrawRender(RenderCheats render)
        {
            Header("Render (local)");
            bool bright = EditorGUILayout.ToggleLeft("Bright Picture (exposure pinned, fog off)", render.Bright);
            if (bright != render.Bright) render.SetBright(bright);
        }

        private static void DrawEconomy(EconomyCheats economy)
        {
            Header("Economy (host)");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Rate -50%")) economy.SetRate(-50);
                if (Button("Rate 0%")) economy.SetRate(0);
                if (Button("Rate +20%")) economy.SetRate(20);
                if (Button("+100 Money")) economy.AddMoney(100);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("Restock Shop")) economy.Restock();
                if (Button("Refill Coal Box")) economy.RefillCoal();
            }
        }

        private static void DrawTeleport(TeleportCheats teleport)
        {
            Header("Teleport (local player)");
            using (new EditorGUILayout.HorizontalScope())
            {
                _teleportMeters = EditorGUILayout.FloatField("Meters", _teleportMeters);
                if (GUILayout.Button("Forward", GUILayout.Height(18), GUILayout.Width(80))) teleport.Forward(_teleportMeters);
                if (GUILayout.Button("Along Route", GUILayout.Height(18), GUILayout.Width(80))) teleport.AlongRoute(_teleportMeters);
            }
            if (Button("To Train")) teleport.ToTrain();
            using (new EditorGUILayout.HorizontalScope())
            {
                _aimPoint = EditorGUILayout.Vector3Field("Aim point", _aimPoint);
                if (GUILayout.Button("Aim", GUILayout.Height(18), GUILayout.Width(50))) teleport.AimAtPosition(_aimPoint);
            }
            using (new EditorGUILayout.HorizontalScope())
            {
                _aimTarget = (GameObject)EditorGUILayout.ObjectField("Aim at object", _aimTarget, typeof(GameObject), true);
                if (GUILayout.Button("Aim", GUILayout.Height(18), GUILayout.Width(50))) teleport.AimAtObject(_aimTarget);
            }
        }

        private static void DrawItems(ItemCheats items)
        {
            Header("Items");
            items.KnifeAtStation = EditorGUILayout.Toggle("Knife At Station", items.KnifeAtStation);
            using (new EditorGUILayout.HorizontalScope())
            {
                _itemName = EditorGUILayout.TextField(_itemName);
                _itemCount = EditorGUILayout.IntField(_itemCount, GUILayout.Width(40));
                if (GUILayout.Button("Spawn", GUILayout.Height(18), GUILayout.Width(80))) items.Spawn(_itemName, _itemCount);
            }
        }

        private static void DrawTime(TimeCheats time)
        {
            Header("Time");
            using (new EditorGUILayout.HorizontalScope())
            {
                if (Button("×1")) time.Scale = 1f;
                if (Button("×4")) time.Scale = 4f;
                if (Button("×16")) time.Scale = 16f;
                if (Button("Dev Asset")) time.Scale = 0f;
            }
        }

        private static void DrawConsole(CheatManager cheats)
        {
            Header("Command");
            using (new EditorGUILayout.HorizontalScope())
            {
                _command = EditorGUILayout.TextField(_command);
                if (GUILayout.Button("Run", GUILayout.Height(18), GUILayout.Width(80))) cheats.Run(_command);
            }
        }

        private static void Header(string title)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(title, EditorStyles.boldLabel);
        }

        private static bool Button(string label) => GUILayout.Button(label, GUILayout.Height(ButtonHeight));
    }
}
