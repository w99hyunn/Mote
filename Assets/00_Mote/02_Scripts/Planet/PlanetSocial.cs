using Mote.UI;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using TMPro;
using Unity.Services.Friends;
using Unity.Services.Friends.Notifications;
using Unity.Services.Friends.Models;
using UnityEngine;
using UnityEngine.UI;

namespace Mote.Planet
{
    [Serializable] internal class SocialProfile { public string playerId, handle; }
    [Serializable] internal class ProfilesPage { public SocialProfile[] items; }
    [Serializable] internal class ProfileIds { public string[] playerIds; }
    [Serializable] internal class HandleChange { public string value; }
    [Serializable] internal class ChatEntry { public long seq, sentAt; public string id, sender, target, text; public float[] viewpoint; }
    [Serializable] internal class ChatPage { public ChatEntry[] items; }
    [Serializable] internal class Conversation { public string peer,text; public long seq; public bool invitation; }
    [Serializable] internal class InboxPage { public Conversation[] items; }
    [Serializable] internal class ChatPost { public string id, text; public float[] viewpoint; }

    public sealed class PlanetSocial : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private PlanetSocialView presentation;
        private PlanetSocialModel session;
        private PlanetSocialModel model => session ??= PlanetApi.Messenger ?? new PlanetSocialModel();
        [SerializeField] private TMP_Text title;
        [SerializeField] private TMP_InputField input;
        [SerializeField] private Button primary, sendMessage, back;
        [SerializeField] private Button myProfile, editProfile, copyHandle, blockedPlayers;
        [SerializeField] private GameObject profileCard;
        [SerializeField] private TMP_Text profileHandle, profileStats, profileSky, entryHandle;
        [SerializeField] private Image skyPreview;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private Animator pageMotion;
        [SerializeField] private CanvasGroup pageContent;
        private Coroutine pageTransition;
        private string lastQuery;

        private void Navigate(Action change, bool back = false)
        {
            if (pageTransition != null) return;
            pageTransition = StartCoroutine(ChangePage(change, back));
        }

        private System.Collections.IEnumerator ChangePage(Action change, bool back)
        {
            pageContent.interactable = false;
            pageMotion.Play(back ? "BackOut" : "ForwardOut",0,0);
            pageMotion.Update(0);
            while (pageMotion.GetCurrentAnimatorStateInfo(0).normalizedTime < 1)
                yield return null;
            change();
            pageMotion.Play(back ? "BackIn" : "ForwardIn",0,0);
            pageMotion.Update(0);
            pageContent.interactable = true;
            pageTransition = null;
        }
        private SocialProfile me => PlanetApi.MyProfile;
        private SocialProfile peer;
        private string owner;
        private Task loadingRoster;
        private float rosterUpdated = float.NegativeInfinity;
        private bool hasInbox;
        private int refreshVersion;
        private const float ReconcileInterval = 60f;
        private const float RetryInterval = 8f;
        private int inboxRevision;
        private bool inboxDirty, chatDirty;
        [Serializable] private sealed class ChatNotice
        {
            public string kind;
        }

        private void MessageReceived(IMessageReceivedEvent notice)
        {
            if (notice.GetAs<ChatNotice>()?.kind != "chat-updated") return;
            inboxRevision++;
            inboxDirty = true;
            if (view == "chat" && peer?.playerId == notice.UserId) chatDirty = true;
            if (friendsReady) RefreshInboxOnNotice();
        }

        private async Task NotifyRecipient(string recipient)
        {
            try { await Friends.MessageAsync(recipient, new ChatNotice { kind = "chat-updated" }); }
            catch (Exception e) { Debug.LogWarning("Chat notification failed: " + e.GetType().Name); }
        }
        internal void Remember(PlanetData planet)
        {
            if (planet.owner == PlanetApi.Player) model.OwnPlanet = planet;
        }

        private Task loadingInbox, restoringChats;
        private ChatHistoryCache historyCache;
        private HashSet<string> cachedFriends;
        private Task preparingSocial;
        private string preparationPlayer;
        private bool needsSocialReload;

        internal async Task Warm(bool reconcile = false)
        {
            var player = PlanetApi.Player;
            if (player == null) return;
            var attempt = PrepareSocial(player, reconcile);
            try { await attempt; }
            catch (Exception)
            {
                if (this && PlanetApi.Player == player && attempt == preparingSocial)
                    _ = RetryPreparation(player, attempt);
            }
        }

        private Task PrepareSocial(string player, bool reconcile = false)
        {
            if (player != preparationPlayer)
            {
                preparationPlayer = player;
                needsSocialReload = false;
                preparingSocial = null;
            }
            if (preparingSocial == null || preparingSocial.IsCompleted)
                preparingSocial = LoadSocial(player, reconcile || needsSocialReload);
            return preparingSocial;
        }

        private async Task RetryPreparation(string player, Task failedAttempt)
        {
            try
            {
                await Task.Delay(2000, menu.destroyCancellationToken);
                if (!this || PlanetApi.Player != player || preparingSocial != failedAttempt) return;
                if (isActiveAndEnabled && view == "list") SyncView(version);
                else await PrepareSocial(player);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* The next panel opening exposes the existing retry control. */ }
        }

        private async Task LoadSocial(string player, bool reconcile)
        {
            try
            {
                await Roster(reconcile);
                if (!this || player != PlanetApi.Player) return;
                var friends = AvailableFriends().ToHashSet();
                if (cachedFriends == null || !cachedFriends.SetEquals(friends))
                {
                    cachedFriends = friends;
                    restoringChats = RestoreChatCache(friends);
                }
                await restoringChats;
                if (!this || player != PlanetApi.Player) return;
                if (!reconcile && friends.Count > 0 && friends.All(model.Messages.ContainsKey))
                {
                    hasInbox = true;
                    RefreshInboxOnNotice();
                }
                else if (friends.Count > 0) await PrepareInbox();
                else hasInbox = true;
                if (this && player == PlanetApi.Player) needsSocialReload = false;
            }
            catch (Exception error)
            {
                if (this && player == PlanetApi.Player)
                {
                    needsSocialReload = true;
                    if (isActiveAndEnabled && view == "list" && syncingView != version)
                        nextSync = Time.unscaledTime + FinishConnection(false);
                    Debug.LogWarning($"소셜 데이터 준비 실패: {error.GetType().Name}\n{error.StackTrace}", this);
                }
                throw;
            }
        }

