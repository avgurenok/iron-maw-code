using Avgurenok.API;
using Avgurenok.Gameplay;
using Cysharp.Threading.Tasks;
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Mirrors the local player's input (IInputSimulationService): WASD, run, camera turns, jump and every Player button.
    /// Lets the player be driven by a script, e.g. to play-test and take screenshots from the player camera:
    ///   sim.do face 90 0 | walk 2 | jump | wait 0.5 | look 0 -20 0.5 | shot bridge
    /// Steps are '|'-separated (';' already separates console commands). Times are game seconds.
    /// Local to each machine; works on clients too.
    /// </summary>
    public class InputCheats : CheatModule
    {
        private const float DefaultTurnSeconds = 0.25f;

        private CancellationTokenSource _scriptCts;
        private string _currentStep = string.Empty;
        private bool _runHeld;

        public override string Title => "Input Sim";
        public override string Prefix => "sim";

        public bool IsScriptRunning => _scriptCts != null;

        public override string Status()
        {
            PlayerComponentsContainer player = LocalPlayer();
            if (player == null) return string.Empty;
            Vector3 p = player.Root.position;
            string script = IsScriptRunning ? $" script: {_currentStep}" : string.Empty;
            return $"pos=({p.x:0.0}, {p.y:0.0}, {p.z:0.0}) yaw={player.Root.eulerAngles.y:0} pitch={player.CameraController.Pitch:0} " +
                   $"state={player.PlayerController.MoveState}{script}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "do", "<step | step ...>", "run an input script, steps: " + StepHelp, a => Run(a.Rest(0)));
            Command(console, "stop", "stop the script and release all simulated input", Stop);
            Command(console, "move", "<x> <y> [sec]", "hold WASD vector (y = forward); no sec = until sim.stop", a =>
            {
                Vector2 move = new(a.Float(0), a.Float(1));
                return a.Has(2) ? Run($"move {Num(move.x)} {Num(move.y)} {Num(a.Float(2))}") : SetMove(move);
            });
            Command(console, "run", "[on|off]", "hold the run button", a =>
            {
                if (!TrySim(nameof(Run), out IInputSimulationService sim)) return null;
                _runHeld = a.Bool(0, _runHeld);
                sim.SetRunning(_runHeld ? true : null);
                return $"run={_runHeld}";
            });
            Command(console, "look", "<yaw> <pitch> [sec]", "turn the camera by degrees (pitch + = up)", a =>
                Run($"look {Num(a.Float(0))} {Num(a.Float(1))} {Num(a.Float(2, DefaultTurnSeconds))}"));
            Command(console, "face", "<yaw> [pitch] [sec]", "turn to an absolute world yaw / pitch (pitch + = down)", a =>
                Run($"face {Num(a.Float(0))} {Num(a.Float(1, 0f))} {Num(a.Float(2, DefaultTurnSeconds))}"));
            Command(console, "press", "<button> [holdSec]", "press a button: " + string.Join(", ", Enum.GetNames(typeof(SimulatedButton))),
                a => Run($"press {a.String(0)} {Num(a.Float(1, 0f))}"));
            Command(console, "shot", "[name] [width=480]", "screenshot of the game view to <project>/Screenshots (point-sampled to the exact RetroGrid render size (270p, one pixel per player pixel) by default; width N = N px wide; width 0 = full window)", a => Screenshot(a.String(0, string.Empty), ParseShotWidth(a.String(1, string.Empty))));
        }

        private const string StepHelp =
            "move x y sec, walk sec, back sec, left sec, right sec, run on|off, look yaw pitch [sec], face yaw [pitch] [sec], " +
            "jump, crouch, interact [holdSec], use, alt, drop, next, prev, hat, cancel, press <button> [holdSec], wait sec, " +
            "shot [name], cmd <cheat command>";

        /// <summary>Starts a script; a running one is stopped first. Returns immediately.</summary>
        public string Run(string script)
        {
            if (!TrySim(nameof(Run), out IInputSimulationService sim)) return null;
            string[] steps = script.Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            if (steps.Length == 0) return "empty script. Steps: " + StepHelp;

            Stop();
            var cts = new CancellationTokenSource();
            _scriptCts = cts;
            RunScriptAsync(sim, steps, cts).Forget();
            return $"script started ({steps.Length} steps)";
        }

        public void Stop()
        {
            if (_scriptCts != null)
            {
                _scriptCts.Cancel();
                _scriptCts = null;
            }
            _runHeld = false;
            if (ServiceLocator.TryResolve(out IInputSimulationService sim)) sim.ResetSimulation();
        }

        public string SetMove(Vector2 move)
        {
            if (!TrySim(nameof(SetMove), out IInputSimulationService sim)) return null;
            sim.SetMove(move.sqrMagnitude > 0f ? move : null);
            return $"move=({Num(move.x)}, {Num(move.y)})";
        }

        /// <summary>Saves the game view (with UI and post effects) at the end of the frame; returns the file path.</summary>
        private int _lastShotFrame = -1;

        // -1 = native: exactly the RetroGrid render size (what the player's pixels are), cropped to the presented rect.
        public const int DefaultShotWidth = -1;

        private static int ParseShotWidth(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) && w >= 0 ? w : DefaultShotWidth;

        public string Screenshot(string name, int width = DefaultShotWidth)
        {
            if (!Gate(nameof(Screenshot), requireServer: false)) return null;
            if (string.IsNullOrWhiteSpace(name)) name = DateTime.Now.ToString("HHmmss_fff", CultureInfo.InvariantCulture);
            if (_lastShotFrame == Time.frameCount)
            {
                Refuse(nameof(Screenshot), "one screenshot per frame (a second one in the same cheat string overwrites nothing, it never gets written). Use `sim.do shot a | wait 0.3 | shot b` or separate commands.");
                return null;
            }
            _lastShotFrame = Time.frameCount;
            string directory = Path.Combine(Path.GetDirectoryName(Application.dataPath) ?? ".", "Screenshots");
            Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"sim_{name}.png");
            // The PNG is written a frame or more AFTER this call. A leftover file under the same name would be read as the
            // new shot (stale picture), so delete it: "file missing" then always means "not written yet".
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception e) { Debug.LogError($"[Cheats/Input] cannot replace old screenshot {path}: {e.Message}"); }
            SaveShotAsync(path, width).Forget();
            Log($"Screenshot -> {path}");
            return path;
        }

        // End-of-frame capture, point-filtered downscale to `width` (aspect kept; 0 or >= window = full size) so Read costs few tokens.
        private static async UniTaskVoid SaveShotAsync(string path, int width)
        {
            await UniTask.WaitForEndOfFrame();
            Texture2D full = ScreenCapture.CaptureScreenshotAsTexture();
            Texture2D small = null;
            try
            {
                Texture2D outTex = full;
                // Source rect in window pixels (the presented RT without letterbox bars).
                float srcX = 0f, srcY = 0f, srcW = full.width, srcH = full.height;
                int h = 0;
                if (width < 0)
                {
                    // Native: the window shows the 270p RT upscaled by a fractional factor, so sampling once per RT texel
                    // (dest pixel centers) returns the exact texels. Crop away the letterbox bars first.
                    if (ServiceLocator.TryResolve(out IRenderResolutionReadService res) && res.IsActive && res.WantsPixelated
                        && res.CurrentRenderSize.x > 0 && res.CurrentRenderSize.y > 0)
                    {
                        width = res.CurrentRenderSize.x;
                        h = res.CurrentRenderSize.y;
                        Vector2Int present = res.CurrentPresentSize;
                        if (present.x > 0 && present.y > 0 && present.x <= full.width && present.y <= full.height)
                        {
                            srcW = present.x;
                            srcH = present.y;
                            srcX = (full.width - present.x) * 0.5f;
                            srcY = (full.height - present.y) * 0.5f;
                        }
                    }
                    else width = 0; // no low-res target (paper menu): full window
                }
                if (width > 0 && width < full.width)
                {
                    if (h == 0) h = Mathf.Max(1, Mathf.RoundToInt(full.height * (width / (float)full.width)));
                    // CPU nearest pick at each dest pixel center. No GPU Blit: the captured texture holds sRGB bytes
                    // but is flagged linear, so a Blit into an sRGB RT gamma-encoded twice (washed out, hue shift).
                    Color32[] src = full.GetPixels32();
                    var dst = new Color32[width * h];
                    for (int y = 0; y < h; y++)
                    {
                        int sy = Mathf.Clamp((int)(srcY + (y + 0.5f) * srcH / h), 0, full.height - 1);
                        int row = sy * full.width;
                        for (int x = 0; x < width; x++)
                        {
                            int sx = Mathf.Clamp((int)(srcX + (x + 0.5f) * srcW / width), 0, full.width - 1);
                            dst[y * width + x] = src[row + sx];
                        }
                    }
                    small = new Texture2D(width, h, TextureFormat.RGBA32, false);
                    small.SetPixels32(dst);
                    small.Apply(false);
                    outTex = small;
                }
                File.WriteAllBytes(path, outTex.EncodeToPNG());
            }
            catch (Exception e) { Debug.LogError($"[Cheats/Input] screenshot save failed {path}: {e}"); }
            finally
            {
                if (small != null) UnityEngine.Object.Destroy(small);
                UnityEngine.Object.Destroy(full);
            }
        }

        private async UniTaskVoid RunScriptAsync(IInputSimulationService sim, string[] steps, CancellationTokenSource cts)
        {
            CancellationToken ct = cts.Token;
            try
            {
                foreach (string step in steps)
                {
                    _currentStep = step.Trim();
                    await RunStepAsync(sim, _currentStep, ct);
                }
                Log("Script finished");
            }
            catch (OperationCanceledException)
            {
                // sim.stop or a new script.
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[Cheats/{Title}] step '{_currentStep}' failed: {e.Message}. Steps: {StepHelp}");
            }
            finally
            {
                if (_scriptCts == cts)
                {
                    _scriptCts = null;
                    sim.ResetSimulation();
                }
                cts.Dispose();
                _currentStep = string.Empty;
            }
        }

        private async UniTask RunStepAsync(IInputSimulationService sim, string step, CancellationToken ct)
        {
            string[] t = step.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (t.Length == 0) return;
            float F(int i, float fallback) => i < t.Length ? float.Parse(t[i], NumberStyles.Float, CultureInfo.InvariantCulture) : fallback;
            float Required(int i) => i < t.Length ? F(i, 0f) : throw new ArgumentException($"argument {i} is missing");

            switch (t[0].ToLowerInvariant())
            {
                case "move": await HoldMoveAsync(sim, new Vector2(Required(1), Required(2)), Required(3), ct); break;
                case "walk": await HoldMoveAsync(sim, Vector2.up, Required(1), ct); break;
                case "back": await HoldMoveAsync(sim, Vector2.down, Required(1), ct); break;
                case "left": await HoldMoveAsync(sim, Vector2.left, Required(1), ct); break;
                case "right": await HoldMoveAsync(sim, Vector2.right, Required(1), ct); break;
                case "run":
                    bool run = t.Length < 2 || t[1] is "on" or "1" or "true";
                    sim.SetRunning(run ? true : null);
                    break;
                case "look": await TurnAsync(sim, Required(1), Required(2), F(3, DefaultTurnSeconds), ct); break;
                case "face":
                {
                    PlayerComponentsContainer player = RequirePlayer();
                    float yaw = Mathf.DeltaAngle(player.Root.eulerAngles.y, Required(1));
                    // Camera pitch is + down; look pitch is + up.
                    float pitch = player.CameraController.Pitch - F(2, 0f);
                    await TurnAsync(sim, yaw, pitch, F(3, DefaultTurnSeconds), ct);
                    break;
                }
                case "wait": await WaitAsync(Required(1), ct); break;
                case "shot":
                {
                    string shotPath = Screenshot(t.Length > 1 ? t[1] : null, t.Length > 2 ? ParseShotWidth(t[2]) : DefaultShotWidth);
                    await UniTask.Yield(PlayerLoopTiming.PostLateUpdate, ct);
                    if (shotPath != null) await WaitFileWrittenAsync(shotPath, ct);
                    break;
                }
                case "cmd":
                    string line = step.Substring(step.IndexOf("cmd", StringComparison.OrdinalIgnoreCase) + 3).Trim();
                    Debug.Log("[Cheats] " + CheatManager.Cmd(line));
                    break;
                case "press": await PressAsync(sim, ParseButton(t.Length > 1 ? t[1] : string.Empty), F(2, 0f), ct); break;
                case "jump": await PressAsync(sim, SimulatedButton.Jump, 0f, ct); break;
                case "crouch": await PressAsync(sim, SimulatedButton.Crouch, 0f, ct); break;
                case "interact": await PressAsync(sim, SimulatedButton.Interact, F(1, 0f), ct); break;
                case "use": await PressAsync(sim, SimulatedButton.UseItem, 0f, ct); break;
                case "alt": await PressAsync(sim, SimulatedButton.AltUseItem, 0f, ct); break;
                case "drop": await PressAsync(sim, SimulatedButton.DropItem, 0f, ct); break;
                case "next": await PressAsync(sim, SimulatedButton.SwitchItemForward, 0f, ct); break;
                case "prev": await PressAsync(sim, SimulatedButton.SwitchItemBack, 0f, ct); break;
                case "hat": await PressAsync(sim, SimulatedButton.ToggleWearHat, 0f, ct); break;
                case "cancel": await PressAsync(sim, SimulatedButton.Cancel, 0f, ct); break;
                default: throw new ArgumentException($"unknown step '{t[0]}'");
            }
        }

        // CaptureScreenshot writes after the frame is rendered: wait until the file exists and stopped growing (max 5 s,
        // unscaled; a hidden or minimized Game view renders no frames, so it can time out: logged, not swallowed).
        private static async UniTask WaitFileWrittenAsync(string path, CancellationToken ct)
        {
            float deadline = Time.realtimeSinceStartup + 5f;
            long last = -1;
            while (Time.realtimeSinceStartup < deadline)
            {
                await UniTask.Delay(100, DelayType.Realtime, cancellationToken: ct);
                long size = File.Exists(path) ? new FileInfo(path).Length : -1;
                if (size > 0 && size == last) return;
                last = size;
            }
            Debug.LogError($"[Cheats/Input] screenshot was not written within 5 s: {path} (Game view hidden / Editor not rendering?)");
        }

        private static async UniTask HoldMoveAsync(IInputSimulationService sim, Vector2 move, float seconds, CancellationToken ct)
        {
            sim.SetMove(move);
            try { await WaitAsync(seconds, ct); }
            finally { sim.SetMove(null); }
        }

        // Spreads the turn over frames so the camera moves like a mouse (headbob, sway and FOV react normally).
        private static async UniTask TurnAsync(IInputSimulationService sim, float yaw, float pitch, float seconds, CancellationToken ct)
        {
            Vector2 total = new(yaw, pitch);
            if (seconds <= 0f)
            {
                sim.SetFrameLook(total);
                await UniTask.Yield(PlayerLoopTiming.PostLateUpdate, ct);
                return;
            }

            Vector2 applied = Vector2.zero;
            float elapsed = 0f;
            while (elapsed < seconds)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
                elapsed = Mathf.Min(elapsed + Time.deltaTime, seconds);
                Vector2 target = total * (elapsed / seconds);
                sim.SetFrameLook(target - applied);
                applied = target;
            }
            await UniTask.Yield(PlayerLoopTiming.PostLateUpdate, ct);
        }

        private static async UniTask PressAsync(IInputSimulationService sim, SimulatedButton button, float holdSeconds, CancellationToken ct)
        {
            sim.Press(button);
            try
            {
                if (holdSeconds > 0f) await WaitAsync(holdSeconds, ct);
                else await UniTask.Yield(PlayerLoopTiming.Update, ct);
            }
            finally { sim.Release(button); }
        }

        // Game time, so dev time scale (GameClock) speeds scripts up together with the game.
        private static async UniTask WaitAsync(float seconds, CancellationToken ct)
        {
            float elapsed = 0f;
            while (elapsed < seconds)
            {
                await UniTask.Yield(PlayerLoopTiming.Update, ct);
                elapsed += Time.deltaTime;
            }
        }

        private static SimulatedButton ParseButton(string name) =>
            Enum.TryParse(name, true, out SimulatedButton button)
                ? button
                : throw new ArgumentException($"unknown button '{name}' ({string.Join(", ", Enum.GetNames(typeof(SimulatedButton)))})");

        private static PlayerComponentsContainer RequirePlayer() =>
            LocalPlayer() ?? throw new InvalidOperationException("no local player spawned");

        private bool TrySim(string command, out IInputSimulationService sim)
        {
            sim = null;
            if (!Gate(command, requireServer: false)) return false;
            if (ServiceLocator.TryResolve(out sim)) return true;
            Refuse(command, "IInputSimulationService is not available.");
            return false;
        }

        private static string Num(float value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
