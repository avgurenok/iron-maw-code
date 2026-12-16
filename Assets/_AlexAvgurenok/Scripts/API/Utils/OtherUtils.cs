using System;
using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Avgurenok.API
{
    public static class OtherUtils
    {
        public static T GetOrFindInChildren<T>(ref T field, Component owner) where T : Component
        {
            if (field == null) field = owner.GetComponentInChildren<T>(true);
            return field;
        }
        public static T GetOrFindInParent<T>(ref T field, Component owner)
        {
            if (field == null) field = owner.GetComponentInParent<T>(true);
            return field;
        }
        public static T GetOrFind<T>(ref T field, Component owner) where T : Component
        {
            if (field == null) field = owner.GetComponent<T>();
            return field;
        }
        public static bool IsPointerOverMyUIObject<T>(in T myUIObject, GraphicRaycaster myCanvasRaycaster, IInputReadService inputQuery) where T : UIBehaviour
        {
            if (myUIObject == null) return false;
            if (myCanvasRaycaster == null)
            {
                Debug.LogWarning("GraphicRaycaster is null. Provide a raycaster for the Canvas containing the UI object.");
                return false;
            }
            if (inputQuery == null) { Debug.LogWarning("InputQuery is null."); return false; }

            List<RaycastResult> results = new();
            myCanvasRaycaster.Raycast(inputQuery.PointerEventData, results);

            Transform myTransform = myUIObject.transform;

            foreach (var r in results)
            {
                var catchedGameObject = r.gameObject;
                if (catchedGameObject == null) continue;

                if (catchedGameObject.transform.IsChildOf(myTransform) || catchedGameObject == myUIObject)
                    return true;
            }
            return false;
        }

        public static IEnumerator SynchronizingText(TMP_Text operable, TMP_Text target)
        {
            yield return null;
            yield return new WaitForEndOfFrame();
            SyncTextWithAnother(operable, target);
        }

        public static void AddToLists(List<object> operables, params ITypedList[] lists)
        {
            if (operables == null) throw new ArgumentNullException(nameof(operables));
            if (lists == null) throw new ArgumentNullException(nameof(lists));

            foreach (var operable in operables)
            {
                foreach (var list in lists)
                {
                    if (list == null) continue;

                    Type itemType = list.ItemType;
                    if (itemType.IsInstanceOfType(operable))
                        list.Add(operable);

                    if (operable == null)
                        if (!itemType.IsValueType || Nullable.GetUnderlyingType(itemType) != null)
                        {
                            Type operableType = operable.GetType();
                            if (itemType.IsAssignableFrom(operableType))
                                try { list.Add(operable); }
                                catch (Exception ex) { Debug.LogError(ex); }
                        }

                }
            }
        }

        private static void SyncTextWithAnother(TMP_Text operable, TMP_Text target)
        {
            if (operable == null || target == null) return;

            operable.font = target.font;
            operable.fontSize = target.fontSize;
            operable.fontStyle = target.fontStyle;
            operable.extraPadding = target.extraPadding;
            operable.richText = target.richText;
            operable.alignment = target.alignment;
            operable.fontSharedMaterial = target.fontSharedMaterial;

            operable.ForceMeshUpdate();
        }

    }
}