using System.Collections.Generic;
using UnityEngine;

namespace Avgurenok.Gameplay
{
    /// <summary>
    /// TSV table: <c>english \t translation \t max \t note</c>. Line 1 is a header; '#' lines are comments.
    /// "\n" in a cell is a line break. Empty translation = not translated yet (English shows).
    /// <c>max</c> = character budget per line (monospace font, so characters = pixels); 0 = unchecked.
    /// </summary>
    public static class LocTable
    {
        public readonly struct Row
        {
            public readonly string English;
            public readonly string Translation;
            public readonly int Max;
            public readonly string Note;
            public readonly int LineNumber;

            public Row(string english, string translation, int max, string note, int lineNumber)
            {
                English = english;
                Translation = translation;
                Max = max;
                Note = note;
                LineNumber = lineNumber;
            }
        }

        public static Dictionary<string, string> Parse(string tsv, string source)
        {
            var table = new Dictionary<string, string>();
            foreach (Row row in Rows(tsv, source))
            {
                if (string.IsNullOrEmpty(row.Translation)) continue;
                if (!table.TryAdd(row.English, row.Translation))
                    Debug.LogError($"[Loc] {source}:{row.LineNumber} duplicate key '{row.English}'.");
            }
            return table;
        }

        public static IEnumerable<Row> Rows(string tsv, string source)
        {
            string[] lines = tsv.Replace("\r\n", "\n").Split('\n');
            for (int i = 1; i < lines.Length; i++)
            {
                string line = lines[i];
                if (line.Length == 0 || line[0] == '#') continue;
                string[] cells = line.Split('\t');
                if (cells[0].Length == 0)
                {
                    Debug.LogError($"[Loc] {source}:{i + 1} empty key.");
                    continue;
                }
                if (HasCyrillic(cells[0]))
                    Debug.LogError($"[Loc] {source}:{i + 1} key holds Cyrillic: missing tab between english and translation?");
                int max = 0;
                if (cells.Length > 2 && cells[2].Length > 0 && !int.TryParse(cells[2], out max))
                    Debug.LogError($"[Loc] {source}:{i + 1} bad max '{cells[2]}'.");
                yield return new Row(Unescape(cells[0]), cells.Length > 1 ? Unescape(cells[1]) : string.Empty,
                    max, cells.Length > 3 ? cells[3] : string.Empty, i + 1);
            }
        }

        private static bool HasCyrillic(string text)
        {
            foreach (char ch in text) if (ch >= 'Ѐ' && ch <= 'ӿ') return true;
            return false;
        }

        public static string Escape(string text) => text.Replace("\\", "\\\\").Replace("\n", "\\n").Replace("\t", "\\t");

        private static string Unescape(string cell) =>
            cell.IndexOf('\\') < 0 ? cell : cell.Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\\", "\\");
    }
}
