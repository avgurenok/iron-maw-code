using Avgurenok.API;
using System;
using System.Collections.Generic;

namespace Avgurenok.UI
{
    /// <summary>
    /// Stack of open sheets. Only the top one takes input. The bottom one is the menu's root.
    /// </summary>
    public sealed class UIPanelsOperator
    {
        public event Action OnChanged;

        private readonly List<UIPanel> _stack = new();
        private readonly bool _hideCovered;

        /// <param name="hideCovered">True: one sheet at a time (pause). False: slips lie over a visible sheet (main menu).</param>
        public UIPanelsOperator(bool hideCovered = false) => _hideCovered = hideCovered;

        public UIPanel Top => _stack.Count > 0 ? _stack[^1] : null;
        public bool IsInRoot => _stack.Count <= 1;
        public bool Contains(UIPanel panel) => panel != null && _stack.Contains(panel);

        /// <summary>Opens and shows the panel on top. A panel already in the stack moves to the top.</summary>
        /// <param name="reveal">False opens it unseen (caller hides it next), so it makes no appearing sound.</param>
        public void Open(UIPanel panel, bool reveal = true)
        {
            if (panel == null || Top == panel) return;
            _stack.Remove(panel);
            Cover(Top);
            _stack.Add(panel);
            panel.HandleOpen();
            if (reveal) panel.HandleShow();
            OnChanged?.Invoke();
        }

        /// <summary>Keeps an open panel in the stack but invisible (e.g. under a wait slip).</summary>
        public void Hide(UIPanel panel)
        {
            if (Contains(panel)) panel.HandleHide();
        }

        public void Show(UIPanel panel)
        {
            if (Contains(panel)) panel.HandleShow();
        }

        /// <summary>Closes the top panel. Never closes the root.</summary>
        public void Back()
        {
            if (_stack.Count > 1) Close(Top);
        }

        /// <summary>Closes the panel wherever it is in the stack; false if it was not open.</summary>
        public bool Close(UIPanel panel)
        {
            int index = panel != null ? _stack.IndexOf(panel) : -1;
            if (index < 0) return false;

            bool wasTop = index == _stack.Count - 1;
            _stack.RemoveAt(index);
            panel.HandleClose();
            if (wasTop) Uncover(Top);
            OnChanged?.Invoke();
            return true;
        }

        public void ReturnToRoot()
        {
            while (_stack.Count > 1) Close(Top);
            Show(Top);
        }

        public void CloseAll()
        {
            while (_stack.Count > 0) Close(Top);
        }

        private void Cover(UIPanel panel)
        {
            if (panel == null) return;
            panel.HandleDisableInput();
            if (!_hideCovered) return;
            panel.HandleHide();
            panel.gameObject.SetActive(false);
        }

        private void Uncover(UIPanel panel)
        {
            if (panel == null) return;
            if (_hideCovered)
            {
                panel.gameObject.SetActive(true);
                panel.HandleShow();
                return;
            }
            panel.HandleEnableInput();
        }
    }
}