        private async Task RestoreChatCache(HashSet<string> friends)
        {
            var cache = historyCache;
            foreach (var id in model.Messages.Keys.Where(id => !friends.Contains(id)).ToArray())
            {
                model.Messages.Remove(id);
                model.Conversations.Remove(id);
            }
            try
            {
                if (cache == null) return;
                await model.ChatOutbox.Restore(cache, owner, friends);
                if (!this || cache != historyCache || friends != cachedFriends || owner != PlanetApi.Player) return;
                var preload = model.CachedRooms;
                model.CachedRooms = null;
                var saved = await (preload != null && friends.SetEquals(model.CachedPeers)
                    ? preload : cache.ReadFriends(friends.ToArray()));
                if (!this || cache != historyCache || friends != cachedFriends || owner != PlanetApi.Player) return;
                foreach (var pair in saved)
                {
                    if (model.Messages.ContainsKey(pair.Key)) continue;
                    model.ChatOutbox.Reconcile(owner, pair.Key, pair.Value.Where(e => e.sender == owner).Select(e => e.id), Array.Empty<LocalPost>());
                    model.Messages[pair.Key] = pair.Value;
                    var last = pair.Value.LastOrDefault();
                    if (last != null && !model.Conversations.ContainsKey(pair.Key))
                        model.Conversations[pair.Key] = new Conversation { peer = pair.Key, seq = last.seq, text = last.text, invitation = last.viewpoint != null };
                }
                if (view == "list" && inbox && lastQuery == null) DrawList(true);
            }
            catch (Exception error)
            {
                if (this) Debug.LogWarning("대화 캐시를 읽지 못했어요. " + error.GetType().Name);
            }
        }

        private void CacheMessages(string id, ChatEntry[] entries)
        {
            if (!model.Messages.TryGetValue(id, out var previous) || previous.Length != entries.Length ||
                previous.LastOrDefault()?.seq != entries.LastOrDefault()?.seq ||
                (previous.Length > 0 && previous[0].sentAt != entries[0].sentAt))
                historyCache?.Store(id, entries);
            model.Messages[id] = entries;
        }

        private Task PrepareInbox()
        {
            if (loadingInbox == null || loadingInbox.IsCompleted)
                loadingInbox = LoadInbox(owner, refreshVersion);
            return loadingInbox;
        }

        private async Task LoadInbox(string player, int generation)
        {
            bool current() => this && player != null && PlanetApi.Player == player &&
                model == PlanetApi.Messenger && refreshVersion == generation;
            while (current())
            {
                int revision = inboxRevision;
                var first = model.InitialInbox;
                model.InitialInbox = null;
                var preview = first != null && Time.realtimeSinceStartup - model.Started < ReconcileInterval
                    && model.CachedPeers.SetEquals(AvailableFriends()) ? await first : null;
                if (!current()) return;
                var conversations = preview?.items ??
                    JsonUtility.FromJson<InboxPage>(await PlanetApi.Send("social/inbox", "GET")).items;
                if (!current()) return;
                model.Conversations = conversations.ToDictionary(item => item.peer);
                var friends = AvailableFriends().ToHashSet();
                var changed = conversations.Where(item => friends.Contains(item.peer) &&
                    (!model.Messages.TryGetValue(item.peer, out var cached) || cached.LastOrDefault()?.seq != item.seq))
                    .OrderByDescending(item => item.seq).ToArray();
                for (int i = 0; i < changed.Length && current(); i += 4)
                    await Task.WhenAll(changed.Skip(i).Take(4).Select(async item =>
                    {
                        var accepted = model.ChatOutbox.Accepted(player, item.peer);
                        var page = await ReadChatPage(item.peer, long.MaxValue, item.seq);
                        if (!current()) return;
                        if (model.Messages.TryGetValue(item.peer, out var newer) &&
                            (newer.LastOrDefault()?.seq ?? 0) > (page.LastOrDefault()?.seq ?? 0)) return;
                        model.ChatOutbox.Reconcile(player, item.peer, page.Where(entry => entry.sender == player).Select(entry => entry.id), accepted);
                        if (AvailableFriends().Contains(item.peer)) CacheMessages(item.peer, page);
                    }));
                if (!current()) return;
                foreach (var id in friends)
                    if (!model.Conversations.ContainsKey(id)) CacheMessages(id, Array.Empty<ChatEntry>());
                hasInbox = true;
                inboxUpdated = Time.unscaledTime;
                inboxDirty = revision != inboxRevision;
                if (!inboxDirty) return;
            }
        }

        private async Task<ChatEntry[]> ReadChatPage(string id, long beforeSequence, long? expected = null)
        {
            var path = "social/chat/" + Uri.EscapeDataString(id) + "?before=" + beforeSequence;
            model.Messages.TryGetValue(id, out var cached);
            long after = cached?.LastOrDefault()?.seq ?? 0;
            if (beforeSequence != long.MaxValue || (expected.HasValue && expected.Value < after)) after = 0;
            var response = await PlanetApi.Send(after > 0 ? path + "&after=" + after : path, "GET");
            var items = JsonUtility.FromJson<ChatPage>(response).items;
            // Older servers ignore after and return the complete latest page.
            return after == 0 ? items : PlanetSocialModel.MergePage(cached, items);
        }

        private async void RefreshInboxOnNotice()
        {
            try
            {
                await PrepareInbox();
                if (!this || owner != PlanetApi.Player) return;
                if (view == "list" && inbox && lastQuery == null) DrawList(true);
                if (view == "chat" && before == 0 && model.Messages.TryGetValue(peer.playerId, out var page))
                    DrawMessages(page, false);
            }
            catch (Exception) { if (this) inboxDirty = true; }
        }

        private Task Roster(bool reconcile = false)
        {
            if (PlanetApi.Player == null) throw new InvalidOperationException(MoteLocalization.Get("SignInFirst"));
            if (owner != PlanetApi.Player || model != PlanetApi.Messenger)
            {
                StopListening();
                owner = PlanetApi.Player;
                session = PlanetApi.Messenger ?? new PlanetSocialModel();
                localBlocks.Clear();
                requestChanges.Clear();
                entryRequestsChecked = false;
                friendsReady = hasInbox = false;
                loadingRoster = loadingInbox = restoringChats = null;
                cachedFriends = null;
                historyCache = model.History ??= PlanetApi.CreateHistoryCache(owner);
                refreshVersion++;
            }
            if (loadingRoster != null && !loadingRoster.IsCompleted) return loadingRoster;
            return loadingRoster = LoadRoster(owner, refreshVersion, reconcile);
        }

        internal async Task<string> ResolveHandle(string playerId)
        {
            if (model.Profiles.TryGetValue(playerId, out var cached)) return cached.handle;
            var profiles = await PlanetApi.LookupProfiles(new[] { playerId });
            return profiles.FirstOrDefault(p => p.playerId == playerId)?.handle;
        }

