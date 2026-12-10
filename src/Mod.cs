using System;
using UnityEngine;

namespace QuickSave
{
    public sealed class Mod : IMod
    {
        private const string LogTag = "[QuickSave] ";

        private static GameObject root;

        public void Init(ModManifest manifest)
        {
            try
            {
                Debug.Log(LogTag + "Init: " + (manifest != null ? manifest.ID : "<null>"));
            }
            catch (Exception ex)
            {
                Debug.LogError(LogTag + "Init error: " + ex);
            }
        }

        public void OnEnable()
        {
            try
            {
                if (root == null)
                {
                    root = new GameObject("QuickSave.Overlay");
                    UnityEngine.Object.DontDestroyOnLoad(root);
                    root.AddComponent<QuickSaveController>();
                    Debug.Log(LogTag + "Overlay created and controller attached.");
                }
                else
                {
                    Debug.Log(LogTag + "Overlay already exists, reusing.");
                }
                Debug.Log(LogTag + "Enabled. S = save, L = load (10 slots).");
            }
            catch (Exception ex)
            {
                // 绝不往外抛：否则加载器会认为模组启用失败（IsEnabled=false）。
                Debug.LogError(LogTag + "OnEnable error: " + ex);
            }
        }

        public void OnDisable()
        {
            try
            {
                if (root != null)
                {
                    UnityEngine.Object.Destroy(root);
                    root = null;
                }
                Debug.Log(LogTag + "Disabled.");
            }
            catch (Exception ex)
            {
                Debug.LogError(LogTag + "OnDisable error: " + ex);
            }
        }
    }
}
