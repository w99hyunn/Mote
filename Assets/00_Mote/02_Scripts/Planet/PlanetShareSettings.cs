using UnityEngine;

namespace Mote.Planet
{
    [CreateAssetMenu(menuName = "Mote/Planet Share Settings")]
    public sealed class PlanetShareSettings : ScriptableObject
    {
        [Tooltip("Instagram 스토리 공유에 사용할 Meta 앱의 숫자 ID")]
        [SerializeField] private string metaAppId;

        internal string MetaAppId => metaAppId?.Trim();
    }
}
