using System;
using System.Collections.Generic;
using Mote.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    public sealed class PlanetDecorationView : MonoBehaviour
    {
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private Transform placed;
        [SerializeField] private Renderer skyRenderer;
        [SerializeField] private MeshRenderer cloudLayer;
        [SerializeField] private PlanetShelfCard shelfCard;
        [SerializeField] private RectTransform[] shelfContents;
        [SerializeField] private Image[] shelfSelections;
        [SerializeField] private Camera planetCamera;
        [SerializeField] private UiPanelReveal placement;
        [SerializeField] private RectTransform selectionFrame, selectionTools;
        [SerializeField] private TMP_Text placementTitle, placementHint;
        [SerializeField] private Animation placementToast;
        [SerializeField] private MobileButton rotate, undo, placementUndo, placementSave, save, remove;
        private readonly List<Renderer> selectionMeshes = new();
        private Transform framedModel;
        private Button[] skyChoices, terrainChoices, grassChoices;
        private Color skyCardColor;
        private static readonly int StarDrift = Shader.PropertyToID("_StarDrift");
        private static readonly int Stars = Shader.PropertyToID("_Stars");
        private MaterialPropertyBlock skyProperties;
        private Vector2 starOffset;
        private bool hasStars;

        private void OnDestroy() => globe.Turned -= ShiftStars;

        private void ShiftStars(Vector2 degrees)
        {
            // One quarter turn shifts the distant sky by 0.45 percent of the view height.
            starOffset += degrees * .00005f;
            skyRenderer.GetPropertyBlock(skyProperties);
            skyProperties.SetVector(StarDrift, new Vector4(starOffset.x, starOffset.y, 0f, 0f));
            skyRenderer.SetPropertyBlock(skyProperties);
        }

        internal Button SaveButton(bool placing) => placing ? placementSave : save;
        internal Vector3 DirectionAt(int index) => placed.GetChild(index).localPosition.normalized;
        internal void Move(int index, Vector3 direction, int yaw) => globe.PlaceOnSurface(placed.GetChild(index), direction, yaw);
        internal void SetTitle(string title) => placementTitle.text = title;

        internal void UpdateButtons(bool busy, bool changed, bool canUndo, bool undoPlacement, bool canRotate,
            int itemCount, int sky, int terrain, int grass)
        {
            undo.SetAvailable(!busy && canUndo);
            placementUndo.SetAvailable(!busy && undoPlacement);
            rotate.SetAvailable(!busy && canRotate);
            save.SetAvailable(!busy && changed);
            placementSave.SetAvailable(!busy && changed);
            remove.SetAvailable(itemCount > 0);
            for (int i = 0; i < skyChoices.Length; i++)
            {
                ((MobileButton)skyChoices[i]).SetAvailable(!busy);
                skyChoices[i].targetGraphic.color = i == sky ? shelfSelections[3].color : skyCardColor;
            }
            for (int i = 0; i < terrainChoices.Length; i++)
            {
                ((MobileButton)terrainChoices[i]).SetAvailable(!busy);
                terrainChoices[i].targetGraphic.color = i == terrain ? shelfSelections[4].color : skyCardColor;
            }
            for (int i = 0; i < grassChoices.Length; i++)
            {
                ((MobileButton)grassChoices[i]).SetAvailable(!busy);
                grassChoices[i].targetGraphic.color = i == grass ? shelfSelections[4].color : skyCardColor;
            }
        }

        internal void PopulateShelves(Action<int> selectTool, Action<int> chooseSky, Action<int> chooseTerrain, Action<int> chooseGrass)
        {
            var nextColumn = new int[shelfContents.Length];
            for (int i = 0; i < catalog.DecorationCount; i++)
            {
                int index = i;
                var item = catalog[i];
                var columns = shelfContents[(int)item.shelf];
                var card = Instantiate(shelfCard, columns.GetChild(nextColumn[(int)item.shelf]++ % columns.childCount), false);
                card.Bind(item.displayName, item.NameReference, item.preview, () => selectTool(index));
            }

            skyChoices = new Button[catalog.SkyCount];
            for (int i = 0; i < skyChoices.Length; i++)
            {
                int index = i;
                var sky = catalog.Sky(i);
                var columns = shelfContents[3];
                var card = Instantiate(shelfCard, columns.GetChild(i % columns.childCount), false);
                skyChoices[i] = card.Bind(sky.displayName, sky.NameReference, sky.preview, () => chooseSky(index));
            }
            terrainChoices = new Button[catalog.TerrainCount];
            var terrainColumns = shelfContents[4];
            for (int i = 0; i < terrainChoices.Length; i++)
            {
                int index = i;
                var preset = catalog.Terrain(i);
                var card = Instantiate(shelfCard, terrainColumns.GetChild(i % terrainColumns.childCount), false);
                terrainChoices[i] = card.Bind(preset.displayName, preset.NameReference, preset.preview, () => chooseTerrain(index));
            }
            grassChoices = new Button[catalog.GrassCount];
            for (int i = 0; i < grassChoices.Length; i++)
            {
                int index = i;
                var palette = catalog.Grass(i);
                var column = terrainColumns.GetChild((terrainChoices.Length + i) % terrainColumns.childCount);
                var card = Instantiate(shelfCard, column, false);
                grassChoices[i] = card.Bind(palette.displayName, palette.localizedName, palette.preview, () => chooseGrass(index));
            }
            if (skyChoices.Length > 0) skyCardColor = skyChoices[0].targetGraphic.color;
        }

        internal void PreviewTerrain(int index, int grass)
        {
            globe.ApplyTerrain(catalog.Terrain(index), catalog.Grass(grass));
        }

        internal void PreviewSky(int index)
        {
            var sky = catalog.Sky(index);
            skyRenderer.sharedMaterial = sky.material;
            bool showStars = sky.material.HasProperty(Stars) && sky.material.GetFloat(Stars) > 0f;
            if (showStars != hasStars)
            {
                hasStars = showStars;
                if (showStars)
                {
                    skyProperties ??= new MaterialPropertyBlock();
                    globe.Turned += ShiftStars;
                }
                else globe.Turned -= ShiftStars;
            }
            cloudLayer.enabled = sky.cloudMaterial != null;
            if (cloudLayer.enabled) cloudLayer.sharedMaterial = sky.cloudMaterial;
        }

        internal void FrameSelection(int index, bool moving)
        {
            Transform model = globe.FocusedDecoration;
            bool editing = !model;
            if (editing && index >= 0 && index < placed.childCount) model = placed.GetChild(index);
            if (model != framedModel || (!model && selectionMeshes.Count > 0))
            {
                framedModel = model;
                selectionMeshes.Clear();
                if (model) model.GetComponentsInChildren(false, selectionMeshes);
            }
            bool visible = model && selectionMeshes.Count > 0 && !SystemUI.PopupCapturesInput &&
                Vector3.Dot(model.position - globe.transform.position, planetCamera.transform.position - model.position) > 0f;
            var parent = (RectTransform)selectionFrame.parent;
            Rect screenBounds = default;
            if (visible) visible = PlanetView.TryGetScreenBounds(selectionMeshes, planetCamera, out screenBounds);
            if (visible)
            {
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screenBounds.min, null, out var min);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, screenBounds.max, null, out var max);
                var safe = Screen.safeArea;
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, safe.min, null, out var low);
                RectTransformUtility.ScreenPointToLocalPointInRectangle(parent, safe.max, null, out var high);
                if (editing)
                {
                    var bar = (RectTransform)placement.transform;
                    low.y = Mathf.Max(low.y, parent.InverseTransformPoint(bar.TransformPoint(new Vector3(0, bar.rect.yMax))).y);
                }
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
            bool toolsVisible = visible && editing && !moving;
            if (selectionTools.gameObject.activeSelf != toolsVisible) selectionTools.gameObject.SetActive(toolsVisible);
        }

        internal void RebuildPlaced(List<PlanetItem> items, bool visiting)
        {
            while (placed.childCount > 0)
            {
                var child = placed.GetChild(placed.childCount-1);
                child.gameObject.SetActive(false);
                child.SetParent(null);
                Destroy(child.gameObject);
            }
            foreach (var item in items) catalog.Draw(item, globe, placed, visiting || !string.IsNullOrEmpty(item.giftFrom));
        }
        internal void Draw(PlanetItem item) => catalog.Draw(item, globe, placed);

        internal void Remove(int index)
        {
            var model = placed.GetChild(index);
            model.gameObject.SetActive(false);
            model.SetParent(null);
            Destroy(model.gameObject);
        }

        internal void ShowPlacementHint(string message)
        {
            placementHint.text = message;
            placementToast.Stop();
            placementToast.Play();
        }
    }
}