        private async Task LoadRoster(string player, int revision, bool reconcile)
        {
            int blocksAtRead = blockRevision;
            var initial = model.InitialBlocks;
            model.InitialBlocks = null;
            var blocked = initial == null ? null : await initial;
            bool current() => this && PlanetApi.Player == player && revision == refreshVersion && model == PlanetApi.Messenger;
            if (!current()) return;
            bool reuse = blocked != null && Time.realtimeSinceStartup - model.Started < ReconcileInterval;
            if (!reuse)
            {
                await Friends.InitializeAsync();
                if (!current()) return;
                blocked = await PlanetApi.ReadBlocks();
            }
            if (!current()) return;
            if (blocksAtRead == blockRevision) localBlocks = new HashSet<string>(blocked);
            Listen();
            var confirmed = requestChanges.Where(pair => pair.Value.confirmed).ToArray();
            // InitializeAsync loads the roster and subscribes to relationship changes.
            if ((reconcile && friendsReady) || confirmed.Length > 0)
                await Friends.ForceRelationshipsRefreshAsync();
            if (!current()) return;
            foreach (var pair in confirmed)
                if (requestChanges.TryGetValue(pair.Key, out var change) && change == pair.Value)
                    requestChanges.Remove(pair.Key);
            if (confirmed.Length > 0) DrawRequestChanges();
            if (!entryRequestsChecked)
            {
                entryRequestsChecked = true;
                int pendingCount = Friends.IncomingFriendRequests.Count(request => model.NotifiedRequests.Add(request.Id));
                if (pendingCount > 0) ShowToast(MoteLocalization.Get("IncomingCount", pendingCount));
            }
            var ids = Friends.Friends.Concat(Friends.IncomingFriendRequests).Concat(Friends.OutgoingFriendRequests)
                .Select(r => r.Member.Id).Concat(localBlocks).Distinct().ToArray();
            var next = new Dictionary<string,SocialProfile>();
            if (reuse)
            {
                foreach (var id in ids)
                    if (model.Profiles.TryGetValue(id, out var cached)) next[id] = cached;
                ids = ids.Where(id => !next.ContainsKey(id)).ToArray();
            }
            for (int i = 0; i < ids.Length; i += 200)
            {
                var profiles = await PlanetApi.LookupProfiles(ids.Skip(i).Take(200).ToArray());
                if (!current()) return;
                foreach (var profile in profiles)
                    next[profile.playerId] = profile;
            }
            foreach (var change in requestChanges.Values)
                next[change.profile.playerId] = change.profile;
            model.Profiles = next;
            if (reuse && model.ProfileRefresh != null && ids.Length == 0)
                _ = UpdateHandles(model.ProfileRefresh, next);
            else historyCache?.StoreProfiles(next.Values.ToArray());
            model.ProfileRefresh = null;
            friendsReady = true;
            rosterUpdated = Time.unscaledTime;
            Listen();
        }
        private async Task UpdateHandles(Task<SocialProfile[]> refresh, Dictionary<string, SocialProfile> current)
        {
            var profiles = await refresh;
            if (!this || profiles == null || PlanetApi.Messenger != model || current != model.Profiles) return;
            foreach (var profile in profiles)
                if (current.ContainsKey(profile.playerId)) current[profile.playerId] = profile;
            historyCache?.StoreProfiles(current.Values.ToArray());
            if (view == "list" && lastQuery == null) DrawList(inbox);
        }
        private int version;
        private bool inbox, pending, friendsReady, listChanged;
        private bool listening, entryRequestsChecked;

        private void RequestAdded(IRelationshipAddedEvent notice)
        {
            listChanged = true;
            if (friendsReady) RefreshRelationshipsOnNotice();
            var relationship = notice.Relationship;
            if (owner != PlanetApi.Player || owner == null || relationship.Type != RelationshipType.FriendRequest ||
                relationship.Member.Role != MemberRole.Source || localBlocks.Contains(relationship.Member.Id) || !model.NotifiedRequests.Add(relationship.Id)) return;
            ShowToast(model.Profiles.TryGetValue(relationship.Member.Id, out var profile)
                ? MoteLocalization.Get("RequestFrom", profile.handle) : MoteLocalization.Get("NewRequest"));
        }

        internal void ShowToast(string message) => presentation.ShowToast(message);

        private void RelationshipRemoved(IRelationshipDeletedEvent notice)
        {
            listChanged = true;
            model.NotifiedRequests.Remove(notice.Relationship.Id);
            if (friendsReady) RefreshRelationshipsOnNotice();
        }
        private async void RefreshRelationshipsOnNotice()
        {
            await Task.Yield();
            if (!this || owner == null || owner != PlanetApi.Player) return;
            if (view == "chat" && !AvailableFriends().Contains(peer.playerId)) Open(true);
            await Warm();
            if (this && view == "list" && lastQuery == null && owner == PlanetApi.Player) DrawList(inbox);
        }
        private void Listen()
        {
            if(listening)return;
            model.Subscribe(Friends);
            model.Received += MessageReceived;
            Application.focusChanged += FocusChanged;
            Friends.RelationshipAdded+=RequestAdded;
            Friends.RelationshipDeleted+=RelationshipRemoved;
            listening=true;
            menu.destroyCancellationToken.Register(StopListening);
        }
        private string view;
        private float refreshAt;
        private long before, newest=-1;
        private int chatRead;
        private IFriendsService Friends => FriendsService.Instance;
        private HashSet<string> localBlocks = new();
        private int blockRevision;
        private IEnumerable<string> AvailableFriends() =>
            Friends.Friends.Select(relation => relation.Member.Id)
                .Except(Friends.Blocks.Select(relation => relation.Member.Id)).Except(localBlocks);

        private void Awake()
        {
            retryConnection.onClick.AddListener(RetryConnection);
            primary.onClick.AddListener(Submit);
            sendMessage.onClick.AddListener(Submit);
            input.onSubmit.AddListener(_ =>
            {
                if (view != "chat" || !input.isFocused) return;
                var events = UnityEngine.EventSystems.EventSystem.current;
                var module = events?.currentInputModule;
                // TMP commits the active IME composition on deselect.
                if (!TouchScreenKeyboard.isSupported && module != null && events.currentSelectedGameObject == input.gameObject &&
                    !string.IsNullOrEmpty(module.input.compositionString))
                    events.SetSelectedGameObject(null);
                Submit();
                if (!TouchScreenKeyboard.isSupported) input.ActivateInputField();
            });
            input.onValueChanged.AddListener(_ => {
                if (view == "chat") sendMessage.interactable = !string.IsNullOrWhiteSpace(input.text);
            });
            back.onClick.AddListener(() => Navigate(GoBack, true));
            myProfile.onClick.AddListener(() => Navigate(ShowProfile));
            blockedPlayers.onClick.AddListener(() => Navigate(ShowBlocks));
            presentation.BindPersonOptions(RemoveCurrentFriend, () => ConfirmBlock(peer, true),
                () => ConfirmReport(peer.playerId, "player", 0));
            editProfile.onClick.AddListener(EditHandle);
            copyHandle.onClick.AddListener(() => {
                GUIUtility.systemCopyBuffer = "@" + me.handle;
                SetStatus(MoteLocalization.Get("CopiedHandle"));
            });
        }

