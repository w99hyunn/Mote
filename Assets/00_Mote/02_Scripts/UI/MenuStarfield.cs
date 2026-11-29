using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.UI
{
    public sealed class MenuStarfield : MonoBehaviour
    {
        [SerializeField] private RawImage[] stars;
        [SerializeField, Range(0f, 1f)] private float flight;

        private void Update()
        {
            float time = Time.unscaledTime;
            for (int i = 0; i < stars.Length; i++)
            {
                float wave = .5f + .5f * Mathf.Sin(time * (.96f + i % 7 * .17f) + i * 2.39996f);
                float glow = wave * wave * wave * wave;
                RawImage star = stars[i];
                star.canvasRenderer.SetAlpha(Mathf.Lerp(.12f + .88f * glow, .55f + .45f * glow, flight));
                float size = .7f + .45f * glow;
                star.rectTransform.localScale = new Vector3(size * (1f - .18f * flight), size * (1f + .28f * flight), 1f);
            }
        }
    }
}
