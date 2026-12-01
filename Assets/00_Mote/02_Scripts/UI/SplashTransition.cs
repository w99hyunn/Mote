using System;
using UnityEngine;
namespace Mote.UI
{
    public sealed class SplashTransition : MonoBehaviour
    {
        private bool loading;
        public async void OnSplashFinished()
        {
            if(loading)return;
            loading=true;
            try {await SystemUI.LoadSceneAsync("Main");}
            catch(OperationCanceledException){}
        }
    }
}

