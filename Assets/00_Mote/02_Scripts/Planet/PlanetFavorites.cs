using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace Mote.Planet
{
    [Serializable]
    internal sealed class PlanetFavorite
    {
        public string playerId;
        public string handle;
    }

    internal sealed class PlanetFavorites
    {
        [Serializable] private sealed class Page { public PlanetFavorite[] planets; }
        [Serializable] private sealed class Import { public string[] playerIds; }

        private readonly string owner;
        private List<PlanetFavorite> confirmed;
        private readonly List<PlanetFavorite> visible = new();
        private readonly List<(PlanetFavorite planet, bool selected)> pending = new();
        private Task lastRequest = Task.CompletedTask;
        private Task refreshing;

        internal PlanetFavorites(string player, PlanetFavorite[] entries)
        {
            owner = player;
            confirmed = new List<PlanetFavorite>(entries ?? Array.Empty<PlanetFavorite>());
            Rebuild();
        }

        internal IReadOnlyList<PlanetFavorite> Planets => visible;
        internal bool Contains(string id) => visible.Exists(planet => planet.playerId == id);

        private static string LegacyKey(string player) => "Mote.PlanetFavorites." + player;

        internal static string LegacyPayload(string player)
        {
            if (!PlayerPrefs.HasKey(LegacyKey(player))) return null;
            try
            {
                var page = JsonUtility.FromJson<Page>(PlayerPrefs.GetString(LegacyKey(player)));
                if (page?.planets == null) return null;
                var ids = page.planets.Where(p => !string.IsNullOrEmpty(p?.playerId))
                    .Select(p => p.playerId).Distinct().ToArray();
                return JsonUtility.ToJson(new Import { playerIds = ids });
            }
            catch (ArgumentException) { return null; }
        }

        internal static void FinishImport(string player)
        {
            PlayerPrefs.DeleteKey(LegacyKey(player));
            PlayerPrefs.Save();
        }

        internal Task Reload()
        {
            if (refreshing == null || refreshing.IsCompleted)
                refreshing = Enqueue(async () =>
                {
                    var page = JsonUtility.FromJson<Page>(await PlanetApi.Send("me/favorites", "GET"));
                    if (page?.planets == null) throw new InvalidOperationException("즐겨찾기를 불러오지 못했어요.");
                    confirmed = new List<PlanetFavorite>(page.planets);
                    Rebuild();
                });
            return refreshing;
        }

        internal async Task Set(string target, string handle, bool selected)
        {
            var change = (new PlanetFavorite { playerId = target, handle = handle.TrimStart('@') }, selected);
            pending.Add(change);
            Rebuild();
            try
            {
                await Enqueue(async () =>
                {
                    await PlanetApi.Send("me/favorites/" + Uri.EscapeDataString(target), selected ? "PUT" : "DELETE");
                    Apply(confirmed, change);
                });
            }
            finally
            {
                pending.Remove(change);
                Rebuild();
            }
        }

        private void Rebuild()
        {
            visible.Clear();
            visible.AddRange(confirmed);
            foreach (var change in pending) Apply(visible, change);
        }

        private static void Apply(List<PlanetFavorite> list, (PlanetFavorite planet, bool selected) change)
        {
            list.RemoveAll(p => p.playerId == change.planet.playerId);
            if (change.selected) list.Insert(0, change.planet);
        }

        // Preserve tap order even when a second tap arrives before the first HTTP response.
        private Task Enqueue(Func<Task> request)
        {
            var next = After(lastRequest, request);
            lastRequest = next;
            return next;
        }

        private async Task After(Task previous, Func<Task> request)
        {
            try { await previous; }
            catch (Exception) { /* Each request reports its own failure to its caller. */ }
            if (PlanetApi.Favorites != this || PlanetApi.Player != owner) throw new OperationCanceledException();
            await request();
        }
    }
}
