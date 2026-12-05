using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Mote.UI;
using UnityEngine;
using UnityEngine.Purchasing;

namespace Mote.Planet
{
    public sealed class PlanetShop : MonoBehaviour
    {
        private const string Pass = "mote_ad_free_30d";
        [SerializeField] private PlanetMenu menu;
        internal event Action Changed;
        private StoreController store;
        private readonly Dictionary<string, Product> products = new(StringComparer.Ordinal);
        private bool connecting, purchasing;
        private readonly System.Threading.SemaphoreSlim verification = new(1, 1);
        private bool historyReady, fetchingProducts, productsChecked;
        private TaskCompletionSource<Orders> restoreHistory;
        private PendingOrder unverified;
        private double expires;
        private int visibilityRequest;
        private bool visibilityInFlight;
        private string visibilityPlayer;
        private HashSet<string> visibleProducts;
        private Dictionary<string, string> decorationProducts = new(StringComparer.Ordinal);
        internal bool VisibilityLoaded => visibleProducts != null && visibilityPlayer == PlanetApi.Player && productsChecked;
        internal bool VisibilityFailed { get; private set; }
        [Serializable] private class DecorationProduct { public string productId, kind; }
        [Serializable] private class Visibility { public string[] visibleProductIds, ownedDecorations; public DecorationProduct[] decorationProducts; }
        [Serializable] private class Claim { public string token, productId; }
        [Serializable] private class Access { public long remainingSeconds; public string[] ownedDecorations; }
        [Serializable] private class History : Access { public long purchaseCount; }

        private void Start()
        {
            if (!menu) return;
            ApplyAccess(Math.Max(0, PlanetApi.AdFreeUntil - Time.realtimeSinceStartupAsDouble));
            if (Application.platform == RuntimePlatform.Android && PlanetApi.Player != null) InitializeStore();
        }

        private void InitializeStore()
        {
            if (store != null) return;
            store = UnityIAPServices.StoreController();
            store.OnStoreConnected += Connected;
            store.OnStoreDisconnected += Disconnected;
            store.OnProductsFetched += Products;
            store.OnProductsFetchFailed += ProductsFailed;
            store.OnPurchasesFetched += Fetched;
            store.OnPurchasesFetchFailed += FetchFailed;
            store.OnPurchasePending += Verify;
            store.OnPurchaseFailed += Failed;
            store.OnPurchaseDeferred += Deferred;
            store.OnPurchaseConfirmed += Confirmed;
            store.ProcessPendingOrdersOnPurchasesFetched(false);
            Connect();
        }

        private void OnDestroy()
        {
            restoreHistory?.TrySetCanceled();
            if (store == null) return;
            store.OnStoreConnected -= Connected;
            store.OnStoreDisconnected -= Disconnected;
            store.OnProductsFetched -= Products;
            store.OnProductsFetchFailed -= ProductsFailed;
            store.OnPurchasesFetched -= Fetched;
            store.OnPurchasesFetchFailed -= FetchFailed;
            store.OnPurchasePending -= Verify;
            store.OnPurchaseFailed -= Failed;
            store.OnPurchaseDeferred -= Deferred;
            store.OnPurchaseConfirmed -= Confirmed;
        }

        private async void Connect()
        {
            if (connecting || store == null) return;
            connecting = true;
            try { await store.Connect(); }
            catch (Exception) { if (this) Disconnected(null); }
        }

        private void Connected()
        {
            connecting = false;
            FetchProducts();
        }

        private void FetchProducts()
        {
            if (fetchingProducts) return;
            fetchingProducts = true;
            var catalog = Resources.Load<PlanetShopCatalog>("PlanetShopCatalog");
            store.FetchProducts(catalog.items.Select(item => new ProductDefinition(item.productId, item.productType)).ToList(),
                new NoRetriesPolicy());
        }

        private void RefreshStoreProducts()
        {
            if (Application.platform != RuntimePlatform.Android) return;
            if (store == null) InitializeStore();
            else if (store.GetConnectionState() == ConnectionState.Connected) FetchProducts();
            else Connect();
        }

        private void Disconnected(StoreConnectionFailureDescription reason)
        {
            connecting = purchasing = historyReady = fetchingProducts = false;
            productsChecked = true;
            products.Clear();
            RestoreFailed();
            Changed?.Invoke();
        }

        private void ProductsFailed(ProductFetchFailed reason)
        {
            // Unity reports a partial failure after the success callback for the same request.
            if (fetchingProducts) Products(new List<Product>());
        }

        private void Products(List<Product> fetched)
        {
            fetchingProducts = false;
            productsChecked = true;
            products.Clear();
            foreach (var product in fetched)
                if (product.availableToPurchase) products[product.definition.id] = product;
            Changed?.Invoke();
            if (!historyReady && store.GetConnectionState() == ConnectionState.Connected) store.FetchPurchases();
        }
        private void Fetched(Orders orders)
        {
            historyReady = true;
            if (restoreHistory?.TrySetResult(orders) == true) return;
            foreach (var order in orders.PendingOrders) Verify(order);
        }

