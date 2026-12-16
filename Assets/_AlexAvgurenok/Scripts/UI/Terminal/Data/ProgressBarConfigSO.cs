using UnityEngine;

namespace Avgurenok.API
{
    [CreateAssetMenu(menuName = "Scriptable Objects/ProgressBarConfig", fileName = "ProgressBarConfig")]
    public class ProgressBarConfigSO : ScriptableObject
    {
        public string LeftBracket => _leftBracket;
        public string RightBracket => _rightBracket;
        public char FilledChar => _filledChar;
        public char EmptyChar => _emptyChar;
        public int Width => _width;

        public bool ShowPercent => _showPercent;
        public string PercentFormat => _percentFormat;
        public bool ShowETA => _showETA;
        public string ReportOnTheRight => _reportOnTheRight;

        public float DefaultDuration => _defaultDuration;
        public bool AllowFakeStalls => _allowFakeStalls;
        public float StallChancePerSecond => _stallChancePerSecond;
        public float MinStallDuration => _minStallDuration;
        public float MaxStallDuration => _maxStallDuration;

        [SerializeField] private string _leftBracket = "[";
        [SerializeField] private string _rightBracket = "]";
        [SerializeField] private char _filledChar = '■';
        [SerializeField] private char _emptyChar = ' ';
        [SerializeField] private int _width = 20;

        [SerializeField] private bool _showPercent = true;
        [SerializeField] private string _percentFormat = "F0";
        [SerializeField] private bool _showETA = false;
        [SerializeField] private string _reportOnTheRight = null;

        [SerializeField] private float _defaultDuration = 1.14f;

        // --- new: fake stalls / hangs ---
        [SerializeField] private bool _allowFakeStalls = true;
        [Range(0f, 5f)][SerializeField] private float _stallChancePerSecond = 0.12f;
        [SerializeField] private float _minStallDuration = 0.05f;
        [SerializeField] private float _maxStallDuration = 1.2f;
    }
}