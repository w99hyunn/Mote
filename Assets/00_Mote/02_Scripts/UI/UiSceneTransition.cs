using UnityEngine;
using UnityEngine.SceneManagement;
namespace Mote.UI
{
    public sealed class UiSceneTransition : MonoBehaviour
    {
        [SerializeField] private LoginPassage passage;
        private bool loading;

        internal async Awaitable LoadAsync(string scene, LoginPassage coveredPassage)
        {
            if(loading)return;
            loading=true;
            gameObject.SetActive(true);
            var outgoing = SceneScreen.Current;
            var previous = outgoing ? outgoing.gameObject.scene : SceneManager.GetActiveScene();
            (bool input, bool audio) suspended = default;
            bool didSuspend = false;
            try
            {
                passage.Depart(coveredPassage);
                await passage.CoverForArrival(accelerate: false);
                await Awaitable.EndOfFrameAsync(destroyCancellationToken);
                // Additive activation overlaps both screens for a frame; hand input/audio over first.
                if (outgoing)
                {
                    suspended = outgoing.Suspend();
                    didSuspend = true;
                }
                var operation = SceneManager.LoadSceneAsync(scene, LoadSceneMode.Additive);
                await Awaitable.FromAsyncOperation(operation,destroyCancellationToken);
                for(int i=0;i<SceneManager.sceneCount;i++)
                {
                    var loaded=SceneManager.GetSceneAt(i);
                    if(loaded.name==scene && loaded.handle!=previous.handle)
                    { SceneManager.SetActiveScene(loaded); break; }
                }
                if (outgoing) await outgoing.ReleaseContentAsync();
                if(previous.name!="System")
                    await Awaitable.FromAsyncOperation(SceneManager.UnloadSceneAsync(previous),destroyCancellationToken);
                var incoming = SceneScreen.Current;
                if (incoming && incoming.gameObject.scene == SceneManager.GetActiveScene())
                    await incoming.PrepareForRevealAsync();
                await Awaitable.NextFrameAsync(destroyCancellationToken);
                passage.Reveal();
                while (passage.enabled) await Awaitable.NextFrameAsync(destroyCancellationToken);
            }
            finally {
                if (didSuspend && outgoing) outgoing.Restore(suspended);
                loading=false;gameObject.SetActive(false);
            }
        }
    }
}