        private void RestoreFailed() => restoreHistory?.TrySetException(new InvalidOperationException());

        private void FetchFailed(PurchasesFetchFailureDescription reason)
        {
            historyReady = false;
            RestoreFailed();
        }

        internal async Task<string> Restore(string player)
        {
            if (player == null || player != PlanetApi.Player || purchasing || restoreHistory != null)
                throw new InvalidOperationException();
            bool incomplete = false;
            if (Application.platform == RuntimePlatform.Android)
            {
                var pending = new TaskCompletionSource<Orders>(TaskCreationOptions.RunContinuationsAsynchronously);
                restoreHistory = pending;
                try
                {
                    if (store == null) InitializeStore();
                    else if (store.GetConnectionState() != ConnectionState.Connected) Connect();
                    else store.FetchPurchases();
                    if (await Task.WhenAny(pending.Task, Task.Delay(20000)) != pending.Task)
                        throw new TimeoutException();
                    var orders = await pending.Task;
                    foreach (var order in orders.PendingOrders.Cast<Order>().Concat(orders.ConfirmedOrders))
                    {
                        if (!BelongsTo(order, player)) continue;
                        try { await Grant(order, player); }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception) { incomplete = true; }
                    }
                }
                finally { restoreHistory = null; }
            }

            if (!this || player != PlanetApi.Player) throw new OperationCanceledException();
            var revision = expires;
            var ownership = PlanetApi.OwnedDecorations;
            var access = JsonUtility.FromJson<History>(await PlanetApi.Send("shop/history", "GET"));
            if (!this || player != PlanetApi.Player) throw new OperationCanceledException();
            if (expires == revision) ApplyAccess(access.remainingSeconds);
            if (PlanetApi.OwnedDecorations == ownership && access.ownedDecorations != null)
                PlanetApi.OwnedDecorations = access.ownedDecorations;
            Changed?.Invoke();
            if (incomplete) return "일부 구매를 확인하지 못했어요. 잠시 후 다시 시도해 주세요.";
            return access.purchaseCount > 0
                ? $"구매 내역 {access.purchaseCount}건을 확인했어요." : "복구할 구매 내역이 없어요.";
        }
        private void Failed(FailedOrder order)
        {
            purchasing = false;
            Changed?.Invoke();
            if (order.FailureReason != PurchaseFailureReason.UserCancelled)
                SystemUI.ShowNotice("상점", "결제를 완료하지 못했어요. 다시 시도해 주세요.");
        }
        private void Deferred(DeferredOrder order)
        {
            purchasing = false;
            Changed?.Invoke();
            SystemUI.ShowNotice("상점", "스토어에서 결제 승인을 기다리고 있어요.");
        }
        private void Confirmed(Order order)
        {
            purchasing = false;
            if (order is FailedOrder) historyReady = false;
        }

        private void ApplyAccess(double seconds)
        {
            expires = Time.realtimeSinceStartupAsDouble + seconds;
            PlanetApi.AdFreeUntil = expires;
            if (!menu) return;
            menu.SetBannerVisible(seconds <= 0);
            Changed?.Invoke();
            CancelInvoke(nameof(Expire));
            if (seconds > 0) Invoke(nameof(Expire), (float)Math.Min(seconds + .5, 86400));
        }

        private void Expire() => ApplyAccess(Math.Max(0, expires - Time.realtimeSinceStartupAsDouble));
        private async void OnApplicationPause(bool paused)
        {
            if (!menu || paused || PlanetApi.Player == null || expires == 0) return;
            Expire();
            string player = PlanetApi.Player;
            double previous = expires;
            try
            {
                var access = JsonUtility.FromJson<Access>(await PlanetApi.Send("shop/pass", "GET"));
                if (this && player == PlanetApi.Player && expires == previous) ApplyAccess(access.remainingSeconds);
            }
            catch (InvalidOperationException) { }
        }

        public void Open()
        {
            menu.OpenShop();
        }

        internal async void RefreshVisibility(bool opening)
        {
            if (!opening && visibilityInFlight) return;
            if (Application.platform != RuntimePlatform.Android)
            {
                visibilityPlayer = PlanetApi.Player;
                visibleProducts = new HashSet<string>(StringComparer.Ordinal);
                productsChecked = true;
                Changed?.Invoke();
                return;
            }
            int request = ++visibilityRequest;
            string player = PlanetApi.Player;
            var ownership = PlanetApi.OwnedDecorations;
            visibilityInFlight = true;
            if (opening)
            {
                visibleProducts = null;
                VisibilityFailed = false;
                productsChecked = false;
                Changed?.Invoke();
            }
            RefreshStoreProducts();
            try
            {
                var result = JsonUtility.FromJson<Visibility>(await PlanetApi.Send("shop/visibility", "GET"));
                if (!this || request != visibilityRequest || player != PlanetApi.Player) return;
                if (result?.visibleProductIds == null) throw new InvalidOperationException();
                decorationProducts = (result.decorationProducts ?? Array.Empty<DecorationProduct>())
                    .ToDictionary(product => product.productId, product => product.kind, StringComparer.Ordinal);
                if (PlanetApi.OwnedDecorations == ownership && result.ownedDecorations != null)
                    PlanetApi.OwnedDecorations = result.ownedDecorations;
                visibilityPlayer = player;
                visibleProducts = new HashSet<string>(result.visibleProductIds, StringComparer.Ordinal);
                VisibilityFailed = false;
            }
            catch (Exception)
            {
                if (!this || request != visibilityRequest || player != PlanetApi.Player) return;
                visibleProducts = null;
                VisibilityFailed = true;
            }
            finally
            {
                if (request == visibilityRequest) visibilityInFlight = false;
            }
            Changed?.Invoke();
        }

