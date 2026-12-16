using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// 1-bit bitmap font for printed sheets: one byte per glyph row, most significant bit = leftmost pixel.
    /// Baked from PxPlus_IBM_VGA8 (8x16, CP437 symbols included) by IRON MAW/Paper/Rebuild Paper &amp; Printer.
    /// A bitmap instead of TMP: the sheet is a CPU texture drawn once, crisp at 360p and identical everywhere.
    /// </summary>
    public class PaperFontSO : ScriptableObject
    {
        [SerializeField] private string _charset = string.Empty;
        [SerializeField, Range(1, 8)] private int _cellWidth = 8;
        [SerializeField, Min(1)] private int _cellHeight = 16;
        [SerializeField, HideInInspector] private byte[] _rows = System.Array.Empty<byte>();

        private Dictionary<char, int> _lookup;

        public int CellWidth => _cellWidth;
        public int CellHeight => _cellHeight;

        public bool Has(char c) => IndexOf(c) >= 0;

        /// <summary>Pixel of glyph <paramref name="c"/> at column x, row y (top-down). Unknown glyphs read as empty.</summary>
        public bool Pixel(char c, int x, int y)
        {
            int index = IndexOf(c);
            if (index < 0 || (uint)x >= (uint)_cellWidth || (uint)y >= (uint)_cellHeight) return false;
            return (_rows[index * _cellHeight + y] & (0x80 >> x)) != 0;
        }

        /// <summary>Tight ink box of a glyph in cell pixels; false for blanks and unknown glyphs.</summary>
        public bool TryGetInkBounds(char c, out RectInt bounds)
        {
            int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
            for (int y = 0; y < _cellHeight; y++)
            for (int x = 0; x < _cellWidth; x++)
            {
                if (!Pixel(c, x, y)) continue;
                minX = Mathf.Min(minX, x); maxX = Mathf.Max(maxX, x);
                minY = Mathf.Min(minY, y); maxY = Mathf.Max(maxY, y);
            }
            bounds = maxX < 0 ? default : new RectInt(minX, minY, maxX - minX + 1, maxY - minY + 1);
            return maxX >= 0;
        }

        private int IndexOf(char c)
        {
            if (_lookup == null)
            {
                _lookup = new Dictionary<char, int>(_charset.Length);
                for (int i = 0; i < _charset.Length; i++) _lookup[_charset[i]] = i;
            }
            return _lookup.TryGetValue(c, out int index) ? index : -1;
        }

#if UNITY_EDITOR
        public void EditorSetData(string charset, int cellWidth, int cellHeight, byte[] rows)
        {
            _charset = charset;
            _cellWidth = cellWidth;
            _cellHeight = cellHeight;
            _rows = rows;
            _lookup = null;
        }
#endif
    }
}