        private void GoBack()
        {
            if (view == "blocks") ShowProfile();
            else if (view == "personOptions") Person(peer);
            else if ((view == "person" || view == "profile" || view == "chat") && model.SearchResults != null) ShowSearchResults();
            else Open(inbox);
        }

        private void OnDisable()
        {
            version++;pending=false;
            pageTransition=null;
            pageContent.interactable=true;
            view=null;
        }

        private void StopListening()
        {
            if(!listening)return;
            model.Received -= MessageReceived;
            Application.focusChanged -= FocusChanged;
            Friends.RelationshipAdded-=RequestAdded;
            Friends.RelationshipDeleted-=RelationshipRemoved;
            listening=false;
        }
        private int syncingView = -1;
        private float nextSync;
        [SerializeField] private GameObject connectionNotice;
        [SerializeField] private Button retryConnection;
        private int connectionFailures;

        private void RetryConnection()
        {
            if (!retryConnection.interactable || PlanetApi.Player == null) return;
            if (view == "chat") RefreshChat(version);
            else SyncView(version);
        }

        private float FinishConnection(bool success)
        {
            connectionFailures = success ? 0 : Mathf.Min(connectionFailures + 1, 4);
            connectionNotice.SetActive(!success);
            retryConnection.interactable = !success;
            presentation.SetStatusVisible(success);
            return success ? ReconcileInterval : Mathf.Min(16f, 2f * (1 << (connectionFailures - 1)));
        }
        private bool suspended;

        private void OnApplicationPause(bool paused)
        {
            suspended = paused;
            if (!paused) ResumeSync();
        }

        private void FocusChanged(bool focused)
        {
            if (!focused || !this || owner == null || owner != PlanetApi.Player || PlanetApi.Messenger != model) return;
            ResumeSync();
            if (!isActiveAndEnabled || view == null)
            {
                _ = Warm(reconcile: true);
            }
        }

        private void ResumeSync()
        {
            rosterUpdated = inboxUpdated = float.NegativeInfinity;
            nextSync = refreshAt = 0;
        }

        private void Update()
        {
            if (suspended || pending || PlanetApi.Player == null) return;
            float now = Time.unscaledTime;
            if (view == "chat" && before == 0 && ((chatDirty && connectionFailures == 0) || now >= refreshAt))
                RefreshChat(version);
            bool socialView = view == "list" || view == "profile" || view == "person" || view == "personOptions" || view == "blocks" ||
                view == "search" && requestChanges.Values.Any(change => change.confirmed);
            if (socialView && syncingView != version && (now >= nextSync || connectionFailures == 0 && (listChanged || view == "list" && inbox && inboxDirty)))
                SyncView(version);
        }

        private void Screen(string page,string heading,string hint)
        {
            version++;
            pending=false;
            visibleRows.Clear();
            nextSync=0;
            connectionFailures=0;
            connectionNotice.SetActive(false);
            view=page;
            presentation.LayoutPage(page == "chat", page == "profile", page == "personOptions");
            bool list = page=="list";
            myProfile.gameObject.SetActive(list && !inbox && PlanetApi.Player!=null);
            entryHandle.text=me==null ? string.Empty : "@"+me.handle;
            profileCard.SetActive(page=="profile");
            title.richText=list;
            title.text=heading;
            SetStatus("");
            presentation.ClearRows();
            input.gameObject.SetActive(hint!=null);
            input.SetTextWithoutNotify("");
            input.lineType = page == "chat" && TouchScreenKeyboard.isSupported
                ? TMP_InputField.LineType.MultiLineNewline : TMP_InputField.LineType.SingleLine;
            input.characterLimit = page == "chat" ? Mote.UI.ChatComposerInput.MaxLength + (TouchScreenKeyboard.isSupported ? 1 : 0) : 25;
            ((TMP_Text)input.placeholder).text=hint??"";
            Mote.UI.MobileButton.SetWorking(primary, false);
            primary.interactable = true;
            primary.gameObject.SetActive(hint!=null && page != "chat");
            sendMessage.gameObject.SetActive(page == "chat");
            sendMessage.interactable = false;
            back.gameObject.SetActive(page!="list");
        }

        private void SetStatus(string text) => presentation.SetStatus(text, connectionFailures == 0);

        private async void Run(Func<int,Task> work)
        {
            if(pending) return;
            int token=version;
            pending=true;
            try { await work(token); }
            catch(Exception e)
            {
                if(Current(token)) { SetStatus(e is InvalidOperationException?e.Message:MoteLocalization.Get("ConnectRetry")); }
            }
            finally
            {
                if(Current(token)) {pending=false;}
            }
        }
        private bool Current(int token) => this && isActiveAndEnabled && token==version;

        private float[] invitationDraft;

        public void Open(bool chats) => Open(chats, null);

        internal void Open(bool chats, float[] viewpoint)
        {
            invitationDraft = viewpoint;
            lastQuery=null; model.SearchResults=null; inbox=chats;
            Screen("list",chats?MoteLocalization.Get("Chat"):MoteLocalization.Get("Friends"),chats?null:MoteLocalization.Get("AtHandle"));
            if(owner == PlanetApi.Player && friendsReady)
            {
                Listen();
                DrawList(chats);
            }
            SyncView(version);
        }