        internal bool IsVisible(string id) => VisibilityLoaded && visibleProducts.Contains(id) && products.ContainsKey(id);

        private bool IsOwned(string id) => decorationProducts.TryGetValue(id, out string kind) &&
            PlanetApi.OwnedDecorations.Contains(kind);

        private bool IsSupported(string id) => id == Pass || decorationProducts.ContainsKey(id);

        internal void Display(PlanetShopCard card)
        {
            var item = card.Item;
            bool pass = item.productId == Pass;
            double remaining = expires - Time.realtimeSinceStartupAsDouble;
            string price = products[item.productId].metadata.localizedPriceString;
            bool active = pass && remaining > 0;
            bool owned = IsOwned(item.productId);
            string label = active ? "이용 중" : owned ? "보유 중" : purchasing ? "확인 중" : unverified != null ? "구매 확인" : price;
            card.Display(label, IsSupported(item.productId) && !owned && !active && !purchasing,
                active ? $"{DateTime.Now.AddSeconds(remaining):yyyy.MM.dd HH:mm}까지" : null);
        }

        internal void Choose(string id)
        {
            if (!IsVisible(id) || !IsSupported(id) || purchasing || IsOwned(id) ||
                (id == Pass && expires > Time.realtimeSinceStartupAsDouble)) return;
            if (unverified != null)
            {
                if (!BelongsTo(unverified, PlanetApi.Player)) return;
                purchasing = true;
                Changed?.Invoke();
                Verify(unverified);
                return;
            }
            if (!products.TryGetValue(id, out var product) || !product.availableToPurchase)
            {
                RefreshStoreProducts();
                SystemUI.ShowNotice("상점", "지금은 스토어에 연결할 수 없어요.");
                return;
            }
            if (!historyReady || restoreHistory != null)
            {
                store.FetchPurchases();
                SystemUI.ShowNotice("상점", "구매 내역을 확인한 뒤 다시 시도해 주세요.");
                return;
            }
            Buy(product);
        }

        private static string BillingAccount(string player)
        {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(player))).Replace("-", "").ToLowerInvariant();
        }

        private void Buy(Product product)
        {
            if (purchasing || product == null || PlanetApi.Player == null) return;
            store.GooglePlayStoreExtendedService.SetObfuscatedAccountId(BillingAccount(PlanetApi.Player));
            purchasing = true;
            Changed?.Invoke();
            try { store.PurchaseProduct(product); }
            catch (Exception) { purchasing = false; Changed?.Invoke(); SystemUI.ShowNotice("상점", "결제창을 열지 못했어요. 다시 시도해 주세요."); }
        }

        private static bool BelongsTo(Order order, string player) =>
            player != null && order.Info.Google?.ObfuscatedAccountId == BillingAccount(player);

        private async Task Grant(Order order, string player)
        {
            await verification.WaitAsync();
            try
            {
                if (!this || PlanetApi.Player != player) throw new OperationCanceledException();
                var pendingOrder = order as PendingOrder;
                if (pendingOrder != null) unverified = pendingOrder;
                var item = order.CartOrdered.Items().Single();
                var claim = JsonUtility.ToJson(new Claim { token = order.Info.Google.PurchaseToken, productId = item.Product.definition.storeSpecificId });
                var access = JsonUtility.FromJson<Access>(await PlanetApi.Send("shop/google", "POST", claim));
                if (!this || PlanetApi.Player != player) throw new OperationCanceledException();
                if (access.ownedDecorations != null) PlanetApi.OwnedDecorations = access.ownedDecorations;
                ApplyAccess(access.remainingSeconds);
                if (pendingOrder != null)
                {
                    if (unverified == pendingOrder) unverified = null;
                    store.ConfirmPurchase(pendingOrder);
                }
            }
            finally { verification.Release(); }
        }

        private async void Verify(PendingOrder order)
        {
            var player = PlanetApi.Player;
            if (!BelongsTo(order, player)) return;
            try
            {
                await Grant(order, player);
                if (purchasing) SystemUI.ShowNotice("상점", "구매한 상품을 적용했어요.");
            }
            catch (Exception)
            {
                if (this && purchasing) SystemUI.ShowNotice("상점", "스토어에서 구매를 확인하지 못했어요. 잠시 후 다시 시도해 주세요.");
            }
            finally { purchasing = false; if (this) Changed?.Invoke(); }
        }
    }
}
