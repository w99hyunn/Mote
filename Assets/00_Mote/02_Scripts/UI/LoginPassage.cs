using UnityEngine;
using UnityEngine.UI;

namespace Mote.UI
{
    public sealed class LoginPassage : MonoBehaviour
    {
        [SerializeField] private RawImage passageSurface;
        private static readonly int Clock = Shader.PropertyToID("_Clock");
        private static readonly int Fill = Shader.PropertyToID("_Fill");
        private static readonly int Clear = Shader.PropertyToID("_Clear");
        private Material passageInk;
        private float startedAt, coverage, reveal;
        private bool arriving, revealing;

        private void Awake()
        {
            passageInk = new Material(passageSurface.material);
            passageSurface.material = passageInk;
        }

        internal void Depart(LoginPassage coveredPassage = null)
        {
            // A restored login hands the already covered frame to the persistent System canvas.
            startedAt = coveredPassage ? coveredPassage.startedAt : Time.unscaledTime;
            coverage = coveredPassage ? coveredPassage.coverage : 0f;
            reveal = 0f;
            arriving = revealing = false;
            passageInk.SetFloat(Clock, Time.unscaledTime - startedAt);
            passageInk.SetFloat(Fill, Mathf.SmoothStep(0f, 1f, coverage));
            passageInk.SetFloat(Clear, 0f);
            enabled = true;
            passageSurface.enabled = true;
        }

        internal async Awaitable CoverForArrival(bool accelerate = true)
        {
            arriving = accelerate;
            while (passageSurface.enabled && coverage < 1f)
                await Awaitable.NextFrameAsync(destroyCancellationToken);
        }

        internal void Reveal() => revealing = true;

        private void Update()
        {
            float age = Time.unscaledTime - startedAt;
            float dt = Time.unscaledDeltaTime;
            if (!revealing && age > (arriving ? 0f : .10f))
                coverage = Mathf.MoveTowards(coverage, 1f, dt * (arriving ? 6.5f : 1.15f));
            if (revealing)
                reveal = Mathf.MoveTowards(reveal, 1f, dt / .52f);
            passageInk.SetFloat(Clock, age);
            passageInk.SetFloat(Fill, Mathf.SmoothStep(0f, 1f, coverage));
            passageInk.SetFloat(Clear, Mathf.SmoothStep(0f, 1f, reveal));
            if (reveal >= 1f) enabled = passageSurface.enabled = false;
        }

        private void OnDestroy()
        {
            if (passageInk) Destroy(passageInk);
        }
    }
}