        private float inboxUpdated;
        private readonly List<(string id,string label)> visibleRows = new();
        private int pollingVersion = -1;
        private async void SyncView(int token)
        {
            if (syncingView == token || PlanetApi.Player == null) return;
            syncingView = token;
            retryConnection.interactable = false;
            bool succeeded = false;
            bool changed = listChanged;
            listChanged = false;
            try
            {
                bool reconcile = connectionFailures > 0 || Time.unscaledTime - rosterUpdated >= ReconcileInterval;
                if (preparingSocial is { IsCompleted: false } && preparationPlayer == PlanetApi.Player)
                    await preparingSocial;
                else if (needsSocialReload && preparationPlayer == PlanetApi.Player)
                    await PrepareSocial(preparationPlayer);
                else if (changed || reconcile || !friendsReady || owner != PlanetApi.Player)
                    await Roster(reconcile);
                if (!Current(token)) return;
                Listen();
                succeeded = true;
                if (view == "profile")
                {
                    if (model.OwnPlanet?.owner == PlanetApi.Player) DrawProfile();
                    return;
                }
                if (view == "person")
                {
                    if (Relationship(peer) != shownRelationship) Person(peer);
                    return;
                }
                if (view == "personOptions")
                {
                    if (localBlocks.Contains(peer.playerId)) Person(peer);
                    else DrawPersonOptions();
                    return;
                }
                if (view == "blocks")
                {
                    DrawBlocks();
                    return;
                }
                if (lastQuery != null) return;
                DrawList(inbox);
                if (!inbox || hasInbox && !inboxDirty && Time.unscaledTime - inboxUpdated < ReconcileInterval) return;
                await PrepareInbox();
                if (Current(token) && lastQuery == null) DrawList(true);
            }
            catch (Exception)
            {
                succeeded = false;
                if (Current(token)) listChanged |= changed;
            }
            finally
            {
                if (syncingView == token) syncingView = -1;
                if (Current(token)) nextSync = Time.unscaledTime + FinishConnection(succeeded);
            }
        }

        private void DrawList(bool chats)
        {
                var rows = new List<(string id,string label)>();
                var incoming=DisplayMembers(Friends.IncomingFriendRequests.Select(x=>x.Member.Id), Relation.Incoming).ToArray();
                var outgoing=DisplayMembers(Friends.OutgoingFriendRequests.Select(x=>x.Member.Id), Relation.Outgoing).ToArray();
                var friends=(chats ? AvailableFriends() : DisplayMembers(AvailableFriends(), Relation.Friend)).ToArray();
                var ids=(chats?friends:incoming.Concat(friends).Concat(outgoing)).Distinct().ToArray();
                if(chats) ids=ids.OrderByDescending(id=>model.Conversations.TryGetValue(id,out var item)?item.seq:0).ToArray();
                foreach(var id in ids)
                {
                    if(!model.Profiles.TryGetValue(id,out var p))continue;
                    string badge=incoming.Contains(id)?"    " + MoteLocalization.Get("IncomingRequests"):outgoing.Contains(id)?"    " + MoteLocalization.Get("OutgoingRequests"):"";
                    if(chats && model.Conversations.TryGetValue(id,out var item))
                    {
                        var preview = item.invitation ? MoteLocalization.Get("ConstellationInvite") : item.text.Replace('\n',' ');
                        badge="\n"+preview;
                    }
                    rows.Add((id,"@"+p.handle+badge));
                }
                if (!visibleRows.SequenceEqual(rows))
                {
                    presentation.ClearRows();
                    visibleRows.Clear();
                    visibleRows.AddRange(rows);
                    foreach (var row in rows)
                    {
                        var profile = model.Profiles[row.id];
                        if (invitationDraft != null)
                        {
                            var draft = invitationDraft;
                            presentation.CreateFriendCard().Show(profile.handle, "", false,
                                () => ConfirmInvitation(profile, draft));
                        }
                        else if (chats)
                        {
                            model.Conversations.TryGetValue(row.id, out var conversation);
                            var card = presentation.CreateFriendCard();
                            string preview = conversation?.invitation == true ? MoteLocalization.Get("ConstellationInvite") :
                                conversation?.text?.Replace('\n', ' ').Replace('\r', ' ');
                            card.ShowConversation(profile.handle, preview,
                                () => Navigate(() => Chat(profile)));
                        }
                        else ShowFriendRow(profile);
                    }
                }
                string count = chats ? MoteLocalization.Get("ChatCount", rows.Count) : MoteLocalization.Get("FriendCount", friends.Length);
                title.text=$"{MoteLocalization.Get(chats ? "Chat" : "Friends")}  <size={presentation.StatusFontSize:0}><voffset=4.6>{count}</voffset></size>";
                if (invitationDraft != null)
                {
                    title.text = MoteLocalization.Get("InviteFriends");
                    SetStatus(friends.Length == 0 ? MoteLocalization.Get("AddToInvite") : "");
                    return;
                }
                SetStatus(chats && friends.Length == 0 ? MoteLocalization.Get("AddToChat") : string.Empty);
        }

        private void ShowProfile()
        {
            Screen("profile",MoteLocalization.Get("MyProfile"),null);
            var identity = me;
            profileHandle.text=identity==null?"":"@"+identity.handle;
            copyHandle.interactable=editProfile.interactable=identity!=null;
            bool hasPlanet=model.OwnPlanet!=null && model.OwnPlanet.owner==PlanetApi.Player;
            profileSky.text=profileStats.text="";
            skyPreview.enabled=false;
            if(hasPlanet) DrawProfile();
            FillProfile(version);
        }

        private async void FillProfile(int token)
        {
            try
            {
                var player=PlanetApi.Player;
                if(me==null)
                {
                    var identity=JsonUtility.FromJson<SocialProfile>(await PlanetApi.Send("social/me","GET"));
                    if(!Current(token) || identity.playerId!=PlanetApi.Player)return;
                    PlanetApi.Identity=identity;
                    profileHandle.text="@"+identity.handle;
                    copyHandle.interactable=editProfile.interactable=true;
                }
                if(model.OwnPlanet==null || model.OwnPlanet.owner!=player)
                {
                    var planet=await PlanetApi.Read(player);
                    if(!Current(token) || player!=PlanetApi.Player)return;
                    Remember(planet);
                }
                DrawProfile();
                if(!friendsReady) await Roster();
                if(Current(token))DrawProfile();
            }
            catch(Exception) { if(Current(token))SetStatus(MoteLocalization.Get("ProfileFailed")); }
        }

        private void DrawProfile()
        {
            var sky=catalog.Sky(model.OwnPlanet.sky);
            profileSky.text=sky.Name;
            skyPreview.sprite=sky.preview;
            skyPreview.enabled=sky.preview!=null;
            profileStats.text=(friendsReady ? MoteLocalization.Get("ProfileFriends", DisplayMembers(AvailableFriends(), Relation.Friend).Count()) + "      " : string.Empty)
                + MoteLocalization.Get("ProfileDecorations", model.OwnPlanet.items.Length);
        }

