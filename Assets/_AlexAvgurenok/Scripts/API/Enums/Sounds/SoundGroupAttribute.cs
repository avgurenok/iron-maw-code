using System;

namespace Avgurenok.API
{
    /// <summary>
    /// Sound folder in the catalog, e.g. "Player/Footsteps/Metal". Editor only: drives the tree in the
    /// SFXType/UISoundType/MusicType dropdowns and the IRON MAW → Audio → Sound Catalog window.
    /// Never read at runtime; only instantiated via reflection.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SoundGroupAttribute : Attribute
    {
        public string Path { get; }

        /// <summary>Sound hint, shown in the dropdown tooltip and in the catalog.</summary>
        public string Note { get; set; }

        public SoundGroupAttribute(string path) => Path = path;
    }
}
