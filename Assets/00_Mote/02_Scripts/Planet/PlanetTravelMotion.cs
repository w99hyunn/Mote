using UnityEngine;

namespace DoHwa.Planet
{
    public sealed class PlanetTravelMotion : ScriptableObject
    {
        [SerializeField] private AnimationCurve zoomOut, defocus, departureOpacity;
        [SerializeField] private float swapTime, returnTime, duration;
        internal float SwapTime => swapTime;
        internal float ReturnTime => returnTime;
        internal float Duration => duration;
        internal float ZoomAt(float time) => zoomOut.Evaluate(time);
        internal float BlurAt(float time) => defocus.Evaluate(time);
        internal float OldWorldAt(float time) => departureOpacity.Evaluate(time);
    }
}