        private void EditHandle()
        {
            var identity=me;
            if(identity==null)return;
            Mote.UI.SystemUI.EditHandle(identity.handle, async value =>
            {
                if(PlanetApi.Player!=identity.playerId)throw new InvalidOperationException(MoteLocalization.Get("SignInAgain"));
                await PlanetApi.Send("social/me","PUT",JsonUtility.ToJson(new HandleChange{value=value}));
                if(me?.playerId!=identity.playerId)return;
                me.handle=value;
                if(this) { profileHandle.text="@"+value; entryHandle.text="@"+value; }
            });
        }

        public void ResumeChatDraft()
        {
            if (view == "chat" && !TouchScreenKeyboard.isSupported && input.text.Length > 0 && !input.isFocused)
                input.ActivateInputField();
        }

        private void Submit()
        {
            if(pending && view != "chat")return;

            string text=input.text.Trim();
            if(text.Length==0)return;
            if(view=="chat")
            {
                var sender=PlanetApi.Player;
                if(sender==null)return;
                var post=model.ChatOutbox.Add(sender,peer.playerId,text);
                input.SetTextWithoutNotify("");
                sendMessage.interactable = false;
                before=0;
                SendLocalChat(post);
            }
            else Search(text);
        }

        private void ConfirmInvitation(SocialProfile recipient, float[] draft)
        {
            Mote.UI.SystemUI.Confirm(MoteLocalization.Get("ConstellationInvite"), MoteLocalization.Get("SendInviteTo", recipient.handle), MoteLocalization.Get("Send"), () =>
            {
                if (view != "list" || invitationDraft != draft || !AvailableFriends().Contains(recipient.playerId)) return;
                invitationDraft = null;
                Chat(recipient);
                SendLocalChat(model.ChatOutbox.Add(PlanetApi.Player, recipient.playerId, "별자리 초대장", viewpoint: draft));
            });
        }

        private async void SendLocalChat(LocalPost post)
        {
            var sending=model.ChatOutbox.Send(post,p=>
            {
                if(!this || p.sender!=PlanetApi.Player || model!=PlanetApi.Messenger || !AvailableFriends().Contains(p.target))
                    throw new InvalidOperationException();
                string route = "social/chat/" + Uri.EscapeDataString(p.target);
                if (p.viewpoint != null) route += "/invitation";
                return PlanetApi.Send(route, "POST",
                    JsonUtility.ToJson(new ChatPost{id=p.id,text=p.text,viewpoint=p.viewpoint}));
            });
            DrawLatest(true);
            await sending;
            if(!this || post.sender!=PlanetApi.Player)return;
            if(!post.failed)
            {
                _=NotifyRecipient(post.target);
                hasInbox=false;
                inboxRevision++;
                inboxDirty=true;
                RefreshInboxOnNotice();
            }
            if(!isActiveAndEnabled || view!="chat" || peer.playerId!=post.target || before!=0)return;
            if(post.failed)DrawLatest(true);
            else chatDirty=true;
        }

        private void DrawLatest(bool bottom)
        {
            model.Messages.TryGetValue(peer.playerId,out var cached);
            DrawMessages(cached ?? Array.Empty<ChatEntry>(),bottom,true);
        }

        private void Search(string text)
        {
            Run(async token => {
                Mote.UI.MobileButton.SetWorking(primary, true);
                primary.interactable = false;
                SocialProfile[] results;
                try
                {
                    if (!friendsReady) await Roster();
                    if (!Current(token)) return;
                    results = await PlanetApi.Search(text);
                }
                finally
                {
                    if (Current(token))
                    {
                        Mote.UI.MobileButton.SetWorking(primary, false);
                        primary.interactable = true;
                    }
                }
                if (!Current(token)) return;
                lastQuery = text;
                model.SearchResults = results;
                ShowSearchResults();
            });
        }

        private void ShowSearchResults()
        {
            Screen("search",MoteLocalization.Get("SearchFriends"),MoteLocalization.Get("AtHandle"));
            input.SetTextWithoutNotify(lastQuery);
            SetStatus(model.SearchResults.Length == 0 ? MoteLocalization.Get("NoMatchingHandle") : MoteLocalization.Get("SearchResults", model.SearchResults.Length));
            foreach (var profile in model.SearchResults)
                ShowFriendRow(profile);
        }

        private void ShowFriendRow(SocialProfile profile)
        {
            var relation = Relationship(profile);
            if (relation == Relation.Friend) ShowConnectedFriend(profile);
            else ShowFriendCard(profile, relation, () => Navigate(() => Person(profile)));
        }

        private void ShowConnectedFriend(SocialProfile profile)
        {
            presentation.CreateFriendCard().ShowFriend(profile.handle,
                () => Navigate(() => Chat(profile)),
                source => menu.VisitPlayer(profile.playerId, profile.handle, source),
                () => Navigate(() => Person(profile)));
        }

        private PlanetFriendCard ShowFriendCard(SocialProfile profile, Relation relation, Action inspect)
        {
            var card = presentation.CreateFriendCard();
            string state = profile.playerId == PlanetApi.Player ? MoteLocalization.Get("Me") : relation switch {
                Relation.Incoming => MoteLocalization.Get("IncomingRequests"), Relation.Outgoing => MoteLocalization.Get("OutgoingRequests"),
                _ => ""
            };
            card.Show(profile.handle, state, relation == Relation.Incoming || relation == Relation.Outgoing, inspect);
            return card;
        }

        private enum Relation { None, Incoming, Outgoing, Friend }
        private Relation shownRelationship;
        private sealed class RequestChange
        {
            internal SocialProfile profile;
            internal Relation target;
            internal bool confirmed;
        }
        private readonly Dictionary<string, RequestChange> requestChanges = new();

        private IEnumerable<string> DisplayMembers(IEnumerable<string> members, Relation relation) =>
            members.Where(id => !requestChanges.ContainsKey(id))
                .Concat(requestChanges.Values.Where(change => change.target == relation).Select(change => change.profile.playerId))
                .Except(localBlocks);

        private Relation Relationship(SocialProfile person)
        {
            if (requestChanges.TryGetValue(person.playerId, out var change)) return change.target;
            if(AvailableFriends().Contains(person.playerId))return Relation.Friend;
            if(Friends.IncomingFriendRequests.Any(r=>r.Member.Id==person.playerId))return Relation.Incoming;
            if(Friends.OutgoingFriendRequests.Any(r=>r.Member.Id==person.playerId))return Relation.Outgoing;
            return Relation.None;
        }

        private void Person(SocialProfile p)
        {
            if(p.playerId==PlanetApi.Player){ShowProfile();return;}
            peer=p;
            shownRelationship=Relationship(p);
            DrawPerson(p);
        }

