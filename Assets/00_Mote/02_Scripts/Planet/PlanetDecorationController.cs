using System.Linq;
using Mote.UI;
using UnityEngine;

namespace Mote.Planet
{
    public sealed class PlanetDecorationController : MonoBehaviour
    {
        private const int PlacementLimit = 256;
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetView globe;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private PlanetDecorationView view;
        private readonly PlanetDecorationDraft model = new();
        private int grabbed = -1, lastPlaced = -1;
        private int tool;
        internal bool Editing { get; private set; }
        internal bool Changed => model.IsChanged(menu.CurrentPlanet);
        private bool busy => menu.IsBusy;
        private bool Visiting => menu.IsVisiting;

        private void OnEnable()
        {
            globe.SurfaceTapped += Tap;
            globe.TryGrab += Grab;
            globe.MoveGrab += MoveGrab;
            globe.EndGrab += EndGrab;
        }

        private void OnDisable()
        {
            EndGrab(false);
            globe.SurfaceTapped -= Tap;
            globe.TryGrab -= Grab;
            globe.MoveGrab -= MoveGrab;
            globe.EndGrab -= EndGrab;
        }

        internal void Initialize() => view.PopulateShelves(SelectTool, ChooseSky, ChooseTerrain, ChooseGrass);
        private void LateUpdate() => view.FrameSelection(menu.IsPlacementOpen ? lastPlaced : -1, grabbed >= 0);
        internal void Refresh() => view.UpdateButtons(busy, Changed, model.PreviousItems != null,
            model.PreviousItems != null && model.UndoItem == lastPlaced, tool >= 0 && lastPlaced >= 0,
            model.Items.Count, model.Sky, model.Terrain, model.Grass);
        private void Buttons() => Refresh();
        private void RememberEdit(int item = -1) => model.Remember(item);
        public void Palette()
        {
            if (!busy) menu.ShowDecoration();
        }
        internal void Discard()
        {
            if (Editing) Restore();
            Editing = false;
        }

        private int NearestDecoration(Vector3 direction)
        {
            float closest = 9f;
            int index = -1;
            for (int i = 0; i < model.Items.Count; i++)
            {
                if (catalog.IndexOf(model.Items[i].kind) < 0) continue;
                float angle = Vector3.Angle(model.Items[i].Direction, direction);
                if (angle >= closest) continue;
                index = i;
                closest = angle;
            }
            return index;
        }

