using System.Collections.Generic;
using Avgurenok.API;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// Trash trail stake: signal-paper sheets nailed to a log. Local only (never networked): every client builds the
    /// same stakes from the leg seed, so Dress must only use the passed RNG. The outer face prints a LandmarkNotes text.
    /// Built by LandmarkKitBuilder.
    /// </summary>
    public sealed partial class TrailStake : MonoBehaviour
    {
        private static readonly int BaseMapId = Shader.PropertyToID("_BaseMap");
        private static readonly int BaseColorId = Shader.PropertyToID("_BaseColor");

        // One texture per note text: stakes repeat the same small pool.
        [AutoStaticsCleanup]
        private static readonly Dictionary<string, Texture2D> Prints = new();

        [SerializeField, RequiredValue] private PaperFontSO _font;
        [SerializeField] private Transform[] _sheets = System.Array.Empty<Transform>();
        [SerializeField] private MeshRenderer[] _prints = System.Array.Empty<MeshRenderer>();
        [SerializeField] private Transform[] _nails = System.Array.Empty<Transform>();
        [Tooltip("Sheet jitter: x/y shift in m, roll in degrees.")]
        [SerializeField] private Vector3 _sheetJitter = new(0.03f, 0.08f, 12f);

        public void Dress(DeterministicRNG rng)
        {
            var block = new MaterialPropertyBlock();
            for (int i = 0; i < _sheets.Length; i++)
            {
                Transform sheet = _sheets[i];
                sheet.localPosition += new Vector3(rng.Range(-_sheetJitter.x, _sheetJitter.x), rng.Range(-_sheetJitter.y, _sheetJitter.y), 0f);
                sheet.localRotation = Quaternion.Euler(0f, 0f, rng.Range(-_sheetJitter.z, _sheetJitter.z));

                if (i < _nails.Length && _nails[i] != null)
                {
                    // Near the top edge, driven in a little crooked, head turned at random.
                    Transform nail = _nails[i];
                    nail.localPosition = new Vector3(rng.Range(-0.07f, 0.07f), rng.Range(0.12f, 0.17f), nail.localPosition.z);
                    nail.localRotation = Quaternion.Euler(rng.Range(-14f, 14f), rng.Range(-14f, 14f), rng.Range(0f, 360f));
                }

                if (i >= _prints.Length || _prints[i] == null) continue;
                Texture2D print = Print(LandmarkNotes.Pick(rng));
                if (print == null) continue;
                _prints[i].GetPropertyBlock(block);
                block.SetTexture(BaseMapId, print);
                block.SetColor(BaseColorId, Color.white);
                _prints[i].SetPropertyBlock(block);
            }
        }

        private Texture2D Print(string note)
        {
            if (Prints.TryGetValue(note, out Texture2D cached) && cached != null) return cached;
            if (_font == null) { Debug.LogError($"[{nameof(TrailStake)}] No paper font on {name}.", this); return null; }
            string text = PaperSheetArt.SanitizeNote(note);
            Texture2D texture = PaperSheetArt.Render(new PaperContent
            {
                Kind = PaperKind.TrailNote, Seed = text.GetHashCode(), NoteText = new Unity.Collections.FixedString512Bytes(text),
            }, _font);
            Prints[note] = texture;
            return texture;
        }
    }
}
