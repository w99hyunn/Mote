using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using DoHwa.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace DoHwa.Planet
{
    public sealed class PlanetMenu : MonoBehaviour
    {
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private Transform placed;
        [SerializeField] private GameObject dock, utilities, shade, decorate, visit, journal, placement;
        [SerializeField] private TMP_Text header, placementHint, noteList, address;
        [SerializeField] private TMP_InputField destination, message;
        [SerializeField] private Button save, remove, send, travel, copy, home, editButton;
        [SerializeField] private RectTransform bottomArea;
        [SerializeField] private GuestbookEntry noteTemplate;
        [SerializeField] private ScrollRect noteScroll;
        private readonly List<GuestbookEntry> noteCards = new();
        [SerializeField] private GameObject[] shelves;
        [SerializeField] private Button[] shelfTabs, giftChoices;
        [SerializeField] private TMP_Text dockAction, giftHint;
        [SerializeField] private GameObject giftSheet, utilityToggle;
        private readonly List<PlanetItem> draft = new();
        private PlanetData data = new();
        private bool busy, editing;
        [SerializeField] private Button rotate, undo, placementUndo, placementSave;
        [SerializeField] private TMP_Text placementTitle;
        [SerializeField] private Animation placementToast;
        [SerializeField] private Image actionIcon;
        [SerializeField] private Sprite craftIcon, fruitIcon;
        private PlanetItem[] previousEdit;
        [SerializeField] private Renderer skyRenderer;
        [SerializeField] private MeshRenderer cloudLayer;
        [SerializeField] private PlanetShelfCard shelfCard;
        [SerializeField] private RectTransform[] shelfContents;
        private Button[] skyChoices, terrainChoices;
        private int draftTerrain, previousTerrain;
        private int draftSky, previousSky;
        private Color skyCardColor;
        private int lastPlaced = -1;
        [SerializeField] private Camera planetCamera;
        [SerializeField] private Material travelBlurMaterial;
        [SerializeField] private PlanetTravelMotion travelMotion;
        [SerializeField] private RectTransform selectionFrame, selectionTools;
        private readonly List<Renderer> selectionMeshes = new();
        private Transform framedModel;
        private int undoItem = -1;
        [SerializeField] private Image[] dockSelections, dockGlyphs, shelfSelections, shelfGlyphs;
        [SerializeField] private Color selectedInk, idleInk;
        private int tool, selectedShelf;
        private GameObject currentPanel;
        private bool utilitiesOpen;
        private readonly MessageOutbox noteOutbox = new();
        private int noteRead;
        private long deletingNote;

        private bool Visiting => !string.IsNullOrEmpty(data.owner) && data.owner != PlanetApi.Player;
        private bool Changed => draftTerrain != data.terrain || draftSky != data.sky || !draft.SequenceEqual(data.items);
        private int grabbed = -1;
        private void OnEnable()
        {
            screen.BackHandler = HandleBack;
            KeyboardViewport.Changed += ApplyBottomInset;
            ApplyBottomInset();
            globe.SurfaceTapped += Tap;
            globe.TryGrab += Grab;
            globe.MoveGrab += MoveGrab;
            globe.EndGrab += EndGrab;
        }
        private void OnDisable()
        {
            EndGrab(false);
            screen.BackHandler = null;
            KeyboardViewport.Changed -= ApplyBottomInset;
            globe.SurfaceTapped -= Tap;
            globe.TryGrab -= Grab;
            globe.MoveGrab -= MoveGrab;
            globe.EndGrab -= EndGrab;
        }
        private int NearestDecoration(Vector3 direction)
        {
            float closest = 9f;
            int index = -1;
            for (int i = 0; i < draft.Count; i++)
            {
                float angle = Vector3.Angle(draft[i].Direction, direction);
                if (angle >= closest) continue;
                index = i;
                closest = angle;
            }
            return index;
        }

        private bool Grab(Vector3 direction, bool held)
        {
            if (busy || Visiting || utilitiesOpen) return false;
            bool fromHome = held && currentPanel == null;
            if (!fromHome && (!editing || currentPanel != placement || tool < 0)) return false;
            int index = NearestDecoration(direction);
            if (index < 0) return false;
            if (held)
            {
                int kind = catalog.IndexOf(draft[index].kind);
                if (kind < 0) return false;
                editing = true;
                SelectTool(kind);
                lastPlaced = index;
                ShowPlacementHint("끌어서 이동");
                Buttons();
            }
            grabbed = index;
            lastPlaced = index;
            Buttons();
            return true;
        }
        private void MoveGrab(Vector3 n)
        {
            if (grabbed < 0) return;
            var model = placed.GetChild(grabbed);
            globe.PlaceOnSurface(model, n, draft[grabbed].yaw);
        }
        private void EndGrab(bool commit)
        {
            if (grabbed < 0) return;
            int index = grabbed;
            var n = placed.GetChild(index).localPosition.normalized;
            if (commit)
            {
                for (int i = 0; i < draft.Count; i++)
                    if (i != index && Vector3.Angle(draft[i].Direction, n) < 9f) commit = false;
            }
            if (commit)
            {
                RememberEdit(index);
                var item = draft[index];
                item.x = n.x;
                item.y = n.y;
                item.z = n.z;
                draft[index] = item;
                lastPlaced = index;
                Buttons();
            }
            else MoveGrab(draft[index].Direction.normalized);
            grabbed = -1;
        }
        [SerializeField] private SceneScreen screen;

        private void Start()
        {
            PopulateShelves();
            destination.onSelect.AddListener(_ => destination.readOnly = false);
            destination.onDeselect.AddListener(_ => { destination.readOnly = true; destination.ForceLabelUpdate(); });
            destination.onValueChanged.AddListener(_ => Buttons());
            message.onValueChanged.AddListener(_ => Buttons());
            utilities.SetActive(false);
            SetTab(dockSelections, dockGlyphs, selectedInk, -1);
            Shelf(0);
            Buttons();
            if (PlanetApi.Player != null)
                screen.Preparation = Task.WhenAll(PrepareHome(), social.Warm());
        }

        private async Task PrepareHome()
        {
            var player = PlanetApi.Player;
            try
            {
                var home = PlanetApi.OwnPlanet;
                if (home != null && home.owner == player)
                {
                    Apply(home);
                    if (Time.realtimeSinceStartup - PlanetApi.HomeReadTime < 60f) return;
                }
                var latest = await PlanetApi.Read(player);
                if (this && player == PlanetApi.Player && !globe.TravelProgress.HasValue && !Visiting) Apply(latest);
            }
            catch (Exception error)
            {
                if (this) SystemUI.ShowNotice("내 행성", error.Message);
            }
        }

        private void PopulateShelves()
        {
            var nextColumn = new int[shelfContents.Length];
            for (int i = 0; i < catalog.DecorationCount; i++)
            {
                int index = i;
                var item = catalog[i];
                var columns = shelfContents[(int)item.shelf];
                var card = Instantiate(shelfCard, columns.GetChild(nextColumn[(int)item.shelf]++ % columns.childCount), false);
                card.Bind(item.displayName, item.preview, () => SelectTool(index));
            }

            skyChoices = new Button[catalog.SkyCount];
            for (int i = 0; i < skyChoices.Length; i++)
            {
                int index = i;
                var sky = catalog.Sky(i);
                var columns = shelfContents[3];
                var card = Instantiate(shelfCard, columns.GetChild(i % columns.childCount), false);
                skyChoices[i] = card.Bind(sky.displayName, sky.preview, () => ChooseSky(index));
            }
            terrainChoices = new Button[catalog.TerrainCount];
            var terrainColumns = shelfContents[4];
            for (int i = 0; i < terrainChoices.Length; i++)
            {
                int index = i;
                var preset = catalog.Terrain(i);
                var card = Instantiate(shelfCard, terrainColumns.GetChild(i % terrainColumns.childCount), false);
                terrainChoices[i] = card.Bind(preset.displayName, preset.preview, () => ChooseTerrain(index));
            }
            if (skyChoices.Length > 0) skyCardColor = skyChoices[0].targetGraphic.color;
        }

        private bool HandleBack()
        {
            if (currentPanel == null) return false;
            if (busy) return true;
            if (currentPanel == placement) Palette();
            else Close();
            return true;
        }
        [SerializeField] private Animator hudFocus;
        private static readonly int FocusMotion = Animator.StringToHash("Focus motion");
        private static readonly int FocusSpeed = Animator.StringToHash("FocusSpeed");
        private bool hudHidden;

        private void LateUpdate()
        {
            bool focused = globe.IsNavigating && (currentPanel == null || currentPanel == placement) && !SystemUI.PopupCapturesInput;
            if (hudHidden != focused)
            {
                hudHidden = focused;
                float progress = Mathf.Clamp01(hudFocus.GetCurrentAnimatorStateInfo(0).normalizedTime);
                hudFocus.SetFloat(FocusSpeed, focused ? 1f : -.85f);
                hudFocus.Play(FocusMotion, 0, progress);
            }
            UpdateSelectionFrame();
            if (globe.TravelProgress.HasValue) SyncTravelHandle();
        }

        private void OnRectTransformDimensionsChange()
        {
            if (bottomArea && isActiveAndEnabled) ApplyBottomInset();
        }

        private void ApplyBottomInset()
        {
            float safeBottom = Screen.safeArea.yMin / Mathf.Max(1, Screen.height);
            float keyboard = currentPanel && !SystemUI.PopupCapturesInput ? KeyboardViewport.BottomFraction : 0f;
            KeyboardViewport.SetBottom(bottomArea, Mathf.Max(safeBottom, keyboard));
        }
        private void Run(Func<Task> work)
        {
            if (!busy) Execute(work);
        }
        private async void Execute(Func<Task> work)
        {
            busy = true;
            Buttons();
            try { await work(); }
            catch (Exception e) { if (this) SystemUI.ShowNotice("내 행성", e is InvalidOperationException ? e.Message : "다시 시도해 주세요."); }
            finally { if (this) { busy = false; Buttons(); } }
        }
        [SerializeField] private TMP_Text visitedHandle;
        [SerializeField] private RectTransform travelHandleAnchor;
        [SerializeField] private Canvas travelHandleCanvas;
        private readonly Vector3[] handleCorners = new Vector3[4];

        private void BeginHandleTravel()
        {
            travelHandleCanvas.gameObject.SetActive(true);
            var rect = visitedHandle.rectTransform;
            rect.SetParent(travelHandleCanvas.transform, false);
            rect.anchorMin = rect.anchorMax = new Vector2(.5f, .5f);
            rect.pivot = travelHandleAnchor.pivot;
            SyncTravelHandle();
        }

        private void SyncTravelHandle()
        {
            var target = (RectTransform)travelHandleCanvas.transform;
            travelHandleAnchor.GetWorldCorners(handleCorners);
            // The HUD is a screen-space overlay. Its world corners are screen pixels.
            RectTransformUtility.ScreenPointToLocalPointInRectangle(target, handleCorners[0], planetCamera, out var lower);
            RectTransformUtility.ScreenPointToLocalPointInRectangle(target, handleCorners[2], planetCamera, out var upper);
            var rect = visitedHandle.rectTransform;
            var size = travelHandleAnchor.rect.size;
            if (size.x <= 0 || size.y <= 0) return;
            rect.sizeDelta = size;
            rect.localScale = new Vector3((upper.x - lower.x) / size.x, (upper.y - lower.y) / size.y, 1);
            rect.anchoredPosition = lower + Vector2.Scale(upper - lower, rect.pivot);
        }

        private void EndHandleTravel()
        {
            var rect = visitedHandle.rectTransform;
            rect.SetParent(travelHandleAnchor.parent, false);
            rect.SetSiblingIndex(travelHandleAnchor.GetSiblingIndex() + 1);
            rect.anchorMin = travelHandleAnchor.anchorMin;
            rect.anchorMax = travelHandleAnchor.anchorMax;
            rect.pivot = travelHandleAnchor.pivot;
            rect.sizeDelta = travelHandleAnchor.sizeDelta;
            rect.anchoredPosition3D = travelHandleAnchor.anchoredPosition3D;
            rect.localScale = travelHandleAnchor.localScale;
            travelHandleCanvas.gameObject.SetActive(false);
        }


        private void Apply(PlanetData value)
        {
            if (!this) return;
            if (value.owner != data.owner || value.owner == PlanetApi.Player)
            {
                visitedHandle.text = string.Empty;
                visitedHandle.gameObject.SetActive(false);
            }
            data = value;
            social.Remember(value);
            Restore();
            header.text = Visiting ? "친구의 행성" : "내 행성";
            Buttons();
        }
        private void Restore()
        {
            draft.Clear();
            draft.AddRange(data.items);
            PreviewTerrain(data.terrain);
            PreviewSky(data.sky);
            previousEdit = null;
            lastPlaced = -1;
            RebuildPlaced();
        }
        private void RebuildPlaced()
        {
            while (placed.childCount > 0)
            {
                var child = placed.GetChild(placed.childCount-1);
                child.gameObject.SetActive(false);
                child.SetParent(null);
                Destroy(child.gameObject);
            }
            foreach (var item in draft) Draw(item);
        }
        private void Draw(PlanetItem item) => catalog.Draw(item, globe, placed);

        private static void Availability(Button button, bool available)
        {
            button.interactable = available;
            button.GetComponent<CanvasGroup>().alpha = available || button is MobileButton { IsWorking: true } ? 1f : .54f;
        }
        private void Buttons()
        {
            Availability(editButton, !busy);
            dockAction.text = Visiting ? "열매 선물" : "꾸미기";
            actionIcon.sprite = Visiting ? fruitIcon : craftIcon;
            Availability(undo, !busy && previousEdit != null);
            Availability(placementUndo, !busy && previousEdit != null && undoItem == lastPlaced);
            
            Availability(rotate, !busy && tool >= 0 && lastPlaced >= 0);
            for (int i=0; i<giftChoices.Length; i++)
                Availability(giftChoices[i], !busy && OpenSlot(i) >= 0);
            for (int i = 0; i < skyChoices.Length; i++)
                {
                Availability(skyChoices[i], !busy);
                skyChoices[i].targetGraphic.color = i == draftSky ? shelfSelections[3].color : skyCardColor;
            }
            for (int i = 0; i < terrainChoices.Length; i++)
            {
                Availability(terrainChoices[i], !busy);
                terrainChoices[i].targetGraphic.color = i == draftTerrain ? shelfSelections[4].color : skyCardColor;
            }
            Availability(save, !busy && Changed);
            Availability(placementSave, !busy && Changed);
            Availability(remove, draft.Count > 0);
            Availability(travel, !busy && destination.text.Trim().TrimStart('@').Length > 0);
            Availability(copy, !string.IsNullOrEmpty(myHandle));
            home.gameObject.SetActive(Visiting);
            Availability(send, PlanetApi.Player != null && !string.IsNullOrWhiteSpace(message.text));
        }
        [SerializeField] private PlanetSocial social;
        public void OpenFriends() { if (globe.TravelProgress.HasValue) return; Show(social.gameObject); social.Open(false); }
        public void OpenChats() { if (globe.TravelProgress.HasValue) return; Show(social.gameObject); social.Open(true); }
        public void VisitPlayer(string id, string handle, Button source) => Load(id, handle, source);

        private void Show(GameObject panel)
        {
            EndGrab(false);
            ResetDockPress();
            currentPanel = panel;
            ApplyBottomInset();
            if (panel == null) SetTab(dockSelections, dockGlyphs, selectedInk, -1);
            utilitiesOpen = false;
            SetShown(dock, panel == null);
            SetShown(utilities, false);
            SetShown(utilityToggle, panel == null);
            SetShown(giftSheet, panel == giftSheet);
            SetShown(shade, panel != null && panel != placement);
            if (panel == decorate && !decorate.activeSelf)
                for (int i = 0; i < shelves.Length; i++)
                    shelves[i].SetActive(i == selectedShelf);
            SetShown(decorate, panel == decorate);
            SetShown(journal, panel == journal);
            SetShown(social.gameObject,panel == social.gameObject);
            SetShown(visit, panel == visit);
            SetShown(placement, panel == placement);
            Buttons();
        }

        private static async void SetShown(GameObject target, bool shown)
        {
            if (!target.activeInHierarchy)
            {
                target.SetActive(shown);
                return;
            }
            var reveal = target.GetComponent<UiPanelReveal>();
            if (shown)
            {
                if (reveal.IsLeaving) reveal.Replay();
                return;
            }
            if (reveal.IsLeaving) return;
            var group = target.GetComponent<CanvasGroup>();
            group.interactable = false;
            await reveal.HideAsync();
            if (target && reveal.IsClosed) target.SetActive(false);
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
                else shelves[i].SetActive(false);

            }
            SetTab(shelfSelections, shelfGlyphs, idleInk, index);
            selectedShelf = index;
        }

        private void ChooseTerrain(int index)
        {
            if (busy || !editing || Visiting || index == draftTerrain) return;
            RememberEdit();
            PreviewTerrain(index);
            Buttons();
        }

        private void PreviewTerrain(int index)
        {
            draftTerrain = index;
            globe.ApplyTerrain(catalog.Terrain(index));
        }

        private void PreviewSky(int index)
        {
            draftSky = index;
            var sky = catalog.Sky(index);
            skyRenderer.sharedMaterial = sky.material;
            cloudLayer.enabled = sky.cloudMaterial != null;
            if (cloudLayer.enabled) cloudLayer.sharedMaterial = sky.cloudMaterial;
        }

        private void UpdateSelectionFrame()
        {
            Transform model = currentPanel == placement && lastPlaced >= 0 && lastPlaced < placed.childCount
                ? placed.GetChild(lastPlaced) : null;
            if (model != framedModel || (!model && selectionMeshes.Count > 0))
            {
                framedModel = model;
                selectionMeshes.Clear();
                if (model) model.GetComponentsInChildren(false, selectionMeshes);
            }
            bool visible = model && selectionMeshes.Count > 0 && !SystemUI.PopupCapturesInput &&
                Vector3.Dot(model.position - globe.transform.position, planetCamera.transform.position - model.position) > 0f;
            var parent = (RectTransform)selectionFrame.parent;
            Vector2 min = Vector2.positiveInfinity, max = Vector2.negativeInfinity;
            if (visible)
            {
                foreach (var mesh in selectionMeshes)
                {
                    var bounds = mesh.localBounds;
                    for (int i = 0; i < 8; i++)
                    {
                        var corner = new Vector3((i & 1) == 0 ? bounds.min.x : bounds.max.x,
                            (i & 2) == 0 ? bounds.min.y : bounds.max.y, (i & 4) == 0 ? bounds.min.z : bounds.max.z);
                        var screen = planetCamera.WorldToScreenPoint(mesh.transform.TransformPoint(corner));
                        RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screen, null, out var point);
                        min = Vector2.Min(min, point);
                        max = Vector2.Max(max, point);
                    }
                }
                var safe = Screen.safeArea;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, safe.min, null, out var low);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, safe.max, null, out var high);
                var bar = (RectTransform)placement.transform;
                low.y = Mathf.Max(low.y, parent.InverseTransformPoint(bar.TransformPoint(new Vector3(0, bar.rect.yMax))).y);
                var center = (min + max) * .5f;
                visible = center.x >= low.x && center.x <= high.x && center.y >= low.y && center.y <= high.y;
                if (visible)
                {
                    selectionFrame.localPosition = center;
                    selectionFrame.sizeDelta = max - min + Vector2.one * 16f;
                    var half = selectionTools.rect.size * .5f;
                    float above = max.y + 18f + half.y;
                    float y = above + half.y <= high.y ? above : min.y - 18f - half.y;
                    selectionTools.localPosition = new Vector2(Mathf.Clamp(center.x, low.x + half.x, high.x - half.x),
                        Mathf.Clamp(y, low.y + half.y, high.y - half.y));
                }
            }
            if (selectionFrame.gameObject.activeSelf != visible) selectionFrame.gameObject.SetActive(visible);
            bool toolsVisible = visible && grabbed < 0;
            if (selectionTools.gameObject.activeSelf != toolsVisible) selectionTools.gameObject.SetActive(toolsVisible);
        }

        private void RememberEdit(int item = -1)
        {
            undoItem = item;
            previousTerrain = draftTerrain;
            previousSky = draftSky;
            previousEdit = draft.ToArray();
        }

        public void ChooseSky(int index)
        {
            if (busy || !editing || Visiting || index == draftSky) return;
            RememberEdit();
            PreviewSky(index);
            Buttons();
        }
        private void SetTab(Image[] selections, Image[] glyphs, Color normalInk, int selected)
        {
            for (int i = 0; i < selections.Length; i++)
            {
                selections[i].enabled = i == selected;
                glyphs[i].color = i == selected ? selectedInk : normalInk;
            }
        }
        private int OpenSlot(int site) => Array.FindIndex(data.items, i=>i.kind==catalog[6+site].kind && string.IsNullOrEmpty(i.giftFrom));
        private void GiftSheet()
        {
            giftHint.text = OpenSlot(0)>=0 || OpenSlot(1)>=0 ? "열매를 놓을 자리를 골라 주세요." : "지금은 비어 있는 선물 자리가 없어요.";
            Show(giftSheet);
        }
        public void Give(int site) => Run(async () =>
        {
            int slot = OpenSlot(site);
            if (!Visiting || slot < 0) return;
            var targetDirection = data.items[slot].Direction;
            giftHint.text = site == 0 ? "연못에 선물하는 중" : "언덕에 선물하는 중";
            MobileButton.SetWorking(giftChoices[site], true);
            try { await PlanetApi.LeaveGift(data.owner, data.revision, slot); }
            finally
            {
                try
                {
                    if (this) { var updated = await PlanetApi.Read(data.owner); if (this) Apply(updated); }
                }
                finally
                {
                    if (this)
                    {
                        MobileButton.SetWorking(giftChoices[site], false);
                        if (currentPanel == giftSheet) GiftSheet();
                    }
                }
            }
            if (!this) return;
            globe.Face(targetDirection);
            Show(null);
            SystemUI.ShowNotice("열매 선물", site==0 ? "연못에 사과등이 떠올랐어요." : "언덕에 사과 구름이 피어났어요.");
        });
        public void Close()
        {
            if (busy) return;
            if (editing && Changed)
            {
                SystemUI.Confirm("행성 꾸미기", "저장하지 않은 변경 사항을 되돌릴까요?", "되돌리기", Discard);
                return;
            }
            Discard();
        }
        private void Discard()
        {
            if (editing) Restore();
            editing = false;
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
            if (!dock.activeInHierarchy || currentPanel != null || busy || SystemUI.PopupCapturesInput) yield break;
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

        public void Decorate()
        {
            if (busy) return;
            if (Visiting) { GiftSheet(); return; }
            editing = true;
            Show(decorate);
            if (data.owner == null && PlanetApi.Player != null) Run(async () => Apply(await PlanetApi.Read(PlanetApi.Player)));
        }
        public void SelectTool(int index)
        {
            if (!editing || busy) return;
            tool = index;
            lastPlaced = -1;
            placementTitle.text = index < 0 ? "장식 제거" : catalog[index].displayName;
            Show(placement);
            ShowPlacementHint(tool < 0 ? "제거할 장식을 눌러 주세요" : "빈 곳을 눌러 배치");
        }
        private void ShowPlacementHint(string message)
        {
            placementHint.text = message;
            placementToast.Stop();
            placementToast.Play();
        }

        public void Palette()
        {
            if (!busy) Show(decorate);
        }
        private float lastHomeTap = -1f;
        private Vector3 lastHomeDirection;
        private void Tap(Vector3 n)
        {
            if (busy || SystemUI.PopupCapturesInput) return;
            if (!editing && currentPanel == null && !utilitiesOpen)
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
            if (!editing && currentPanel == null && !Visiting && !utilitiesOpen)
            {
                var received = Array.Find(data.items,i=>!string.IsNullOrEmpty(i.giftFrom) && Vector3.Angle(i.Direction,n)<9f);
                if (!string.IsNullOrEmpty(received.giftFrom))
                    SystemUI.Confirm("도착한 열매", "선물을 남긴 친구의 행성에 가볼까요?", "답방하기", ()=>Load(received.giftFrom));
                return;
            }
            if (!editing || currentPanel != placement) return;
            int near = NearestDecoration(n);
            if (tool < 0)
            {
                if (near < 0) return;
                RemoveDecoration(near);
            }
            else
            {
                if (near >= 0)
                {
                    lastPlaced = near;
                    ShowPlacementHint(catalog.NameOf(draft[near].kind) + " 선택됨");
                    Buttons();
                    return;
                }
                var item = new PlanetItem { kind=catalog[tool].kind, x=n.x, y=n.y, z=n.z };
                RememberEdit(draft.Count);
                lastPlaced = draft.Count;
                draft.Add(item);
                Draw(item);
            }
            Buttons();
        }
        public void RemoveSelected()
        {
            if (busy || !editing || Visiting || currentPanel != placement || lastPlaced < 0 || lastPlaced >= draft.Count) return;
            RemoveDecoration(lastPlaced);
            Palette();
        }

        private void RemoveDecoration(int index)
        {
            EndGrab(false);
            RememberEdit();
            lastPlaced = -1;
            var model = placed.GetChild(index);
            model.gameObject.SetActive(false);
            model.SetParent(null);
            Destroy(model.gameObject);
            draft.RemoveAt(index);
        }

        public void RotatePlaced()
        {
            if (busy || !editing || lastPlaced < 0 || lastPlaced >= draft.Count) return;
            RememberEdit(lastPlaced);
            var item = draft[lastPlaced];
            item.yaw = (item.yaw+45)%360;
            draft[lastPlaced] = item;
            globe.PlaceOnSurface(placed.GetChild(lastPlaced), item.Direction, item.yaw);
            Buttons();
        }
        public void UndoEdit()
        {
            if (busy || previousEdit==null) return;
            draft.Clear();
            draft.AddRange(previousEdit);
            PreviewTerrain(previousTerrain);
            PreviewSky(previousSky);
            previousEdit=null;
            lastPlaced = lastPlaced == undoItem && undoItem < draft.Count ? undoItem : -1;
            RebuildPlaced();
            Buttons();
        }
        public void SaveLayout() => Run(async () =>
        {
            var saveButton = currentPanel == placement ? placementSave : save;
            MobileButton.SetWorking(saveButton, true);
            try { await PlanetApi.Save(data.revision, draft.ToArray(), draftSky, draftTerrain); }
            finally { if (this) MobileButton.SetWorking(saveButton, false); }
            if (!this) return;
            data.items = draft.ToArray();
            data.terrain = draftTerrain;
            data.sky = draftSky;
            data.revision++;
            editing = false;
            Show(null);
        });
        [SerializeField] private Image copyFeedback;
        [SerializeField] private Sprite copySymbol, copiedSymbol;
        private string myHandle;
        public async void Visit()
        {
            if (globe.TravelProgress.HasValue) return;
            var events = UnityEngine.EventSystems.EventSystem.current;
            if (events && events.currentSelectedGameObject == destination.gameObject) events.SetSelectedGameObject(null);
            destination.readOnly = true;
            destination.SetTextWithoutNotify("");
            destination.ForceLabelUpdate();
            myHandle=PlanetApi.MyProfile is { } identity ? "@"+identity.handle : null;
            address.text=myHandle ?? (PlanetApi.Player==null?"로그인 후 확인할 수 있어요":"");
            copyFeedback.sprite = copySymbol;
            Show(visit);
            if(PlanetApi.Player==null || myHandle!=null)return;
            try
            {
                var profile=JsonUtility.FromJson<SocialProfile>(await PlanetApi.Send("social/me","GET"));
                if(!this || currentPanel!=visit || profile.playerId!=PlanetApi.Player)return;
                myHandle="@"+profile.handle;
                address.text=myHandle;
            }
            catch(InvalidOperationException e){if(this && currentPanel==visit)address.text=e.Message;}
            if(this)Buttons();
        }
        public void Copy()
        {
            if(string.IsNullOrEmpty(myHandle))return;
            GUIUtility.systemCopyBuffer = myHandle;
            copyFeedback.sprite = copiedSymbol;
        }
        public void Travel()
        {
            var value = destination.text.Trim();
            if (value.Length == 0 || value == "@") return;
            Load(value.Length <= 24 && !value.StartsWith("@") ? "@" + value : value, null, travel);
        }
        public void ReturnHome() => Load(PlanetApi.Player, null, home);
        private void Load(string id) => Load(id, null);

        private void Load(string id, string handle, Button source = null) => Run(async () =>
        {
            Show(null);
            MobileButton.SetWorking(source, true);
            try { await LoadPlanet(id, handle); }
            finally { if (source) MobileButton.SetWorking(source, false); }
        });

        private async Task LoadPlanet(string id, string handle)
        {
            var ct = destroyCancellationToken;
            using var blur = new PlanetTravelBlur(planetCamera, travelBlurMaterial);
            globe.BeginTravel();
            BeginHandleTravel();
            bool switched = false;
            try
            {
                var read = ReadDestination(id, handle);
                await Task.WhenAll(read, AnimateTravel(blur, 0f, travelMotion.SwapTime, ct));
                ct.ThrowIfCancellationRequested();
                var (planet, resolvedHandle) = await read;
                blur.RequestCapture();
                await Awaitable.EndOfFrameAsync(ct);
                ct.ThrowIfCancellationRequested();
                Apply(planet);
                switched = true;
                if (Visiting && !string.IsNullOrEmpty(resolvedHandle)) ShowVisitedHandle(resolvedHandle);
                destination.text = message.text = "";
                await AnimateTravel(blur, travelMotion.SwapTime, travelMotion.Duration, ct);
            }
            finally
            {
                try
                {
                    if (!switched && !ct.IsCancellationRequested)
                        await AnimateTravel(blur, travelMotion.ReturnTime, travelMotion.Duration, ct, true);
                }
                finally
                {
                    if (this) EndHandleTravel();
                    if (globe) globe.SetTravelProgress(null);
                }
            }
        }

        private async Task AnimateTravel(PlanetTravelBlur blur, float start, float end, System.Threading.CancellationToken ct, bool recovering = false)
        {
            float time = start;
            float blurScale = recovering ? blur.Amount / Mathf.Max(.001f, travelMotion.BlurAt(start)) : 1f;
            do
            {
                globe.SetTravelProgress(travelMotion.ZoomAt(time));
                blur.Amount = travelMotion.BlurAt(time) * blurScale;
                blur.DepartureOpacity = recovering ? 0f : travelMotion.OldWorldAt(time);
                if (time >= end) return;
                await Awaitable.NextFrameAsync(ct);
                time = Mathf.Min(end, time + Mathf.Min(Time.unscaledDeltaTime, .08f));
            } while (true);
        }

        private async Task<(PlanetData planet, string handle)> ReadDestination(string id, string handle)
        {
            if(id.StartsWith("@"))
            {
                var matches=await PlanetApi.Search(id);
                var target=Array.Find(matches,p=>string.Equals("@"+p.handle,id,StringComparison.OrdinalIgnoreCase));
                if(target==null)throw new InvalidOperationException("해당 아이디를 찾을 수 없어요.");
                id=target.playerId;
                handle=target.handle;
            }
            var planet = PlanetApi.Read(id);
            if (id != PlanetApi.Player && string.IsNullOrEmpty(handle))
                await Task.WhenAll(planet, Resolve());

            return (await planet, handle);

            async Task Resolve()
            {
                try { handle = await social.ResolveHandle(id); }
                catch (Exception e) { Debug.LogWarning("Planet handle lookup: " + e.GetType().Name); }
            }
        }

        private void ShowVisitedHandle(string handle)
        {
            visitedHandle.text = "@" + handle;
            visitedHandle.gameObject.SetActive(true);
        }

        public void Journal()
        {
            if (globe.TravelProgress.HasValue) return;
            DisplayNotes();
            noteScroll.verticalNormalizedPosition = 1;
            Show(journal);
            var owner=data.owner ?? PlanetApi.Player;
            if (!string.IsNullOrEmpty(owner)) RefreshNotes(owner);
        }

        private async void RefreshNotes(string owner)
        {
            int read=++noteRead;
            string player=PlanetApi.Player;
            var accepted=noteOutbox.Accepted(player,owner);
            try
            {
                var latest=await PlanetApi.Read(owner);
                if (!this || read!=noteRead || PlanetApi.Player!=player || (data.owner ?? player)!=owner) return;
                noteOutbox.Reconcile(player,owner,latest.notes.Where(n=>n.author==player).Select(n=>n.id),accepted);
                if(string.IsNullOrEmpty(data.owner)) Apply(latest);
                else data.notes=latest.notes;
                if(currentPanel==journal) DisplayNotes();
            }
            catch(Exception e)
            {
                if(this && read==noteRead && currentPanel==journal) Debug.LogWarning("Guestbook refresh: "+e.GetType().Name);
            }
        }
        private void DisplayNotes()
        {
            string player=PlanetApi.Player;
            string owner=data.owner ?? player;
            var local=noteOutbox.For(player,owner).Reverse().ToArray();
            var notes=local.Select(p=>new PlanetNote {id=p.id, author=p.sender, text=p.text})
                .Concat(data.notes.Where(n=>n.seq != deletingNote && !local.Any(p=>n.author==p.sender && n.id==p.id))).ToArray();
            bool empty = notes.Length == 0;
            noteList.gameObject.SetActive(empty);
            noteScroll.gameObject.SetActive(!empty);
            for (int i = 0; i < notes.Length; i++)
            {
                if (i == noteCards.Count) noteCards.Add(Instantiate(noteTemplate, noteScroll.content, false));
                var post=i<local.Length ? local[i] : null;
                noteCards[i].Bind(notes[i], owner, Load, ConfirmDeleteNote,post?.failed==true ? () => SendLocalNote(post) : null);
                noteCards[i].gameObject.SetActive(true);
            }
            for (int i = notes.Length; i < noteCards.Count; i++) noteCards[i].gameObject.SetActive(false);
            Buttons();
        }
        private void ConfirmDeleteNote(long seq)
        {
            string owner = data.owner;
            if (busy || owner == null || owner != PlanetApi.Player || seq <= 0) return;
            SystemUI.Confirm("방명록 삭제", "이 글을 삭제할까요?", "삭제", () => Run(async () =>
            {
                if (owner != PlanetApi.Player || owner != data.owner) return;
                deletingNote = seq;
                DisplayNotes();
                try { await PlanetApi.DeleteNote(seq); }
                finally
                {
                    deletingNote = 0;
                    if (this && currentPanel == journal) DisplayNotes();
                }
                if (!this || owner != data.owner) return;
                data.notes = data.notes.Where(note => note.seq != seq).ToArray();
                DisplayNotes();
                RefreshNotes(owner);
            }));
        }

        public void SendNote()
        {
            string text=message.text.Trim();
            string sender=PlanetApi.Player;
            if(text.Length==0 || sender==null)return;
            var post=noteOutbox.Add(sender,data.owner ?? sender,text);
            message.text="";
            SendLocalNote(post);
            Canvas.ForceUpdateCanvases();
            noteScroll.verticalNormalizedPosition=1;
        }

        private async void SendLocalNote(LocalPost post)
        {
            var sending=noteOutbox.Send(post,p=>
            {
                if(p.sender!=PlanetApi.Player)throw new InvalidOperationException();
                return PlanetApi.Write(p.target,p.id,p.text);
            });
            DisplayNotes();
            await sending;
            if(!this || post.sender!=PlanetApi.Player || (data.owner ?? post.sender)!=post.target)return;
            if(currentPanel==journal) DisplayNotes();
            if(!post.failed) RefreshNotes(post.target);
        }
    }
}
