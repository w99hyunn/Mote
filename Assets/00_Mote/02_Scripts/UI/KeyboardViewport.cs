using System;
using UnityEngine;

namespace DoHwa.UI
{
    internal static class KeyboardViewport
    {
        internal static event Action Changed;
        internal static float BottomFraction { get; private set; }

        private static void SetFraction(float value)
        {
            if (Mathf.Approximately(value, BottomFraction)) return;
            BottomFraction = value;
            Changed?.Invoke();
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            Changed = null;
            BottomFraction = 0f;
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        [UnityEngine.Scripting.Preserve]
        private sealed class Listener : AndroidJavaProxy
        {
            internal Listener() : base("com.openframe.mote.MoteGameActivity$KeyboardListener") { }

            [UnityEngine.Scripting.Preserve]
            public void changed(float height) =>
                UnityEngine.Android.AndroidApplication.InvokeOnUnityMainThread(() => SetFraction(height));
        }

        private static Listener listener;
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Listen()
        {
            listener = new Listener();
            UnityEngine.Android.AndroidApplication.currentActivity.Call("setKeyboardListener", listener);
        }
#elif UNITY_IOS && !UNITY_EDITOR
        private delegate void FrameChanged(float fraction);
        [System.Runtime.InteropServices.DllImport("__Internal")]
        private static extern void MoteObserveKeyboard(FrameChanged callback);
        private static System.Threading.SynchronizationContext unityContext;
        private static readonly FrameChanged frameChanged = KeyboardChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void Listen()
        {
            unityContext = System.Threading.SynchronizationContext.Current;
            MoteObserveKeyboard(frameChanged);
        }

        [AOT.MonoPInvokeCallback(typeof(FrameChanged))]
        private static void KeyboardChanged(float fraction) =>
            unityContext.Post(_ => SetFraction(fraction), null);
#endif

        internal static void SetBottom(RectTransform viewport, float fraction)
        {
            var anchor = viewport.anchorMin;
            if (Mathf.Approximately(anchor.y, fraction)) return;
            anchor.y = fraction;
            viewport.anchorMin = anchor;
        }
    }
}
