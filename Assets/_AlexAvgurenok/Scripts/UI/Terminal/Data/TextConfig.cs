using TMPro;
using UnityEngine;

namespace Avgurenok.API
{
    public record TextConfig
    (
        TMP_Text LinePrefab,
        TMP_Text IndentPrefab,
        Color DefaultColor,
        Color ErrorColor
    );
}