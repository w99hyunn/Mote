using UnityEngine;

namespace DoHwa.Planet
{
    [RequireComponent(typeof(Animation))]
    public sealed class InsectFlight : MonoBehaviour
    {
        private Animation flight;

        private void Awake()
        {
            TryGetComponent<Animation>(out var animation);
            flight = animation;
        }

        private void Start()
        {
            var state = flight[flight.clip.name];

            transform.localRotation *= Quaternion.AngleAxis(Random.Range(0f, 360f), Vector3.up);
            state.speed = Random.Range(.84f, 1.16f);
            flight.Play(state.name);
            state.normalizedTime = Random.value;
            flight.Sample();
        }
    }
}
