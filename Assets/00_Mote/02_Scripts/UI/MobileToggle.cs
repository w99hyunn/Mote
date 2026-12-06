using UnityEngine;
using UnityEngine.UI;

namespace Mote.UI
{
    public sealed class MobileToggle : Toggle
    {
        [SerializeField] private Animation pressFeedback;
        private SelectablePressMotion pressMotion;

        protected override void Awake()
        {
            base.Awake();
            pressMotion.Initialize(pressFeedback);
        }

        protected override void DoStateTransition(SelectionState state, bool instant)
        {
            base.DoStateTransition(state, instant);
            pressMotion.Apply(state == SelectionState.Pressed, state == SelectionState.Disabled);
        }

        protected override void OnDisable()
        {
            base.OnDisable();
            pressMotion.Reset();
        }
    }
}
