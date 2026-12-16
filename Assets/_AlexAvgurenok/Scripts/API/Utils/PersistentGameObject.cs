using System;
using UnityEngine;

namespace Avgurenok.API
{
    [DefaultExecutionOrder(-1500)]
    [Obsolete]
    public class PersistentGameObject : MonoBehaviour
    {
        [SerializeField] private string _persistentId;

        private void Awake()
        {
            var existingObjects = UnityEngine.Object.FindObjectsByType<PersistentGameObject>();
            foreach (var obj in existingObjects)
            {
                if (obj != this && obj._persistentId == _persistentId)
                {
                    Destroy(gameObject);
                    return;
                }
            }

            DontDestroyOnLoad(gameObject);
        }
    }
}