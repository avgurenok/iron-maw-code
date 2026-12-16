using Avgurenok.API;
using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;

namespace Avgurenok.UI
{
    public class TerminalHistory : ITerminalHistory
    {
        public RectTransform History { get; }
        private readonly RectTransform _inputLine;
        private readonly UIConfig _UIConfig;
        private readonly ICoroutinePerformer _performer;
        private readonly IDefaultRandomProvider _random;

        public TerminalHistory(
            RectTransform history,
            RectTransform inputLine,
            UIConfig UIConfig,
            ICoroutinePerformer performer,
            IDefaultRandomProvider random = null)
        {
            History = history != null ? history : throw new ArgumentNullException(nameof(history));
            _inputLine = inputLine != null ? inputLine : throw new ArgumentNullException(nameof(inputLine));
            _UIConfig = UIConfig ?? throw new ArgumentNullException(nameof(UIConfig));
            _performer = performer ?? throw new ArgumentNullException(nameof(performer));
            _random = random ?? new UnityRandomProvider();
        }

        public Coroutine Clear()
        {
            if (_performer == null)
                throw new System.InvalidOperationException("Coroutine performer is not set.");
            return _performer.Run(Clearing());
        }

        public IReadOnlyList<Transform> GetChilds() => GetChildsInternal();

        private IEnumerator Clearing()
        {
            var childs = GetChildsInternal();
            bool findClearingLine = false;

            while (childs.Count > 0)
            {
                int victimIndex = _random.Range(0, childs.Count);
                var child = childs[victimIndex];

                if (child.gameObject == _inputLine.gameObject)
                {
                    childs.RemoveAt(victimIndex);
                    continue;
                }

                if (child.TryGetComponent(out TMP_Text text) &&
                    text.name == TextDictionary.Get(Text.ClearingScreenText, false))
                {
                    findClearingLine = true;
                    childs.RemoveAt(victimIndex);
                    continue;
                }

                GameObject.Destroy(child.gameObject);
                childs.RemoveAt(victimIndex);

                if (childs.Count > 0)
                {
                    int newVictimIndex = _random.Range(0, childs.Count);
                    var child2 = childs[newVictimIndex];
                    GameObject.Destroy(child2.gameObject);
                    childs.RemoveAt(newVictimIndex);
                }
                yield return new WaitForSeconds(_UIConfig.ClearingDelaySeconds);
            }

            if (findClearingLine)
            {
                var allChilds = GetChildsInternal();
                foreach (var child in allChilds)
                    if (child.TryGetComponent(out TMP_Text text) &&
                        text.name == TextDictionary.Get(Text.ClearingScreenText, false))
                    {
                        GameObject.Destroy(child.gameObject);
                    }
            }
        }

        private List<Transform> GetChildsInternal()
        {
            var count = History.childCount;
            var childs = new List<Transform>(count);
            for (int i = History.childCount - 1; i >= 0; i--)
                childs.Add(History.GetChild(i));
            return childs;
        }

    }
}