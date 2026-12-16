using Avgurenok.Gameplay;
using System.Collections.Generic;
using System.Globalization;
using Unity.Netcode.Components;
using UnityEngine;

namespace Avgurenok.Boot.Cheats
{
    /// <summary>
    /// Moves the local player. The owning machine controls its player, so this works on clients too
    /// (no server needed, but the release gate still applies).
    /// </summary>
    public class TeleportCheats : CheatModule
    {
        public override string Title => "Teleport";
        public override string Prefix => "tp";

        private const float GroundProbeHeight = 50f;

        /// <summary>To the train muster point (platform/cabin), as when arriving at a station.</summary>
        public void ToTrain()
        {
            if (!Gate(nameof(ToTrain), requireServer: false) || !TryLocalPlayer(nameof(ToTrain), out PlayerComponentsContainer player)) return;
            TrainCrewCage cage = Object.FindAnyObjectByType<TrainCrewCage>();
            if (cage == null) { Refuse(nameof(ToTrain), "no TrainCrewCage (locomotive not spawned)."); return; }
            cage.Owner_ReturnAboard(player);
        }

        /// <summary>Moves meters forward along the view, onto the ground (or in the air if there is none).</summary>
        public Vector3 Forward(float meters)
        {
            if (!Gate(nameof(Forward), requireServer: false) || !TryLocalPlayer(nameof(Forward), out PlayerComponentsContainer player)) return Vector3.zero;
            Vector3 look = player.CameraController != null ? player.CameraController.transform.forward : player.Root.forward;
            Vector3 flat = Vector3.ProjectOnPlane(look, Vector3.up).normalized;
            if (flat.sqrMagnitude < 0.01f) flat = player.Root.forward;
            return MoveTo(player, Grounded(player.Root.position + flat * meters));
        }

        /// <summary>To a world position; y = NaN snaps to the ground under (x, z).</summary>
        public Vector3 ToPosition(Vector3 position)
        {
            if (!Gate(nameof(ToPosition), requireServer: false) || !TryLocalPlayer(nameof(ToPosition), out PlayerComponentsContainer player)) return Vector3.zero;
            return MoveTo(player, float.IsNaN(position.y) ? Grounded(position) : position);
        }

        /// <summary>Turns the local player's body and view exactly onto a world point.</summary>
        public string AimAtPosition(Vector3 point)
        {
            if (!Gate(nameof(AimAtPosition), requireServer: false) || !TryLocalPlayer(nameof(AimAtPosition), out PlayerComponentsContainer player)) return null;
            PlayerCameraController cam = player.CameraController;
            if (cam == null) { Refuse(nameof(AimAtPosition), "player has no camera controller."); return null; }
            if (!cam.Owner_AimAt(point, out bool clamped, out string refusal)) { Refuse(nameof(AimAtPosition), refusal); return null; }
            Log($"aimed at {point}{(clamped ? " (pitch clamped to look limits)" : string.Empty)}");
            return string.Format(CultureInfo.InvariantCulture, "aimed at ({0:F2}, {1:F2}, {2:F2}){3}", point.x, point.y, point.z, clamped ? ", pitch clamped" : string.Empty);
        }

        /// <summary>Turns the local player onto a GameObject's transform position.</summary>
        public string AimAtObject(GameObject target)
        {
            if (target == null) { Refuse(nameof(AimAtObject), "target is null."); return null; }
            return AimAtPosition(target.transform.position);
        }