        private bool Grab(Vector3 direction, bool held)
        {
            if (busy || Visiting || menu.IsTraveling || menu.UtilitiesOpen) return false;
            bool fromHome = held && !menu.HasPanel;
            if (!fromHome && (!Editing || !menu.IsPlacementOpen || tool < 0)) return false;
            int index = globe.PressedDecorationIndex;
            if (index < 0) index = NearestDecoration(direction);
            if (index < 0) return false;
            if (held)
            {
                int kind = catalog.IndexOf(model.Items[index].kind);
                if (kind < 0 || !CanPlace(kind)) return false;
                Editing = true;
                SelectTool(kind);
                lastPlaced = index;
                view.ShowPlacementHint(MoteLocalization.Get("DragToMove"));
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
            view.Move(grabbed, n, model.Items[grabbed].yaw);
        }
        internal void EndGrab(bool commit)
        {
            if (grabbed < 0) return;
            int index = grabbed;
            var n = view.DirectionAt(index);
            if (commit)
            {
                RememberEdit(index);
                var item = model.Items[index];
                item.x = n.x;
                item.y = n.y;
                item.z = n.z;
                model.Items[index] = item;
                lastPlaced = index;
                Buttons();
            }
            else MoveGrab(model.Items[index].Direction.normalized);
            grabbed = -1;
        }

        private void ChooseTerrain(int index)
        {
            if (busy || !Editing || Visiting || index == model.Terrain) return;
            RememberEdit();
            PreviewTerrain(index, model.Grass);
            Buttons();
        }

        private void ChooseGrass(int index)
        {
            if (busy || !Editing || Visiting || index == model.Grass) return;
            RememberEdit();
            PreviewTerrain(model.Terrain, index);
            Buttons();
        }

        private void PreviewTerrain(int index, int grass)
        {
            model.Terrain = index;
            model.Grass = grass;
            view.PreviewTerrain(index, grass);
        }

        private void PreviewSky(int index)
        {
            model.Sky = index;
            view.PreviewSky(index);
        }

        public void ChooseSky(int index)
        {
            if (busy || !Editing || Visiting || index == model.Sky) return;
            RememberEdit();
            PreviewSky(index);
            Buttons();
        }

        public void Decorate()
        {
            if (busy) return;
            if (Visiting) { menu.OpenGiftPanel(); return; }
            Editing = true;
            menu.ShowDecoration();
            if (menu.CurrentPlanet.owner == null && PlanetApi.Player != null) menu.Run(async () => menu.ApplyPlanet(await PlanetApi.Read(PlanetApi.Player)));
        }
        public void SelectTool(int index)
        {
            if (!Editing || busy) return;
            if (index >= 0 && !CanPlace(index))
            {
                SystemUI.ShowNotice(MoteLocalization.Get("Decorate"), MoteLocalization.Get("BuyBeforePlace"));
                return;
            }
            tool = index;
            lastPlaced = -1;
            view.SetTitle(index < 0 ? MoteLocalization.Get("RemoveDecoration") : catalog[index].Name);
            menu.ShowPlacement();
            view.ShowPlacementHint(tool < 0 ? MoteLocalization.Get("TapRemove") : MoteLocalization.Get("TapPlace"));
        }

        private bool CanPlace(int index) => !catalog[index].requiresPurchase ||
            PlanetApi.OwnedDecorations.Contains(catalog[index].kind);

        private void Tap(Vector3 n)
        {
            if (busy || SystemUI.PopupCapturesInput) return;
            if (!Editing || !menu.IsPlacementOpen) return;
            if (tool < 0)
            {
                int near = globe.PressedDecorationIndex;
                if (near < 0) near = NearestDecoration(n);
                if (near < 0) return;
                RemoveDecoration(near);
            }
            else
            {
                if (!CanPlace(tool)) return;
                if (model.Items.Count >= PlacementLimit)
                {
                    view.ShowPlacementHint(MoteLocalization.Get("DecorationLimit", PlacementLimit));
                    return;
                }
                var item = new PlanetItem { id=System.Guid.NewGuid().ToString(), kind=catalog[tool].kind, x=n.x, y=n.y, z=n.z };
                RememberEdit(model.Items.Count);
                lastPlaced = model.Items.Count;
                model.Items.Add(item);
                view.Draw(item);
            }
            Buttons();
        }

        public void RemoveSelected()
        {
            if (busy || !Editing || Visiting || !menu.IsPlacementOpen || lastPlaced < 0 || lastPlaced >= model.Items.Count) return;
            RemoveDecoration(lastPlaced);
            Palette();
        }

        private void RemoveDecoration(int index)
        {
            EndGrab(false);
            RememberEdit();
            lastPlaced = -1;
            view.Remove(index);
            model.Items.RemoveAt(index);
        }

        public void RotatePlaced()
        {
            if (busy || !Editing || lastPlaced < 0 || lastPlaced >= model.Items.Count) return;
            RememberEdit(lastPlaced);
            var item = model.Items[lastPlaced];
            item.yaw = (item.yaw+45)%360;
            model.Items[lastPlaced] = item;
            view.Move(lastPlaced, item.Direction, item.yaw);
            Buttons();
        }
        public void UndoEdit()
        {
            if (busy || model.PreviousItems==null) return;
            model.Items.Clear();
            model.Items.AddRange(model.PreviousItems);
            PreviewTerrain(model.PreviousTerrain, model.PreviousGrass);
            PreviewSky(model.PreviousSky);
            model.PreviousItems=null;
            lastPlaced = lastPlaced == model.UndoItem && model.UndoItem < model.Items.Count ? model.UndoItem : -1;
            view.RebuildPlaced(model.Items, Visiting);
            Buttons();
        }
        public void SaveLayout() => menu.Run(async () =>
        {
            var saveButton = view.SaveButton(menu.IsPlacementOpen);
            MobileButton.SetWorking(saveButton, true);
            var baseline = menu.CurrentPlanet;
            PlanetData saved;
            try { saved = await PlanetApi.Save(baseline.revision, model.Items.ToArray(), model.Sky, model.Terrain, model.Grass); }
            catch (PlanetApi.RequestError e) when (e.Status == 409)
            {
                var latest = await PlanetApi.Read(baseline.owner);
                if (!this || menu.CurrentPlanet != baseline) return;
                model.Rebase(baseline, latest);
                var draft = model.Items.ToArray();
                int sky = model.Sky, terrain = model.Terrain, grass = model.Grass;
                menu.ApplyPlanet(latest);
                model.Items.Clear();
                model.Items.AddRange(draft);
                PreviewSky(sky);
                PreviewTerrain(terrain, grass);
                view.RebuildPlaced(model.Items, Visiting);
                Buttons();
                SystemUI.ShowNotice(MoteLocalization.Get("Decorate"), MoteLocalization.Get("LayoutRebased"));
                return;
            }
            finally { if (this) MobileButton.SetWorking(saveButton, false); }
            if (!this || menu.CurrentPlanet != baseline || saved == null || saved.owner != baseline.owner) return;
            saved.notes = baseline.notes;
            saved.handles = baseline.handles;
            PlanetApi.CacheOwnPlanet(saved);
            menu.ApplyPlanet(saved);
            Editing = false;
            menu.ClosePanel();
        });

        internal void Restore()
        {
            model.Items.Clear();
            model.Items.AddRange(menu.CurrentPlanet.items);
            PreviewTerrain(menu.CurrentPlanet.terrain, menu.CurrentPlanet.grass);
            PreviewSky(menu.CurrentPlanet.sky);
            model.PreviousItems = null;
            lastPlaced = -1;
            view.RebuildPlaced(model.Items, Visiting);
        }
    }
}