        private void DrawPerson(SocialProfile p)
        {
            Screen("person",MoteLocalization.Get("FriendProfile"),null);
            if (localBlocks.Contains(p.playerId))
            {
                presentation.ShowBlockedPlayer(presentation.CreateBlockedList(), p.handle, false, () => ConfirmBlock(p, false));
                return;
            }
            var card = ShowFriendCard(p, shownRelationship, null);
            Action visitPlanet = () => menu.VisitPlayer(p.playerId, p.handle, card.VisitButton);
            if (shownRelationship == Relation.Friend)
            {
                card.SetActions(MoteLocalization.Get("Chat"), () => Navigate(() => Chat(p)), "", null, visitPlanet);
            }
            else if (shownRelationship == Relation.Outgoing)
                card.SetActions("", null, MoteLocalization.Get("CancelRequest"), () => ChangeRequest(p, Relation.None, () => Friends.DeleteOutgoingFriendRequestAsync(p.playerId)), visitPlanet);
            else
            {
                bool incoming = shownRelationship == Relation.Incoming;
                card.SetActions(incoming ? MoteLocalization.Get("Accept") : MoteLocalization.Get("FriendRequest"), () =>
                    ChangeRequest(p, incoming ? Relation.Friend : Relation.Outgoing,
                        () => PlanetApi.Send("social/request/" + Uri.EscapeDataString(p.playerId), "POST")),
                    MoteLocalization.Get("Decline"), incoming ? () => ChangeRequest(p, Relation.None, () => Friends.DeleteIncomingFriendRequestAsync(p.playerId)) : (Action)null, visitPlanet);
            }
            card.SetRelationshipActionsEnabled(!requestChanges.ContainsKey(p.playerId));
            card.ShowProfileOptions(() => Navigate(ShowPersonOptions));
        }

        private void ShowPersonOptions()
        {
            Screen("personOptions", MoteLocalization.Get("PersonOptions"), null);
            DrawPersonOptions();
        }

        private void DrawPersonOptions() =>
            presentation.SetPersonOptions(peer.handle, Relationship(peer) == Relation.Friend &&
                !requestChanges.ContainsKey(peer.playerId));

        private void RemoveCurrentFriend()
        {
            var profile = peer;
            string action = MoteLocalization.Get("RemoveFriend");
            Mote.UI.SystemUI.Confirm(action, MoteLocalization.Get("RemoveFriendQuestion", profile.handle), action,
                () => ChangeRequest(profile, Relation.None, () => Friends.DeleteFriendAsync(profile.playerId)));
        }

        private void ShowBlocks()
        {
            Screen("blocks", MoteLocalization.Get("BlockedPlayers"), null);
            presentation.ScrollPosition = 1;
            if (friendsReady && owner != null && owner == PlanetApi.Player) DrawBlocks();
            SyncView(version);
        }

        private void DrawBlocks()
        {
            var rows = localBlocks.Select(id => (id, label: model.Profiles.TryGetValue(id, out var profile) ? profile.handle : id))
                .OrderBy(row => row.label, StringComparer.CurrentCulture).ThenBy(row => row.id, StringComparer.Ordinal).ToArray();
            presentation.SetBlockedEmpty(rows.Length == 0);
            if (visibleRows.SequenceEqual(rows)) return;
            presentation.ClearRows();
            visibleRows.Clear();
            visibleRows.AddRange(rows);
            if (rows.Length == 0) return;
            var list = presentation.CreateBlockedList();
            for (int i = 0; i < rows.Length; i++)
            {
                var row = rows[i];
                var profile = new SocialProfile { playerId = row.id, handle = row.label };
                presentation.ShowBlockedPlayer(list, row.label, i < rows.Length - 1, () => ConfirmBlock(profile, false));
            }
        }

        private void ConfirmBlock(SocialProfile profile, bool block)
        {
            string label = MoteLocalization.Get(block ? "BlockPlayer" : "UnblockPlayer");
            string prompt = MoteLocalization.Get(block ? "BlockQuestion" : "UnblockQuestion", profile.handle);
            Mote.UI.SystemUI.Confirm(label, prompt, label, () => Run(async token =>
            {
                string player = PlanetApi.Player;
                await PlanetApi.Send("social/blocks/" + Uri.EscapeDataString(profile.playerId), block ? "PUT" : "DELETE");
                if (!this || player != PlanetApi.Player || owner != player) return;
                blockRevision++;
                if (block)
                {
                    localBlocks.Add(profile.playerId);
                    model.Messages.Remove(profile.playerId);
                    model.Conversations.Remove(profile.playerId);
                }
                else localBlocks.Remove(profile.playerId);
                listChanged = true;
                if (!Current(token)) return;
                if (view == "blocks")
                {
                    SetStatus("");
                    DrawBlocks();
                }
                else Person(profile);
            }));
        }

        private void ConfirmReport(string subject, string kind, long reference)
        {
            string label = MoteLocalization.Get(kind == "player" ? "ReportPlayer" : "ReportContent");
            Mote.UI.SystemUI.Report(label, reason => PlanetApi.Report(subject, kind, reference, reason));
        }

        private void ReportMessages(ChatEntry[] messages)
        {
            Screen("reports", MoteLocalization.Get("ReportContent"), null);
            foreach (var message in messages.Where(entry => entry.sender != PlanetApi.Player))
                presentation.Row(message.viewpoint is { Length: 5 } ? MoteLocalization.Get("ConstellationInvite") : message.text,
                    () => ConfirmReport(message.sender, "message", message.seq));
        }

        private void DrawRequestChanges()
        {
            if (!isActiveAndEnabled) return;
            if (view == "person") Person(peer);
            else if (view == "personOptions") DrawPersonOptions();
            else if (view == "list" && friendsReady) DrawList(inbox);
            else if (view == "search")
            {
                string draft = input.text;
                ShowSearchResults();
                input.SetTextWithoutNotify(draft);
            }
            else if (view == "profile" && model.OwnPlanet != null && model.OwnPlanet.owner == owner) DrawProfile();
        }

