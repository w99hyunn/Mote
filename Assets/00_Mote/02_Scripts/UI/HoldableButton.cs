using System;
using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Mote.UI
{
    public sealed class HoldableButton : MobileButton
    {
        public event Action Held;
        private Coroutine pendingHold;
        private int? pressedPointer, heldPointer;

        public override void OnPointerDown(PointerEventData data)
        {
            base.OnPointerDown(data);
            if (data.button != PointerEventData.InputButton.Left || !IsInteractable() || pressedPointer.HasValue) return;
            pressedPointer = data.pointerId;
            heldPointer = null;
            pendingHold = StartCoroutine(WaitForHold(data, data.position));
        }

        private IEnumerator WaitForHold(PointerEventData data, Vector2 start)
        {
            yield return new WaitForSecondsRealtime(.4f);
            pendingHold = null;
            float tolerance = EventSystem.current.pixelDragThreshold;
            if (!IsInteractable() || data.dragging || (data.position - start).sqrMagnitude > tolerance * tolerance) yield break;
            heldPointer = pressedPointer;
            Held?.Invoke();
        }

        public override void OnPointerUp(PointerEventData data)
        {
            base.OnPointerUp(data);
            if (data.button == PointerEventData.InputButton.Left && pressedPointer == data.pointerId)
            {
                CancelHold();
                pressedPointer = null;
            }
        }

        public override void OnPointerExit(PointerEventData data)
        {
            base.OnPointerExit(data);
            if (pressedPointer == data.pointerId) CancelHold();
        }

        public override void OnPointerClick(PointerEventData data)
        {
            if (heldPointer == data.pointerId)
            {
                heldPointer = null;
                return;
            }
            base.OnPointerClick(data);
        }

        private void CancelHold()
        {
            if (pendingHold != null) StopCoroutine(pendingHold);
            pendingHold = null;
        }

        protected override void OnDisable()
        {
            CancelHold();
            pressedPointer = heldPointer = null;
            base.OnDisable();
        }
    }
}