        private string AimAtName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) { Refuse("aimobj", "give a GameObject name."); return null; }
            GameObject found = GameObject.Find(name);
            if (found == null)
            {
                foreach (Transform t in Object.FindObjectsByType<Transform>(FindObjectsInactive.Include))
                    if (t.gameObject.scene.IsValid() && t.name == name) { found = t.gameObject; break; }
            }
            if (found == null) { Refuse("aimobj", $"no GameObject named '{name}'."); return null; }
            return AimAtObject(found);
        }

        /// <summary>
        /// Photo spot: stands meters to the side of the locomotive (on the ground) and aims at the middle of its
        /// renderers. Boards nothing: it uses the same teleport as tp.pos.
        /// </summary>
        public string ViewTrain(float meters)
        {
            if (!Gate(nameof(ViewTrain), requireServer: false) || !TryLocalPlayer(nameof(ViewTrain), out PlayerComponentsContainer player)) return null;
            if (!TrainCheats.TryTrain(out TrainAuthority train) || train == null) { Refuse(nameof(ViewTrain), "no locomotive."); return null; }
            Bounds bounds = new(train.transform.position + Vector3.up * 2f, Vector3.zero);
            // Only renderers near the hull: children of the train root can include far-away parts (rails, stations).
            foreach (Renderer r in train.GetComponentsInChildren<Renderer>())
                if (r.enabled && r is not ParticleSystemRenderer && r is not TrailRenderer && r is not LineRenderer && (r.bounds.center - train.transform.position).sqrMagnitude < 40f * 40f) bounds.Encapsulate(r.bounds);
            Vector3 side = Vector3.Cross(Vector3.up, train.transform.forward).normalized;
            Vector3 spot = MoveTo(player, Grounded(bounds.center + side * (Mathf.Abs(meters) + bounds.extents.x)));
            return AimAtPosition(bounds.center) is string aimed ? $"at ({spot.x:F1}, {spot.y:F1}, {spot.z:F1}), {aimed}" : null;
        }

        // Things a cheat can look for: "remnant" (loose Remnants on the ground / train floor), "altar" (the sell well mouth),
        // "train", otherwise any GameObject whose name contains the text.
        private static List<(string label, Vector3 position, float radius)> Resolve(string query)
        {
            var found = new List<(string, Vector3, float)>();
            string q = (query ?? string.Empty).Trim();
            if (q.Equals("remnant", System.StringComparison.OrdinalIgnoreCase) || q.Equals("remnants", System.StringComparison.OrdinalIgnoreCase))
            {
                foreach (Remnant r in Object.FindObjectsByType<Remnant>())
                    if (!r.IsHeld.Value) found.Add((r.name, r.transform.position, 0f));
            }
            else if (q.Equals("altar", System.StringComparison.OrdinalIgnoreCase) || q.Equals("well", System.StringComparison.OrdinalIgnoreCase))
            {
                foreach (AltarWell w in Object.FindObjectsByType<AltarWell>())
                    found.Add(("AltarWell mouth", w.MouthPosition, w.MouthRadius));
            }
            else if (q.Equals("train", System.StringComparison.OrdinalIgnoreCase))
            {
                if (TrainCheats.TryTrain(out TrainAuthority train)) found.Add(("Train", train.transform.position, 0f));
            }
            else if (q.Length > 0)
            {
                foreach (Transform t in Object.FindObjectsByType<Transform>())
                    if (t.gameObject.scene.IsValid() && t.name.IndexOf(q, System.StringComparison.OrdinalIgnoreCase) >= 0) found.Add((t.name, t.position, 0f));
            }
            return found;
        }

        private static string Bearing(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            return $"bearing {Mathf.Repeat(Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg, 360f):0}deg";
        }

        /// <summary>Nearest matches with position, distance and world bearing (0 = +Z).</summary>
        public string Find(string query)
        {
            if (!Gate(nameof(Find), requireServer: false) || !TryLocalPlayer(nameof(Find), out PlayerComponentsContainer player)) return null;
            Vector3 me = player.Root.position;
            var list = Resolve(query);
            if (list.Count == 0) { Refuse(nameof(Find), $"nothing matches '{query}' (try: remnant, altar, train, or part of a GameObject name; the station and its altar exist only while that station is built, i.e. when docked or close to it)."); return null; }
            list.Sort((a, b) => (a.position - me).sqrMagnitude.CompareTo((b.position - me).sqrMagnitude));
            var sb = new System.Text.StringBuilder().Append(list.Count).Append(" match(es), nearest first:");
            for (int i = 0; i < Mathf.Min(5, list.Count); i++)
            {
                Vector3 p = list[i].position;
                sb.Append(string.Format(CultureInfo.InvariantCulture, "\n  {0} at ({1:F1}, {2:F1}, {3:F1}) dist {4:F1} m, {5}", list[i].label, p.x, p.y, p.z, Vector3.Distance(me, p), Bearing(me, p)));
            }
            return sb.ToString();
        }

        /// <summary>Stands meters from the nearest match (altar: from the rim of the mouth) and aims at it.</summary>
        public string Near(string query, float meters)
        {
            if (!Gate(nameof(Near), requireServer: false) || !TryLocalPlayer(nameof(Near), out PlayerComponentsContainer player)) return null;
            Vector3 me = player.Root.position;
            var list = Resolve(query);
            if (list.Count == 0) { Refuse(nameof(Near), $"nothing matches '{query}' (try: remnant, altar, train, or part of a GameObject name; the station and its altar exist only while that station is built, i.e. when docked or close to it)."); return null; }
            var best = list[0];
            foreach (var c in list) if ((c.position - me).sqrMagnitude < (best.position - me).sqrMagnitude) best = c;
            Vector3 flat = new(best.position.x - me.x, 0f, best.position.z - me.z);
            if (flat.sqrMagnitude < 0.01f) flat = player.Root.forward;
            flat.Normalize();
            Vector3 spot = Grounded(best.position - flat * (Mathf.Abs(meters) + best.radius));
            MoveTo(player, spot);
            string aimed = AimAtPosition(best.position);
            return $"{best.label}: stood at ({spot.x:F1}, {spot.y:F1}, {spot.z:F1}), {aimed}";
        }

        /// <summary>Along the train path: meters ahead of the nose (negative is behind), on the ground.</summary>
        public Vector3 AlongRoute(float meters)
        {
            if (!Gate(nameof(AlongRoute), requireServer: false) || !TryLocalPlayer(nameof(AlongRoute), out PlayerComponentsContainer player)) return Vector3.zero;
            if (!TrainCheats.TryTrain(out TrainAuthority train) || train.Path == null)
            {
                Refuse(nameof(AlongRoute), "no locomotive / path.");
                return Vector3.zero;
            }
            float offset = train.CurrentPathOffset + train.DirectionSign * meters;
            // Beside the rails so the player does not land inside the train or the sleepers under it.
            Vector3 onRail = train.Path.GetPosition(offset);
            Vector3 side = Vector3.Cross(Vector3.up, train.transform.forward).normalized * 4f;
            return MoveTo(player, Grounded(onRail + side));
        }

        public override string Status()
        {
            PlayerComponentsContainer player = LocalPlayer();
            if (player == null) return string.Empty;
            Vector3 p = player.Root.position;
            string head = $"local=({p.x:F1}, {p.y:F1}, {p.z:F1}) onTrain={player.TrainPassenger.CurrentAnchor != null}";
            // TrainAuthority's transform is the moving rigidbody (MovePosition), not a prefab root parked at origin.
            if (!TrainCheats.TryTrain(out TrainAuthority train) || train == null)
                return head + " train=not spawned";
            Transform t = train.transform;
            Vector3 delta = p - t.position;
            Vector3 local = t.InverseTransformDirection(delta);
            float bearing = Mathf.Repeat(Mathf.Atan2(delta.x, delta.z) * Mathf.Rad2Deg, 360f);
            string along = local.z >= 0f ? "ahead" : "behind";
            string side = local.x >= 0f ? "right" : "left";
            return head
                + $" inBoardingZone={train.IsInsideAnyBoardingZone(p)}"
                + $" | train=({t.position.x:F1}, {t.position.y:F1}, {t.position.z:F1})"
                + $" dist={delta.magnitude:F1}m flat={new Vector2(delta.x, delta.z).magnitude:F1}m"
                + $" | {Mathf.Abs(local.z):F1}m {along}, {Mathf.Abs(local.x):F1}m {side}, {local.y:+0.0;-0.0}m up"
                + $" | world bearing {bearing:0}deg (0=+Z north)";
        }

        public override void RegisterCommands(CheatConsole console)
        {
            Command(console, "train", "local player onto the train muster point", ToTrain);
            Command(console, "fwd", "<meters>", "forward along the camera, snapped to the ground", a => Format(Forward(a.Float(0, 20f))));
            Command(console, "route", "<meters>", "beside the rails, meters ahead of the train (negative = behind)", a => Format(AlongRoute(a.Float(0))));
            Command(console, "viewtrain", "[meters]", "photo spot: stand beside the locomotive and look at its middle (default 12 m clear of the hull)", a => ViewTrain(a.Float(0, 12f)));
            Command(console, "find", "<remnant|altar|train|name part>", "nearest matches with position, distance, bearing", a => Find(a.Rest(0)));
            Command(console, "near", "<remnant|altar|train|name part> [meters=1.5]", "stand that far from the nearest match (altar: from the rim) and aim at it; then `sim.do interact 0.3` picks it up",
                a => Near(a.String(0), a.Float(1, 1.5f)));
            Command(console, "aim", "<x> <y> <z>", "turn the camera exactly onto a world point", a => AimAtPosition(new Vector3(a.Float(0), a.Float(1), a.Float(2))));
            Command(console, "aimobj", "<GameObject name>", "turn the camera exactly onto a GameObject's position", a => AimAtName(a.Rest(0)));
            Command(console, "pos","<x> [y] <z>", "world position (2 numbers = snap to ground)", a =>
            {
                Vector3 target = a.Count >= 3
                    ? new Vector3(a.Float(0), a.Float(1), a.Float(2))
                    : new Vector3(a.Float(0), float.NaN, a.Float(1));
                return Format(ToPosition(target));
            });
        }

        private static string Format(Vector3 p) =>
            string.Format(CultureInfo.InvariantCulture, "at ({0:F1}, {1:F1}, {2:F1})", p.x, p.y, p.z);

        private static Vector3 Grounded(Vector3 position)
        {
            Vector3 from = new(position.x, (float.IsNaN(position.y) ? 0f : position.y) + GroundProbeHeight, position.z);
            if (Physics.Raycast(from, Vector3.down, out RaycastHit hit, GroundProbeHeight * 4f, ~0, QueryTriggerInteraction.Ignore))
                return hit.point + Vector3.up * 0.05f;
            return float.IsNaN(position.y) ? new Vector3(position.x, 0f, position.z) : position;
        }

        /// <summary>Same order as TrainCrewCage.TeleportAboard: CC off, position, board/disembark, NT.Teleport.</summary>
        private Vector3 MoveTo(PlayerComponentsContainer player, Vector3 target)
        {
            if (player.LadderClimb.IsClimbing) player.LadderClimb.Owner_TearOffLadder();

            Transform root = player.Root;
            CharacterController cc = player.CharacterController;
            cc.enabled = false;
            root.position = target;
            cc.enabled = true;
            player.PlayerController.ResetVelocities();
            Physics.SyncTransforms();

            TrainCarAnchor anchor = TrainCheats.TryTrain(out TrainAuthority train) && train.IsInsideAnyBoardingZone(target)
                ? train.ResolveBestAnchorAt(target)
                : null;
            if (anchor != null) player.TrainPassenger.Board(anchor);
            else if (player.TrainPassenger.CurrentAnchor != null) player.TrainPassenger.Disembark();

            if (root.TryGetComponent(out NetworkTransform nt) && nt.enabled && nt.CanCommitToTransform)
                nt.Teleport(target, root.rotation, root.localScale);

            Log($"local player → {target}");
            return target;
        }
    }
}