        private async void ChangeRequest(SocialProfile profile, Relation target, Func<Task> write)
        {
            string id = profile.playerId;
            string player = PlanetApi.Player;
            if (player == null || owner != player || requestChanges.ContainsKey(id)) return;
            var change = new RequestChange { profile = profile, target = target };
            requestChanges.Add(id, change);
            model.Profiles[id] = profile;
            DrawRequestChanges();
            bool current() => this && player == PlanetApi.Player && requestChanges.TryGetValue(id, out var active) && active == change;
            try { await write(); }
            catch (Exception)
            {
                if (!current()) return;
                requestChanges.Remove(id);
                DrawRequestChanges();
                ShowToast(MoteLocalization.Get("FriendRequestFailed"));
                rosterUpdated = float.NegativeInfinity;
                listChanged = true;
                return;
            }
            if (!current()) return;
            change.confirmed = true;
            listChanged = true;
            try
            {
                // A roster read already in flight may have started before this write.
                if (loadingRoster is { IsCompleted: false }) await loadingRoster;
                if (current()) await Roster(true);
            }
            catch (Exception)
            {
                if (!current()) return;
                rosterUpdated = float.NegativeInfinity;
                nextSync = Time.unscaledTime + RetryInterval;
            }
        }

        internal async void OpenNotification(string sender, long sequence)
        {
            int token = version;
            var account = PlanetApi.Messenger;
            try
            {
                if (!friendsReady || loadingRoster is { IsCompleted: false }) await Roster();
                if (!Current(token) || account != model || account != PlanetApi.Messenger ||
                    !AvailableFriends().Contains(sender) || !model.Profiles.TryGetValue(sender, out var profile)) return;
                peer = profile;
                before = 0;
                newest = -1;
                Screen("chat", "@" + profile.handle, MoteLocalization.Get("Message"));
                token = version;
                if (model.Messages.ContainsKey(sender)) DrawLatest(true);
                pollingVersion = token;
                chatDirty = false;
                await Messages(token, true);
                if (!Current(token) || account != PlanetApi.Messenger || !AvailableFriends().Contains(sender)) return;
                if (sequence > 0 && model.Messages.TryGetValue(sender, out var entries))
                {
                    if (entries.Length == 50 && entries[0].seq > sequence)
                    {
                        var older = await ReadChatPage(sender, sequence + 1);
                        if (!Current(token) || account != PlanetApi.Messenger || !AvailableFriends().Contains(sender)) return;
                        if (older.Any(e => e.seq == sequence && e.sender == sender))
                        {
                            before = sequence + 1;
                            DrawMessages(older, true, true);
                        }
                    }
                    await Awaitable.NextFrameAsync(destroyCancellationToken);
                    if (!Current(token)) return;
                    presentation.FocusMessage(sequence);
                }
                refreshAt = Time.unscaledTime + FinishConnection(true);
            }
            catch (PlanetApi.RequestError error) when (error.Status is 403 or 410)
            {
                if (!Current(token)) return;
                model.Messages.Remove(sender);
                model.Conversations.Remove(sender);
                Open(true);
            }
            catch (Exception)
            {
                if (Current(token)) refreshAt = Time.unscaledTime + FinishConnection(false);
            }
            finally { if (pollingVersion == token) pollingVersion = -1; }
        }

        private void Chat(SocialProfile p)
        {
            peer=p;before=0;newest=-1;
            Screen("chat","@"+p.handle,MoteLocalization.Get("Message"));
            if (model.Messages.ContainsKey(p.playerId))
            {
                DrawLatest(true);
                if (!chatDirty && !inboxDirty && hasInbox &&
                    (loadingInbox is { IsCompleted: false } || Time.unscaledTime - inboxUpdated < ReconcileInterval))
                {
                    refreshAt = Time.unscaledTime + ReconcileInterval;
                    return;
                }
            }
            else if (model.ChatOutbox.For(PlanetApi.Player,p.playerId).Any()) DrawLatest(true);
            RefreshChat(version);
        }

        private async void RefreshChat(int token)
        {
            if(pollingVersion==token)return;
            pollingVersion=token;
            retryConnection.interactable=false;
            chatDirty=false;
            bool succeeded=false;
            try { await Messages(token,newest<0); succeeded=true; }
            catch (PlanetApi.RequestError e) when (e.Status is 403 or 410)
            {
                if (Current(token))
                {
                    model.Messages.Remove(peer.playerId);
                    model.Conversations.Remove(peer.playerId);
                    Open(true);
                    SetStatus(e.Message);
                }
            }
            catch(Exception) { succeeded=false; }
            finally
            {
                if(pollingVersion==token) pollingVersion=-1;
                if(Current(token))refreshAt=Time.unscaledTime+FinishConnection(succeeded);
            }
        }

        private async Task Messages(int token,bool bottom)
        {
            int read=++chatRead;
            long page=before;
            string player=PlanetApi.Player;
            var accepted=model.ChatOutbox.Accepted(player,peer.playerId);
            var list=await ReadChatPage(peer.playerId, page == 0 ? long.MaxValue : page);
            if(!Current(token))return;
            if(before!=page || read!=chatRead || player!=PlanetApi.Player || !AvailableFriends().Contains(peer.playerId))return;
            if(page==0)
            {
                long seq=list.Length==0?0:list[list.Length-1].seq;
                if(newest>seq && model.Messages.TryGetValue(peer.playerId,out var previous) && previous.Length>0 && previous[previous.Length-1].seq>seq)return;
                int count=model.ChatOutbox.For(player,peer.playerId).Count();
                model.ChatOutbox.Reconcile(player,peer.playerId,list.Where(e=>e.sender==player).Select(e=>e.id),accepted);
                if(count!=model.ChatOutbox.For(player,peer.playerId).Count())newest=-1;
                CacheMessages(peer.playerId, list);
            }
            DrawMessages(list,bottom);
        }

        private void DrawMessages(ChatEntry[] list,bool bottom,bool force=false)
        {
            long latest=list.Length==0?0:list[list.Length-1].seq;
            if(!force && !bottom && before==0 && newest==latest)return;
            newest=latest;
            float position=presentation.ScrollPosition;
            presentation.ClearRows();
            var local=before==0 ? model.ChatOutbox.For(PlanetApi.Player,peer.playerId).ToArray() : Array.Empty<LocalPost>();
            SetStatus(list.Length==0 && local.Length==0?MoteLocalization.Get("FirstMessage"):"");
            if(list.Length==50)presentation.Row(MoteLocalization.Get("OlderMessages"),()=>{before=list[0].seq;Run(t=>Messages(t,false));});
            if (list.Any(entry => entry.sender != PlanetApi.Player))
                presentation.Row(MoteLocalization.Get("ReportContent"), () => Navigate(() => ReportMessages(list)));
            presentation.RenderChat(list, local, PlanetApi.Player, SendLocalChat, menu.OpenInvitation);
            if(before!=0)presentation.Row(MoteLocalization.Get("RecentMessages"),()=>{before=0;Run(t=>Messages(t,true));});
            Canvas.ForceUpdateCanvases();
            presentation.ScrollPosition=bottom?0:position;
        }
    }
}
