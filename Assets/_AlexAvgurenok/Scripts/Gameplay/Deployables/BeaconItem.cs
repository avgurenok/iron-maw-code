using Unity.Netcode;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Carried Carrier beacon: a lattice mast with a lamp, installed on a train car or on the ground (DeployableItem flow).
    /// Carries its lamp color (BeaconPalette index, chosen by the shop spot it was bought from) to the mount and back.
    /// </summary>
    public class BeaconItem : DeployableItem, IShopVariant
    {
        [SerializeField, Min(0f), Tooltip("Lamp glass (unlit) brightness while carried / on display.")]
        private float _lampEmission = 2.5f;
        [SerializeField, Tooltip("Lamp glass center in the mesh's space (origin = floor center), for the display light.")]
        private float _lampLocalHeight = 2.2f;

        private readonly NetworkVariable<byte> _color = new(
            BeaconPalette.Default, NetworkVariableReadPermission.Everyone, NetworkVariableWritePermission.Server);

        private byte _pendingColor = BeaconPalette.Default;
        private MaterialPropertyBlock _block;
        private Renderer[] _renderers;

        /// <summary>Server, before Spawn (purchase, dismantle).</summary>
        public void Server_SetColor(byte index) => _pendingColor = index;

        public override void OnNetworkSpawn()
        {
            base.OnNetworkSpawn();
            if (IsServer) _color.Value = _pendingColor;
            _color.OnValueChanged += OnColorChanged;
            ApplyColor();
        }

        public override void OnNetworkDespawn()
        {
            base.OnNetworkDespawn();
            _color.OnValueChanged -= OnColorChanged;
        }

        private void OnColorChanged(byte _, byte __) => ApplyColor();

        private void ApplyColor()
        {
            _block ??= new MaterialPropertyBlock();
            _renderers ??= GetComponentsInChildren<Renderer>(true);
            BeaconPalette.ApplyToLamp(_renderers, BeaconPalette.Get(_color.Value), _lampEmission, _block);
        }

        protected override void Server_ConfigureMount(NetworkObject mount)
        {
            if (mount.TryGetComponent(out BeaconMount beacon)) beacon.Server_SetColor(_color.Value);
            else Debug.LogError($"[{nameof(BeaconItem)}] {mount.name} has no {nameof(BeaconMount)}.", this);
        }

        // ─── IShopVariant ────────────────────────────────────────────────────

        /// <summary>Tints the vitrine copy and lights it: a flickering lamp and a small point light (user 2026-11-30:
        /// the crew should see what the beacon does before buying).</summary>
        public void ApplyToDisplay(Renderer[] renderers, ulong shopSeed, ShopCategory category, int spot)
        {
            Color color = BeaconPalette.Get(BeaconPalette.ForShopSpot(shopSeed, category, spot));
            BeaconPalette.ApplyToLamp(renderers, color, _lampEmission, new MaterialPropertyBlock());
            if (renderers.Length == 0 || renderers[0] == null) return;

            Transform mesh = renderers[0].transform;
            var lightGo = new GameObject("DisplayLampLight");
            lightGo.transform.SetParent(mesh, false);
            lightGo.transform.localPosition = new Vector3(0f, _lampLocalHeight, 0f);
            var lamp = lightGo.AddComponent<Light>();
            lamp.type = LightType.Point;
            lamp.color = color;
            // Same light as the installed beacon (BeaconMount prefab's LampLight).
            Light reference = MountPrefab != null && MountPrefab.TryGetComponent(out BeaconMount mount) ? mount.LampLight : null;
            if (reference == null)
            {
                // Seen once in the Editor after a builder rebuild of the prefabs (stale mount reference); the saved assets are correct.
                Debug.LogWarning($"[{nameof(BeaconItem)}] {name}: no BeaconMount LampLight on the mount prefab; the display stays unlit.", this);
                Destroy(lightGo);
                return;
            }
            lamp.intensity = reference.intensity;
            lamp.range = reference.range;
            lamp.shadows = LightShadows.None;
            // Same fog glow as the installed beacon's LampLight (user 2026-12-01: intensity 4, no fog shadows).
            var fog = lightGo.AddComponent<FogLightResponse>();
            fog.FogIntensity = 4f;
            fog.FogShadows = false;
            lightGo.AddComponent<BeaconDisplayGlow>().Setup(renderers, lamp, color, _lampEmission,
                unchecked((int)shopSeed) + spot * 7 + (int)category);
        }

        public void Server_SetShopVariant(ulong shopSeed, ShopCategory category, int spot) =>
            Server_SetColor(BeaconPalette.ForShopSpot(shopSeed, category, spot));
    }
}
