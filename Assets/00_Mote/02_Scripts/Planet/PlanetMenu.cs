using System;
using System.Threading.Tasks;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetMenu : MonoBehaviour
    {
        [SerializeField] private PlanetView globe;
        [SerializeField] private UiPanelReveal dock, utilities, shade, decorate, visit, journal, placement;
        [SerializeField] private TMP_Text header;
        [SerializeField] private Button editButton;
        [SerializeField] private RectTransform bottomArea, panelArea, settingsContent;
        [SerializeField] private Image bannerSlot;
        [SerializeField] private RectTransform bannerSafeArea;
        [SerializeField] private GameObject bannerSpace;

        public void SetBannerVisible(bool visible)
        {
            bannerSpace.SetActive(visible);
            bannerSlot.gameObject.SetActive(visible);
            ApplyBottomInset();
        }
        [SerializeField] private UiPanelReveal[] shelves;
        [SerializeField] private Button[] shelfTabs;
        [SerializeField] private TMP_Text dockAction;
        [SerializeField] private UiPanelReveal giftSheet, utilityToggle;
        [SerializeField] private UiPanelReveal placeComposer;
        [SerializeField] private UiPanelReveal sharePanel;
        [SerializeField] private PlanetShare share;
        [SerializeField] private Button placeDismiss;
        private PlanetData data = new();
        [SerializeField] private PlanetDecorationController decorationController;
        [SerializeField] private PlanetGuestbookController guestbookController;
        [SerializeField] private PlanetVisitController visitController;
        private bool busy;
        [SerializeField] private Image actionIcon;
        [SerializeField] private Sprite craftIcon, fruitIcon;
        [SerializeField] private Image[] dockSelections, dockGlyphs, shelfSelections, shelfGlyphs;
        [SerializeField] private Color selectedInk, idleInk;
        private int selectedShelf;
        private UiPanelReveal currentPanel;
        [SerializeField] private UiPanelReveal socialPanel;
        private bool utilitiesOpen;

        private bool Visiting => !string.IsNullOrEmpty(data.owner) && data.owner != PlanetApi.Player;
        private void OnEnable()
        {
            screen.BackHandler = HandleBack;
            KeyboardViewport.Changed += ApplyBottomInset;
            LocalizationSettings.SelectedLocaleChanged += RefreshHeadings;
            ApplyBottomInset();
            globe.SurfaceTapped += Tap;
            globe.TryTapDecoration += InspectGift;
            globe.DecorationHeld += WriteAt;
        }
        private void OnDisable()
        {
            decorationController.EndGrab(false);
            screen.BackHandler = null;
            KeyboardViewport.Changed -= ApplyBottomInset;
            LocalizationSettings.SelectedLocaleChanged -= RefreshHeadings;
            globe.SurfaceTapped -= Tap;
            globe.TryTapDecoration -= InspectGift;
            globe.DecorationHeld -= WriteAt;
        }
        [SerializeField] private SceneScreen screen;

        private void Start()
        {
            decorationController.Initialize();
            utilities.gameObject.SetActive(false);
            SetTab(dockSelections, dockGlyphs, selectedInk, -1);
            Shelf(0);
            Buttons();
            screen.Preparation = PrepareArrival();
        }

        private async Task PrepareArrival()
        {
            if (PlanetApi.Player != null)
            {
                _ = social.Warm();
                await PrepareHome();
            }
            if (this && isActiveAndEnabled)
            {
                globe.RevealArrival();
#if (UNITY_ANDROID || UNITY_IOS) && !UNITY_EDITOR
                StartCoroutine(HandleNotificationTaps());
#endif
            }
        }

        private System.Collections.IEnumerator HandleNotificationTaps()
        {
            var pause = new WaitForSecondsRealtime(.5f);
            while (true)
            {
                yield return pause;
                if (!Application.isFocused || SystemUI.IsSceneTransitionVisible || SystemUI.PopupCapturesInput ||
                    busy || IsTraveling || IsPlacementOpen || IsPlaceComposerOpen || currentPanel == decorate) continue;
                var player = PlanetApi.Player;
                if (player == null) continue;
                var tap = MobileDevicePush.TakeTap(player);
                if (tap == null) continue;
                if (tap.kind == "note")
                {
                    if (Visiting)
                    {
                        visitController.ReturnHome();
                        while (busy || IsTraveling) yield return null;
                        if (Visiting || player != PlanetApi.Player) continue;
                    }
                    guestbookController.OpenNotification(tap.Sequence);
                }
                else if (tap.kind == "request") OpenFriends();
                else
                {
                    OpenChats();
                    if (!string.IsNullOrEmpty(tap.peer)) social.OpenNotification(tap.peer, tap.Sequence);
                }
            }
        }

        private async Task PrepareHome()
        {
            var player = PlanetApi.Player;
            try
            {
                var home = PlanetApi.OwnPlanet;
                if (home != null && home.owner == player)
                {
                    ApplyPlanet(home);
                    if (Time.realtimeSinceStartup - PlanetApi.HomeReadTime < 60f) return;
                }
                var latest = await PlanetApi.Read(player);
                if (this && player == PlanetApi.Player && !globe.TravelProgress.HasValue && !Visiting) ApplyPlanet(latest);
            }
            catch (Exception error)
            {
                if (this) SystemUI.ShowNotice(MoteLocalization.Get("MyPlanet"), error.Message);
            }
        }

        private bool HandleBack()
        {
            if (currentPanel == null) return false;
            if (busy) return true;
            if (currentPanel == journal && guestbookController.CloseEntryMenu()) return true;
            if (currentPanel == sharePanel && share.TryGoBack()) return true;
            if (currentPanel == placement) decorationController.Palette();
            else Close();
            return true;
        }
        [SerializeField] private Animator hudFocus;
        private static readonly int FocusMotion = Animator.StringToHash("Focus motion");
        private static readonly int FocusSpeed = Animator.StringToHash("FocusSpeed");
        private static readonly int SettingsReturn = Animator.StringToHash("Settings return");
        private bool hudHidden;

        public void RevealAfterSettings()
        {
            hudHidden = false;
            hudFocus.Play(SettingsReturn, 0, 0f);
            hudFocus.Update(0f);
        }

        private void LateUpdate()
        {
            float overview = Mathf.InverseLerp(0f, .8f, globe.OverviewAmount);
            screen.SetDistanceBlurWeight(1f - Mathf.SmoothStep(0f, 1f, overview));
            bool focused = globe.IsNavigating && (currentPanel == null || currentPanel == placement) && !SystemUI.PopupCapturesInput;
            if (hudHidden != focused)
            {
                hudHidden = focused;
                var state = hudFocus.GetCurrentAnimatorStateInfo(0);
                hudFocus.SetFloat(FocusSpeed, focused ? 1f : -.85f);
                if (state.shortNameHash == SettingsReturn)
                    hudFocus.CrossFadeInFixedTime(FocusMotion, .09f, 0, 0f);
                else
                    hudFocus.Play(FocusMotion, 0, Mathf.Clamp01(state.normalizedTime));
            }
        }

        private void OnRectTransformDimensionsChange()
        {
            if (bottomArea && bannerSafeArea && isActiveAndEnabled) ApplyBottomInset();
        }

        internal void ApplyBottomInset()
        {
            float safeBottom = Screen.safeArea.yMin / Mathf.Max(1, Screen.height);
            float keyboard = currentPanel && !SystemUI.PopupCapturesInput ? KeyboardViewport.BottomFraction : 0f;
            KeyboardViewport.SetBottom(bannerSafeArea, safeBottom);
            float bottom = Mathf.Max(safeBottom, keyboard);
            KeyboardViewport.SetBottom(bottomArea, bottom);
            // Panels share the same usable screen, including while expanding or opening the keyboard.
            float bannerTop = bannerSlot.gameObject.activeSelf
                ? safeBottom + bannerSlot.rectTransform.offsetMax.y / ((RectTransform)bottomArea.parent).rect.height
                : 0f;
            float inset = Mathf.Max(0f, bannerTop - bottom);
            var min = panelArea.offsetMin;
            min.y = inset * ((RectTransform)bottomArea.parent).rect.height;
            panelArea.offsetMin = min;
            var settingsMin = settingsContent.offsetMin;
            settingsMin.y = bannerTop * ((RectTransform)settingsContent.parent).rect.height;
            settingsContent.offsetMin = settingsMin;
        }
        internal void Run(Func<Task> work)
        {
            if (!busy) Execute(work);
        }
        private async void Execute(Func<Task> work)
        {
            busy = true;
            Buttons();
            try { await work(); }
            catch (Exception e) { if (this) SystemUI.ShowNotice(MoteLocalization.Get("MyPlanet"), e is InvalidOperationException ? e.Message : MoteLocalization.Get("TryAgain")); }
            finally { if (this) { busy = false; Buttons(); } }
        }
        internal void ApplyPlanet(PlanetData value)
        {
            if (!this) return;
            if (value.owner != data.owner || value.owner == PlanetApi.Player)
            {
                visitController.ClearVisitedHandle();
            }
            data = value;
            social.Remember(value);
            decorationController.Restore();
            Buttons();
        }
        private static void Availability(Button button, bool available) =>
            ((MobileButton)button).SetAvailable(available);

        private void Buttons()
        {
            Availability(editButton, !busy);
            RefreshHeadings(null);
            actionIcon.sprite = Visiting ? fruitIcon : craftIcon;
            giftController.Refresh();
            decorationController.Refresh();
            visitController.Refresh();
            guestbookController.Refresh();
        }

        private void RefreshHeadings(Locale _)
        {
            header.text = MoteLocalization.Get(Visiting ? "FriendsPlanet" : "MyPlanet");
            dockAction.text = MoteLocalization.Get(Visiting ? "FruitGift" : "Decorate");
        }
        [SerializeField] private PlanetSocial social;
        public void OpenFriends() { if (globe.TravelProgress.HasValue) return; Show(socialPanel); social.Open(false); }
        public void OpenChats() { if (globe.TravelProgress.HasValue) return; Show(socialPanel); social.Open(true); }
        internal float[] CaptureViewpoint() => globe.CaptureViewpoint();

        internal void ChooseInvitationRecipient(float[] viewpoint)
        {
            Show(socialPanel);
            social.Open(true, viewpoint);
        }

        internal void OpenInvitation(string sender, float[] viewpoint) =>
            visitController.Load(sender, viewpoint: viewpoint);

        public void VisitPlayer(string id, string handle, Button source) => visitController.Load(id, handle, source);

        private void Show(UiPanelReveal panel)
        {
            globe.ReleaseDecoration();
            decorationController.EndGrab(false);
            ResetDockPress();
            currentPanel = panel;
            ApplyBottomInset();
            if (panel == null) SetTab(dockSelections, dockGlyphs, selectedInk, -1);
            utilitiesOpen = false;
            SetShown(dock, panel == null);
            SetShown(utilities, false);
            SetShown(utilityToggle, panel == null);
            SetShown(giftSheet, panel == giftSheet);
            SetShown(shopPanel, panel == shopPanel);
            SetShown(shade, panel != null && panel != placement && panel != placeComposer);
            if (panel == decorate && !decorate.gameObject.activeSelf)
                for (int i = 0; i < shelves.Length; i++)
                    shelves[i].gameObject.SetActive(i == selectedShelf);
            SetShown(decorate, panel == decorate);
            SetShown(journal, panel == journal);
            placeDismiss.gameObject.SetActive(panel == placeComposer);
            SetShown(placeComposer, panel == placeComposer);
            SetShown(sharePanel, panel == sharePanel);
            SetShown(socialPanel,panel == socialPanel);
            SetShown(visit, panel == visit);
            SetShown(placement, panel == placement);
            Buttons();
        }

        private static async void SetShown(UiPanelReveal reveal, bool shown)
        {
            var target = reveal.gameObject;
            if (!target.activeInHierarchy)
            {
                target.SetActive(shown);
                return;
            }
            if (shown)
            {
                if (reveal.IsLeaving) reveal.Replay();
                return;
            }
            if (reveal.IsLeaving) return;
            reveal.StopInteraction();
            await reveal.HideAsync();
            if (target && reveal.IsClosed) target.SetActive(false);
        }

        [SerializeField] private UiPanelReveal shopPanel;
        internal void OpenShop()
        {
            if (!globe.TravelProgress.HasValue) Show(shopPanel);
        }

        public void ToggleUtilities()
        {
            if (globe.TravelProgress.HasValue) return;
            utilitiesOpen = !utilitiesOpen;
            SetShown(utilities, utilitiesOpen);
        }
        public void Shelf(int index)
        {
            for (int i=0; i<shelves.Length; i++)
            {
                if (i == index || selectedShelf == i) SetShown(shelves[i], i == index);
                else shelves[i].gameObject.SetActive(false);

            }
            SetTab(shelfSelections, shelfGlyphs, idleInk, index);
            selectedShelf = index;
        }

        private void SetTab(Image[] selections, Image[] glyphs, Color normalInk, int selected)
        {
            for (int i = 0; i < selections.Length; i++)
            {
                selections[i].enabled = i == selected;
                glyphs[i].color = i == selected ? selectedInk : normalInk;
            }
        }
        public void Close()
        {
            if (busy) return;
            if (decorationController.Editing && decorationController.Changed)
            {
                SystemUI.Confirm(MoteLocalization.Get("DecoratePlanet"), MoteLocalization.Get("RevertChanges"), MoteLocalization.Get("Revert"), Discard);
                return;
            }
            Discard();
        }
        private void Discard()
        {
            decorationController.Discard();
            Show(null);
        }
        [SerializeField] private Animator dockAnimator;
        private int? dockPointer;
        private int dockPreview = -1;
        private Coroutine dockHold;

        public void BeginDockPress(UnityEngine.EventSystems.BaseEventData data)
        {
            if (!(data is UnityEngine.EventSystems.PointerEventData pointer) ||
                pointer.button != UnityEngine.EventSystems.PointerEventData.InputButton.Left ||
                dockPointer.HasValue || busy || currentPanel != null) return;
            var hit = pointer.pointerCurrentRaycast.gameObject;
            var button = hit ? hit.GetComponentInParent<Button>() : null;
            if (!button || !button.IsInteractable()) return;
            int index = Array.FindIndex(dockGlyphs, icon => icon.transform.IsChildOf(button.transform));
            if (index < 0) return;
            dockPointer = pointer.pointerId;
            dockHold = StartCoroutine(PreviewDockItem(index));
        }

        private System.Collections.IEnumerator PreviewDockItem(int index)
        {
            yield return new WaitForSecondsRealtime(.4f);
            dockHold = null;
            if (!dock.gameObject.activeInHierarchy || currentPanel != null || busy || SystemUI.PopupCapturesInput) yield break;
            dockPreview = index;
            SetTab(dockSelections, dockGlyphs, selectedInk, index);
            dockAnimator.Play("Expand" + index, 0, 0);
        }

        public void EndDockPress(UnityEngine.EventSystems.BaseEventData data)
        {
            if (!(data is UnityEngine.EventSystems.PointerEventData pointer) || pointer.pointerId != dockPointer) return;
            pointer.eligibleForClick &= dockPreview < 0;
            ResetDockPress();
        }

        private void ResetDockPress()
        {
            if (dockHold != null) StopCoroutine(dockHold);
            dockHold = null;
            dockPointer = null;
            if (dockPreview < 0) return;
            dockPreview = -1;
            SetTab(dockSelections, dockGlyphs, selectedInk, -1);
            if (dockAnimator.isActiveAndEnabled) dockAnimator.CrossFadeInFixedTime("DockRest", .14f);
        }

        private float lastHomeTap = -1f;
        private Vector3 lastHomeDirection;
        private void Tap(Vector3 n)
        {
            if (busy || SystemUI.PopupCapturesInput) return;
            if (!decorationController.Editing && currentPanel == null && !utilitiesOpen)
            {
                if (Time.unscaledTime - lastHomeTap < .35f && Vector3.Angle(lastHomeDirection, n) < 7f)
                {
                    globe.ToggleDistance();
                    lastHomeTap = -1f;
                    return;
                }
                lastHomeTap = Time.unscaledTime;
                lastHomeDirection = n;
            }
        }

        private bool InspectGift(int slot)
        {
            if (busy || HasPanel || UtilitiesOpen || decorationController.Editing || slot < 0 || slot >= data.items.Length) return false;
            var item = data.items[slot];
            if (string.IsNullOrEmpty(item.giftFrom)) return false;
            lastHomeTap = -1f;
            ShowGiftSender(data, item, ++giftTap);
            return true;
        }

        private int giftTap;
        private async void ShowGiftSender(PlanetData planet, PlanetItem item, int tap)
        {
            string handle = item.giftFrom == PlanetApi.Player ? PlanetApi.MyProfile?.handle : null;
            if (handle == null) planet.handles?.TryGetValue(item.giftFrom, out handle);
            if (string.IsNullOrEmpty(handle))
            {
                try { handle = await social.ResolveHandle(item.giftFrom); }
                catch (InvalidOperationException) { }
                if (!this || tap != giftTap || data != planet || HasPanel || UtilitiesOpen || IsTraveling || SystemUI.PopupCapturesInput) return;
                if (string.IsNullOrEmpty(handle)) { ShowToast(MoteLocalization.Get("GiftSenderUnknown")); return; }
                (planet.handles ??= new())[item.giftFrom] = handle;
            }
            guestbookController.DisplayAt(MoteLocalization.Get("GiftFrom", handle), item.Direction, planet.owner);
        }


        internal PlanetData CurrentPlanet => data;
        internal bool IsBusy => busy;
        internal bool IsVisiting => Visiting;
        internal bool IsTraveling => globe.TravelProgress.HasValue;
        internal bool IsVisitPanelOpen => currentPanel == visit;
        internal bool IsGuestbookOpen => currentPanel == journal;
        internal bool IsPlaceComposerOpen => currentPanel == placeComposer;
        internal bool IsPlacementOpen => currentPanel == placement;
        internal bool HasPanel => currentPanel != null;
        internal bool UtilitiesOpen => utilitiesOpen;
        internal void ShowVisitPanel() => Show(visit);
        internal void ShowGuestbook() => Show(journal);
        internal void ShowShare() => Show(sharePanel);
        internal void ShowPlaceComposer(int slot)
        {
            Show(placeComposer);
            globe.FocusDecoration(slot, true);
        }
        internal void ShowToast(string message) => social.ShowToast(message);
        private void WriteAt(int index)
        {
            if (Visiting && !busy && !HasPanel && !utilitiesOpen && !IsTraveling &&
                index >= 0 && index < data.items.Length && !string.IsNullOrEmpty(data.items[index].id))
                guestbookController.OpenAt(data.items[index], index);
        }
        internal void ShowDecoration() => Show(decorate);
        internal void ShowPlacement() => Show(placement);
        [SerializeField] private PlanetGiftController giftController;
        internal bool IsGiftPanelOpen => currentPanel == giftSheet;
        internal void ShowGiftPanel() => Show(giftSheet);
        internal void OpenGiftPanel() => giftController.Open();
        internal void ClosePanel() => Show(null);
        internal void VisitFromGuestbook(string id, string handle) => visitController.Load(id, handle);
    }
}
