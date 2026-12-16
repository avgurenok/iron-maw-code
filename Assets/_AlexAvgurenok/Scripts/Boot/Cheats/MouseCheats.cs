using Avgurenok.API;
using System;
using System.Collections.Generic;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Synthetic LMB/RMB clicks at any screen point, for testing a built game without touching the mouse.
    /// UI: raycasts through the EventSystem and sends enter/down/up/click to the hit object, exactly what a real
    /// click does. Gameplay (cursor locked, nothing under the point): LMB = UseItem, RMB = AltUseItem via the input mirror.
    /// Coordinates are screen pixels (origin bottom-left) or percentages: "50%".
    ///   mouse.click 50% 50% | mouse.rclick 320 200 | mouse.hover 10% 90% | mouse.ui [text] | mouse.clicktext Play
    /// </summary>
    public class MouseCheats : CheatModule
    {
        private const float WorldHoldSeconds = 0.1f;

        // Reused buffers: RaycastAll sorts by depth into the list.
        private readonly List<RaycastResult> _hits = new();

        public override string Title => "Mouse";
        public override string Prefix => "mouse";

        public override string Status()
        {
            EventSystem system = EventSystem.current;
            return system == null ? string.Empty : $"cursor={Cursor.lockState} over={Describe(system.currentSelectedGameObject)}";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "click", "<x> <y>", "left click at a screen point (pixels or N%)", a => ClickAt(a.String(0), a.String(1), PointerEventData.InputButton.Left));
            Command(console, "rclick", "<x> <y>", "right click at a screen point (pixels or N%)", a => ClickAt(a.String(0), a.String(1), PointerEventData.InputButton.Right));
            Command(console, "hover", "<x> <y>", "move the pointer over a screen point (enter/exit events)", a =>
                TryPoint(nameof(Hover), a.String(0), a.String(1), out Vector2 p) ? Hover(p) : null);
            Command(console, "ui", "[text]", "list clickable UI elements with their screen centers, optionally filtered by name/text", a => ListUi(a.String(0, string.Empty)));
            Command(console, "clicktext", "<text with spaces> [left|right]", "click the UI element whose name/text matches <text> (exact match preferred); trailing 'left'/'right' picks the button", a =>
            {
                string text = a.Rest(0);
                var button = PointerEventData.InputButton.Left;
                // Only an exact trailing keyword is a button, so labels like "QUICK RUN" stay intact.
                int space = text.LastIndexOf(' ');
                if (space > 0)
                {
                    string tail = text[(space + 1)..];
                    bool right = tail.Equals("right", StringComparison.OrdinalIgnoreCase);
                    if (right || tail.Equals("left", StringComparison.OrdinalIgnoreCase))
                    {
                        text = text[..space].TrimEnd();
                        if (right) button = PointerEventData.InputButton.Right;
                    }
                }
                return ClickText(text, button);
            });
        }

        public string ClickAt(string x, string y, PointerEventData.InputButton button) =>
            TryPoint(nameof(Click), x, y, out Vector2 p) ? Click(p, button) : null;

        /// <summary>Clicks at a screen pixel. Returns what was hit.</summary>
        public string Click(Vector2 position, PointerEventData.InputButton button)
        {
            if (!Gate(nameof(Click), requireServer: false)) return null;
            EventSystem system = EventSystem.current;
            if (system != null)
            {
                var data = new PointerEventData(system) { position = position, button = button, clickCount = 1, clickTime = Time.unscaledTime };
                system.RaycastAll(data, _hits);
                RaycastResult hit = FirstHit(_hits);
                if (hit.gameObject != null)
                {
                    SendClick(system, data, hit);
                    string result = $"{button} click ({position.x:0}, {position.y:0}) -> {Describe(hit.gameObject)}";
                    // uGUI Button/Toggle/etc. react to the left button only; say so instead of reporting a phantom success.
                    if (button != PointerEventData.InputButton.Left && hit.gameObject.GetComponentInParent<Selectable>() != null)
                        result += " (a uGUI Selectable ignores non-left clicks)";
                    Log(result);
                    return result;
                }
            }

            return ClickWorld(position, button);
        }

        private string ClickWorld(Vector2 position, PointerEventData.InputButton button)
        {
            if (Cursor.lockState != CursorLockMode.Locked)
                return $"nothing under ({position.x:0}, {position.y:0}) (cursor is free, no UI hit)";
            if (!ServiceLocator.TryResolve(out IInputSimulationService sim))
            {
                Refuse(nameof(Click), "IInputSimulationService is not available.");
                return null;
            }

            SimulatedButton simButton = button == PointerEventData.InputButton.Right ? SimulatedButton.AltUseItem : SimulatedButton.UseItem;
            HoldAsync(sim, simButton).Forget();
            return $"cursor locked: pressed {simButton}";
        }

        private static async Cysharp.Threading.Tasks.UniTaskVoid HoldAsync(IInputSimulationService sim, SimulatedButton button)
        {
            sim.Press(button);
            try { await Cysharp.Threading.Tasks.UniTask.Delay(TimeSpan.FromSeconds(WorldHoldSeconds), ignoreTimeScale: true); }
            finally { sim.Release(button); }
        }

        private static void SendClick(EventSystem system, PointerEventData data, RaycastResult hit)
        {
            data.pointerCurrentRaycast = data.pointerPressRaycast = hit;
            data.pressPosition = data.position;
            GameObject target = hit.gameObject;

            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerEnterHandler);
            GameObject pressed = ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerDownHandler);
            if (pressed == null) pressed = ExecuteEvents.GetEventHandler<IPointerClickHandler>(target);
            data.pointerPress = data.rawPointerPress = pressed;
            data.eligibleForClick = true;

            if (data.button == PointerEventData.InputButton.Left)
            {
                GameObject selectable = ExecuteEvents.GetEventHandler<ISelectHandler>(target);
                if (selectable != null) system.SetSelectedGameObject(selectable, data);
            }

            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerUpHandler);
            if (ExecuteEvents.GetEventHandler<IPointerClickHandler>(target) == pressed)
                ExecuteEvents.Execute(pressed, data, ExecuteEvents.pointerClickHandler);
            ExecuteEvents.ExecuteHierarchy(target, data, ExecuteEvents.pointerExitHandler);
        }

        private string Hover(Vector2 position)
        {
            if (!Gate(nameof(Hover), requireServer: false)) return null;
            EventSystem system = EventSystem.current;
            if (system == null)
            {
                Refuse(nameof(Hover), "no EventSystem.");
                return null;
            }

            var data = new PointerEventData(system) { position = position };
            system.RaycastAll(data, _hits);
            RaycastResult hit = FirstHit(_hits);
            if (hit.gameObject == null) return $"nothing under ({position.x:0}, {position.y:0})";
            data.pointerCurrentRaycast = hit;
            ExecuteEvents.ExecuteHierarchy(hit.gameObject, data, ExecuteEvents.pointerEnterHandler);
            ExecuteEvents.ExecuteHierarchy(hit.gameObject, data, ExecuteEvents.pointerMoveHandler);
            return $"hover -> {Describe(hit.gameObject)}";
        }

        private string ListUi(string filter)
        {
            if (!Gate(nameof(ListUi), requireServer: false)) return null;
            var lines = new List<string>();
            foreach (var (target, center, label) in FindClickables(filter))
                lines.Add($"{center.x:0},{center.y:0}  {label}  [{target.name}]");
            return lines.Count == 0 ? "no clickable UI elements" : "\n" + string.Join("\n", lines);
        }

        private string ClickText(string text, PointerEventData.InputButton button)
        {
            if (!Gate(nameof(ClickText), requireServer: false)) return null;
            bool found = false;
            Vector2 best = default;
            GameObject bestTarget = null;
            foreach (var (target, center, label) in FindClickables(text))
            {
                bool exact = label.Equals(text, StringComparison.OrdinalIgnoreCase) || target.name.Equals(text, StringComparison.OrdinalIgnoreCase);
                if (exact) return ClickTarget(target, center, button);
                if (!found) { best = center; bestTarget = target; found = true; }
            }
            return found ? ClickTarget(bestTarget, best, button) : $"no clickable UI element matches '{text}'";
        }

        // A real click lands on whatever is topmost at the point; if that is not the target (covered by an overlay,
        // clipped off-screen), refuse rather than click something else.
        private string ClickTarget(GameObject target, Vector2 center, PointerEventData.InputButton button)
        {
            EventSystem system = EventSystem.current;
            if (system != null)
            {
                var data = new PointerEventData(system) { position = center };
                system.RaycastAll(data, _hits);
                GameObject top = FirstHit(_hits).gameObject;
                if (top == null || !(top == target || top.transform.IsChildOf(target.transform)))
                    return $"'{target.name}' at ({center.x:0}, {center.y:0}) is not clickable: topmost there is {Describe(top)}";
            }

            return Click(center, button);
        }

        // Interactive uGUI handlers (anything that reacts to a click), with the text of the object and its children.
        private static IEnumerable<(GameObject target, Vector2 center, string label)> FindClickables(string filter)
        {
            foreach (MonoBehaviour behaviour in UnityEngine.Object.FindObjectsByType<MonoBehaviour>())
            {
                if (behaviour is not IPointerClickHandler || !behaviour.isActiveAndEnabled) continue;
                var rect = behaviour.transform as RectTransform;
                if (rect == null) continue;
                // A disabled Button/Toggle or a non-interactable CanvasGroup swallows clicks silently; don't offer it.
                if (!IsInteractable(behaviour)) continue;

                string label = ReadLabel(behaviour.gameObject);
                if (filter.Length > 0 &&
                    behaviour.name.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0 &&
                    label.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;

                Canvas canvas = behaviour.GetComponentInParent<Canvas>();
                Camera camera = canvas != null && canvas.renderMode != RenderMode.ScreenSpaceOverlay ? canvas.worldCamera : null;
                Vector3 world = rect.TransformPoint(rect.rect.center);
                yield return (behaviour.gameObject, RectTransformUtility.WorldToScreenPoint(camera, world), label);
            }
        }

        private static bool IsInteractable(MonoBehaviour behaviour) =>
            (behaviour is not Selectable selectable || selectable.IsInteractable()) && !IsGroupBlocked(behaviour);

        private static bool IsGroupBlocked(Component component)
        {
            var groups = new List<CanvasGroup>();
            component.GetComponentsInParent(false, groups);
            foreach (CanvasGroup group in groups)
            {
                if (!group.interactable || !group.blocksRaycasts) return true;
                if (group.ignoreParentGroups) break;
            }
            return false;
        }

        private static string ReadLabel(GameObject root)
        {
            foreach (TMP_Text tmp in root.GetComponentsInChildren<TMP_Text>(false))
                if (tmp.text.Length > 0) return tmp.text.Replace('\n', ' ');
            foreach (UnityEngine.UI.Text legacy in root.GetComponentsInChildren<UnityEngine.UI.Text>(false))
                if (legacy.text.Length > 0) return legacy.text.Replace('\n', ' ');
            return string.Empty;
        }

        private static RaycastResult FirstHit(List<RaycastResult> hits)
        {
            foreach (RaycastResult hit in hits)
                if (hit.gameObject != null) return hit;
            return default;
        }

        private bool TryPoint(string command, string x, string y, out Vector2 point)
        {
            point = default;
            if (!Gate(command, requireServer: false)) return false;
            if (TryAxis(x, Screen.width, out point.x) && TryAxis(y, Screen.height, out point.y)) return true;
            Refuse(command, $"bad coordinates '{x}' '{y}' (pixels or N%).");
            return false;
        }

        private static bool TryAxis(string text, float size, out float value)
        {
            value = 0f;
            if (string.IsNullOrEmpty(text)) return false;
            bool percent = text.EndsWith("%", StringComparison.Ordinal);
            if (!float.TryParse(percent ? text[..^1] : text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return false;
            if (percent) value = value / 100f * size;
            return true;
        }

        private static string Describe(GameObject go) => go == null ? "none" : go.name;
    }
}
