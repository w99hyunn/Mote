using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace Mote.Planet
{
    internal sealed class ChatHistoryCache
    {
        private readonly string directory;
        private readonly ChatCacheCipher cipher;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        private static void RemoveLegacyFiles()
        {
            var legacy = Path.Combine(Application.persistentDataPath, "ChatCache", "v1");
            if (!Directory.Exists(legacy)) return;
            foreach (var account in Directory.GetDirectories(legacy))
            {
                if (!IsHash(Path.GetFileName(account))) continue;
                foreach (var file in Directory.GetFiles(account))
                {
                    var name = Path.GetFileName(file);
                    if (name.Length > 64 && IsHash(name.Substring(0, 64)) &&
                        (name.Substring(64) == ".json" || name.Substring(64) == ".json.tmp"))
                        File.Delete(file);
                }
            }
        }

        private static bool IsHash(string name) => name.Length == 64 && name.All(Uri.IsHexDigit);
        private static Task pending = Task.CompletedTask;

        internal ChatHistoryCache(string player, Uri endpoint, string cacheKey)
        {
            cipher = new ChatCacheCipher(cacheKey);
            directory = AccountDirectory(player, endpoint);
        }

        private static string AccountDirectory(string player, Uri endpoint) =>
            Path.Combine(Application.persistentDataPath, "ChatCache", "v2", Key(endpoint.AbsoluteUri + "\n" + player));

        private bool erased;
        internal Task Erase()
        {
            erased = true;
            return EraseDirectory(directory);
        }
        internal static Task EraseAccount(string player, Uri endpoint) => EraseDirectory(AccountDirectory(player, endpoint));

        private static Task EraseDirectory(string directory) => Enqueue(() =>
        {
            if (Directory.Exists(directory))
                foreach (var path in Directory.GetFiles(directory, "*.bin*"))
                    File.Delete(path);
            return true;
        });

        private static string Key(string value)
        {
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-", "");
        }

        // Calls are scheduled on Unity's main thread. Serialize disk work across scene changes.
        private static Task<T> Enqueue<T>(Func<T> work)
        {
            var next = pending.ContinueWith(_ => work(), TaskScheduler.Default);
            pending = next;
            return next;
        }

        internal Task<Dictionary<string, ChatEntry[]>> ReadFriends(string[] friends) => Enqueue(() =>
        {
            var result = new Dictionary<string, ChatEntry[]>();
            if (!Directory.Exists(directory)) return result;
            var allowed = friends.ToDictionary(id => Key(id) + ".bin");
            foreach (var path in Directory.GetFiles(directory, "*.bin"))
            {
                if (Path.GetFileName(path) is "outbox.bin" or "profiles.bin") continue;
                if (!allowed.TryGetValue(Path.GetFileName(path), out var id))
                {
                    File.Delete(path);
                    continue;
                }
                try
                {
                    var items = JsonUtility.FromJson<ChatPage>(cipher.Open(id, File.ReadAllBytes(path)))?.items;
                    if (items != null && items.All(item => item != null && item.seq > 0 && item.text != null))
                        result[id] = items;
                }
                catch (Exception error) when (error is IOException || error is ArgumentException || error is CryptographicException || error is InvalidDataException)
                {
                    // The server can supply this room again.
                }
            }
            return result;
        });

        internal Task<SocialProfile[]> ReadProfiles() => Enqueue(() =>
        {
            var file = Path.Combine(directory, "profiles.bin");
            return File.Exists(file)
                ? JsonUtility.FromJson<ProfilesPage>(cipher.Open("profiles", File.ReadAllBytes(file)))?.items
                : Array.Empty<SocialProfile>();
        });

        internal void StoreProfiles(SocialProfile[] profiles) =>
            _ = Save("profiles", "profiles", new ProfilesPage { items = profiles });

        internal Task<ChatEntry[]> ReadOutbox() => Enqueue(() =>
        {
            var file = Path.Combine(directory, "outbox.bin");
            return File.Exists(file)
                ? JsonUtility.FromJson<ChatPage>(cipher.Open("outbox", File.ReadAllBytes(file)))?.items
                : Array.Empty<ChatEntry>();
        });

        internal void Store(string id, ChatEntry[] entries) => _ = Save(Key(id), id, new ChatPage { items = entries });
        internal Task StoreOutbox(ChatEntry[] entries) => Save("outbox", "outbox", new ChatPage { items = entries });

        private async Task Save(string name, string id, object data)
        {
            if (erased) return;
            try
            {
                await Enqueue(() =>
                {
                    Directory.CreateDirectory(directory);
                    var file = Path.Combine(directory, name + ".bin");
                    var temp = file + ".tmp";
                    File.WriteAllBytes(temp, cipher.Seal(id, JsonUtility.ToJson(data)));
                    if (File.Exists(file)) File.Replace(temp, file, null);
                    else File.Move(temp, file);
                    return true;
                });
            }
            catch (Exception error)
            {
                Debug.LogWarning("대화 캐시를 저장하지 못했어요. " + error.GetType().Name);
            }
        }
    }
}
