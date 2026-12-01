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

namespace DoHwa.Planet
{
    [Serializable] internal class SocialProfile { public string playerId, handle; }
    [Serializable] internal class ProfilesPage { public SocialProfile[] items; }
    [Serializable] internal class ProfileIds { public string[] playerIds; }
    [Serializable] internal class HandleChange { public string value; }
    [Serializable] internal class ChatEntry { public long seq, sentAt; public string id, sender, text; }
    [Serializable] internal class ChatPage { public ChatEntry[] items; }
    [Serializable] internal class Conversation { public string peer,text; public long seq; }
    [Serializable] internal class InboxPage { public Conversation[] items; }
    [Serializable] internal class ChatPost { public string id, text; }

    public sealed class PlanetSocial : MonoBehaviour
    {
        [SerializeField] private PlanetMenu menu;
        [SerializeField] private TMP_Text title, status;
        [SerializeField] private TMP_InputField input;
        [SerializeField] private Button primary, sendMessage, back, rowTemplate;
        [SerializeField] private RectTransform content;
        [SerializeField] private ScrollRect scroll;
        [SerializeField] private Button myProfile, editProfile, copyHandle;
        [SerializeField] private GameObject profileCard;
        [SerializeField] private TMP_Text profileHandle, profileStats, profileSky, entryHandle;
        [SerializeField] private Image skyPreview;
        [SerializeField] private PlanetDecorationCatalog catalog;
        [SerializeField] private Animator pageMotion;
        [SerializeField] private CanvasGroup pageContent;
        private Coroutine pageTransition;
        [SerializeField] private PlanetFriendCard friendCard;
        [SerializeField] private Animation requestToast;
        [SerializeField] private TMP_Text requestToastText;
        private readonly HashSet<string> notifiedRequests = new();
        private SocialProfile[] searchResults;
        [SerializeField] private PlanetChatBubble messageBubble;
        [SerializeField] private TMP_Text chatDateDivider;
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
        private PlanetData ownPlanet;
        private string owner;
        private Task loadingRoster;
        private float rosterUpdated = float.NegativeInfinity;
        private Dictionary<string,SocialProfile> profiles = new();
        private Dictionary<string,Conversation> recent = new();
        private readonly Dictionary<string,ChatEntry[]> messages = new();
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
            if (planet.owner == PlanetApi.Player) ownPlanet = planet;
        }

        private Task loadingInbox, restoringChats;
        private ChatHistoryCache historyCache;
        private HashSet<string> cachedFriends;
        internal async Task Warm()
        {
            try
            {
                await Roster();
                if (!this || owner != PlanetApi.Player) return;
                var friends = AvailableFriends().ToHashSet();
                if (cachedFriends == null || !cachedFriends.SetEquals(friends))
                {
                    cachedFriends = friends;
                    restoringChats = RestoreChatCache(friends);
                }
                await restoringChats;
                if (!this || owner != PlanetApi.Player) return;
                if (friends.Count > 0 && friends.All(messages.ContainsKey))
                {
                    hasInbox = true;
                    RefreshInboxOnNotice();
                }
                else if (friends.Count > 0) await PrepareInbox();
                else hasInbox = true;
            }
            catch (Exception error)
            {
                if (this) Debug.LogWarning($"소셜 데이터 준비 실패: {error.GetType().Name}", this);
            }
        }

        private async Task RestoreChatCache(HashSet<string> friends)
        {
            var cache = historyCache;
            foreach (var id in messages.Keys.Where(id => !friends.Contains(id)).ToArray())
            {
                messages.Remove(id);
                recent.Remove(id);
            }
            try
            {
                if (cache == null) return;
                var saved = await cache.ReadFriends(friends.ToArray());
                if (!this || cache != historyCache || friends != cachedFriends || owner != PlanetApi.Player) return;
                foreach (var pair in saved)
                {
                    if (messages.ContainsKey(pair.Key)) continue;
                    messages[pair.Key] = pair.Value;
                    var last = pair.Value.LastOrDefault();
                    if (last != null && !recent.ContainsKey(pair.Key))
                        recent[pair.Key] = new Conversation { peer = pair.Key, seq = last.seq, text = last.text };
                }
            }
            catch (Exception error)
            {
                if (this) Debug.LogWarning("대화 캐시를 읽지 못했어요. " + error.GetType().Name);
            }
        }

        private void CacheMessages(string id, ChatEntry[] entries)
        {
            if (!messages.TryGetValue(id, out var previous) || previous.Length != entries.Length ||
                previous.LastOrDefault()?.seq != entries.LastOrDefault()?.seq ||
                (previous.Length > 0 && previous[0].sentAt != entries[0].sentAt))
                historyCache?.Store(id, entries);
            messages[id] = entries;
        }

        private Task PrepareInbox()
        {
            if (loadingInbox == null || loadingInbox.IsCompleted)
                loadingInbox = LoadInbox(owner, refreshVersion);
            return loadingInbox;
        }

        private async Task LoadInbox(string player, int generation)
        {
            bool current() => this && player != null && PlanetApi.Player == player && refreshVersion == generation;
            while (current())
            {
                int revision = inboxRevision;
                var response = await PlanetApi.Send("social/inbox", "GET");
                if (!current()) return;
                var conversations = JsonUtility.FromJson<InboxPage>(response).items;
                recent = conversations.ToDictionary(item => item.peer);
                var friends = AvailableFriends().ToHashSet();
                var changed = conversations.Where(item => friends.Contains(item.peer) &&
                    (!messages.TryGetValue(item.peer, out var cached) || cached.LastOrDefault()?.seq != item.seq))
                    .OrderByDescending(item => item.seq).ToArray();
                for (int i = 0; i < changed.Length && current(); i += 4)
                    await Task.WhenAll(changed.Skip(i).Take(4).Select(async item =>
                    {
                        var accepted = chatOutbox.Accepted(player, item.peer);
                        var page = await ReadChatPage(item.peer, long.MaxValue);
                        if (!current()) return;
                        if (messages.TryGetValue(item.peer, out var newer) &&
                            (newer.LastOrDefault()?.seq ?? 0) > (page.LastOrDefault()?.seq ?? 0)) return;
                        chatOutbox.Reconcile(player, item.peer, page.Where(entry => entry.sender == player).Select(entry => entry.id), accepted);
                        if (AvailableFriends().Contains(item.peer)) CacheMessages(item.peer, page);
                    }));
                if (!current()) return;
                foreach (var id in friends)
                    if (!recent.ContainsKey(id)) CacheMessages(id, Array.Empty<ChatEntry>());
                hasInbox = true;
                inboxUpdated = Time.unscaledTime;
                inboxDirty = revision != inboxRevision;
                if (!inboxDirty) return;
            }
        }

        private static async Task<ChatEntry[]> ReadChatPage(string id, long beforeSequence)
        {
            var response = await PlanetApi.Send("social/chat/" + Uri.EscapeDataString(id) + "?before=" + beforeSequence, "GET");
            return JsonUtility.FromJson<ChatPage>(response).items;
        }

        private async void RefreshInboxOnNotice()
        {
            try
            {
                await PrepareInbox();
                if (!this || owner != PlanetApi.Player) return;
                if (view == "list" && inbox && lastQuery == null) DrawList(true);
                if (view == "chat" && before == 0 && messages.TryGetValue(peer.playerId, out var page))
                    DrawMessages(page, false);
            }
            catch (Exception) { if (this) inboxDirty = true; }
        }

        private Task Roster(bool reconcile = false)
        {
            if (PlanetApi.Player == null) throw new InvalidOperationException("로그인 후 이용할 수 있어요.");
            if (owner != PlanetApi.Player)
            {
                owner = PlanetApi.Player;
                profiles.Clear();
                requestChanges.Clear();
                notifiedRequests.Clear();
                entryRequestsChecked = false;
                recent.Clear();
                messages.Clear();
                friendsReady = hasInbox = false;
                loadingRoster = loadingInbox = restoringChats = null;
                cachedFriends = null;
                historyCache = PlanetApi.CreateHistoryCache(owner);
                refreshVersion++;
            }
            if (loadingRoster != null && !loadingRoster.IsCompleted) return loadingRoster;
            return loadingRoster = LoadRoster(owner, refreshVersion, reconcile);
        }

        internal async Task<string> ResolveHandle(string playerId)
        {
            if (profiles.TryGetValue(playerId, out var cached)) return cached.handle;
            var body = JsonUtility.ToJson(new ProfileIds { playerIds = new[] { playerId } });
            var response = await PlanetApi.Send("social/lookup", "POST", body);
            return JsonUtility.FromJson<ProfilesPage>(response).items.FirstOrDefault(p => p.playerId == playerId)?.handle;
        }

        private async Task LoadRoster(string player, int revision, bool reconcile)
        {
            await Friends.InitializeAsync();
            if (!this || PlanetApi.Player != player || revision != refreshVersion) return;
            Listen();
            var confirmed = requestChanges.Where(pair => pair.Value.confirmed).ToArray();
            if (!entryRequestsChecked || reconcile && friendsReady || confirmed.Length > 0)
                await Friends.ForceRelationshipsRefreshAsync();
            if (!this || PlanetApi.Player != player || revision != refreshVersion) return;
            foreach (var pair in confirmed)
                if (requestChanges.TryGetValue(pair.Key, out var change) && change == pair.Value)
                    requestChanges.Remove(pair.Key);
            if (confirmed.Length > 0) DrawRequestChanges();
            if (!entryRequestsChecked)
            {
                entryRequestsChecked = true;
                int pendingCount = Friends.IncomingFriendRequests.Count(request => notifiedRequests.Add(request.Id));
                if (pendingCount > 0) ShowToast($"받은 친구 요청이 {pendingCount}건 있어요.");
            }
            var ids = Friends.Friends.Concat(Friends.IncomingFriendRequests).Concat(Friends.OutgoingFriendRequests)
                .Select(r => r.Member.Id).Distinct().ToArray();
            var next = new Dictionary<string,SocialProfile>();
            for (int i = 0; i < ids.Length; i += 200)
            {
                var body = JsonUtility.ToJson(new ProfileIds { playerIds = ids.Skip(i).Take(200).ToArray() });
                var response = await PlanetApi.Send("social/lookup","POST",body);
                if (!this || PlanetApi.Player != player || revision != refreshVersion) return;
                foreach (var profile in JsonUtility.FromJson<ProfilesPage>(response).items)
                    next[profile.playerId] = profile;
            }
            foreach (var change in requestChanges.Values)
                next[change.profile.playerId] = change.profile;
            profiles = next;
            friendsReady = true;
            rosterUpdated = Time.unscaledTime;
            Listen();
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
                relationship.Member.Role != MemberRole.Source || !notifiedRequests.Add(relationship.Id)) return;
            ShowToast(profiles.TryGetValue(relationship.Member.Id, out var profile)
                ? "@" + profile.handle + "님의 친구 요청이 왔어요." : "새 친구 요청이 왔어요.");
        }

        internal void ShowToast(string text)
        {
            requestToastText.text = text;
            requestToast.Stop();
            requestToast.Play();
        }

        private void RelationshipRemoved(IRelationshipDeletedEvent notice)
        {
            listChanged = true;
            notifiedRequests.Remove(notice.Relationship.Id);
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
            Friends.MessageReceived+=MessageReceived;
            Friends.RelationshipAdded+=RequestAdded;
            Friends.RelationshipDeleted+=RelationshipRemoved;
            listening=true;
            menu.destroyCancellationToken.Register(StopListening);
        }
        private string view;
        private float refreshAt;
        private long before, newest=-1;
        private readonly MessageOutbox chatOutbox=new();
        private int chatRead;
        private IFriendsService Friends => FriendsService.Instance;
        private IEnumerable<string> AvailableFriends() =>
            Friends.Friends.Select(relation => relation.Member.Id)
                .Except(Friends.Blocks.Select(relation => relation.Member.Id));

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
            back.onClick.AddListener(() => Navigate(() => {
                if ((view == "person" || view == "profile") && searchResults != null) ShowSearchResults();
                else Open(inbox);
            }, true));
            myProfile.onClick.AddListener(() => Navigate(ShowProfile));
            editProfile.onClick.AddListener(EditHandle);
            copyHandle.onClick.AddListener(() => {
                GUIUtility.systemCopyBuffer = "@" + me.handle;
                SetStatus("아이디를 복사했어요.");
            });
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
            Friends.MessageReceived-=MessageReceived;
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
            status.transform.parent.gameObject.SetActive(success && !string.IsNullOrEmpty(status.text));
            return success ? ReconcileInterval : Mathf.Min(16f, 2f * (1 << (connectionFailures - 1)));
        }
        private bool suspended;

        private void OnApplicationPause(bool paused)
        {
            suspended = paused;
            if (!paused) ResumeSync();
        }

        private void OnApplicationFocus(bool focused)
        {
            if (focused) ResumeSync();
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
            bool socialView = view == "list" || view == "profile" || view == "person" ||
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
            float anchorY = page == "chat" ? 0f : 1f;
            content.anchorMin = new Vector2(0f, anchorY);
            content.anchorMax = new Vector2(1f, anchorY);
            content.pivot = new Vector2(.5f, anchorY);
            content.anchoredPosition = Vector2.zero;
            bool list = page=="list";
            myProfile.gameObject.SetActive(list && !inbox && PlanetApi.Player!=null);
            entryHandle.text=me==null ? string.Empty : "@"+me.handle;
            profileCard.SetActive(page=="profile");
            scroll.gameObject.SetActive(page!="profile");
            title.richText=list;
            title.text=heading;
            SetStatus("");
            ClearRows();
            input.gameObject.SetActive(hint!=null);
            input.SetTextWithoutNotify("");
            input.lineType = page == "chat" && TouchScreenKeyboard.isSupported
                ? TMP_InputField.LineType.MultiLineNewline : TMP_InputField.LineType.SingleLine;
            input.characterLimit = page == "chat" ? DoHwa.UI.ChatComposerInput.MaxLength + (TouchScreenKeyboard.isSupported ? 1 : 0) : 25;
            ((TMP_Text)input.placeholder).text=hint??"";
            DoHwa.UI.MobileButton.SetWorking(primary, false);
            primary.interactable = true;
            primary.gameObject.SetActive(hint!=null && page != "chat");
            sendMessage.gameObject.SetActive(page == "chat");
            sendMessage.interactable = false;
            back.gameObject.SetActive(page!="list");
            scroll.verticalNormalizedPosition=1;
        }

        private void SetStatus(string text)
        {
            status.text = text;
            status.transform.parent.gameObject.SetActive(connectionFailures == 0 && !string.IsNullOrEmpty(text));
        }

        private void ClearRows()
        {
            for(int i=content.childCount-1;i>=0;i--)
            {
                var row=content.GetChild(i).gameObject;
                row.SetActive(false);
                row.transform.SetParent(null,false);
                Destroy(row);
            }
        }

        private void Row(string text,Action click=null)
        {
            var row=Instantiate(rowTemplate,content,false);
            var label=row.GetComponentInChildren<TMP_Text>(true);
            label.richText=false;
            label.text=text;
            float width=Mathf.Max(240,content.rect.width-48);
            row.TryGetComponent<LayoutElement>(out var layout);
            layout.preferredHeight=Mathf.Max(92,label.GetPreferredValues(text,width,Mathf.Infinity).y+28);
            if(click!=null) row.onClick.AddListener(()=>click());
            else row.enabled=false;
            row.gameObject.SetActive(true);
        }

        private async void Run(Func<int,Task> work)
        {
            if(pending) return;
            int token=version;
            pending=true;
            try { await work(token); }
            catch(Exception e)
            {
                if(Current(token)) { SetStatus(e is InvalidOperationException?e.Message:"연결하지 못했어요. 다시 시도해 주세요."); }
            }
            finally
            {
                if(Current(token)) {pending=false;}
            }
        }
        private bool Current(int token) => this && isActiveAndEnabled && token==version;

        public void Open(bool chats)
        {
            lastQuery=null; searchResults=null; inbox=chats;
            Screen("list",chats?"대화":"친구",chats?null:"@아이디");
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
                if (changed || reconcile || !friendsReady || owner != PlanetApi.Player)
                    await Roster(reconcile);
                if (!Current(token)) return;
                Listen();
                succeeded = true;
                if (view == "profile")
                {
                    if (ownPlanet?.owner == PlanetApi.Player) DrawProfile();
                    return;
                }
                if (view == "person")
                {
                    if (Relationship(peer) != shownRelationship) Person(peer);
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
                if(chats) ids=ids.OrderByDescending(id=>recent.TryGetValue(id,out var item)?item.seq:0).ToArray();
                foreach(var id in ids)
                {
                    if(!profiles.TryGetValue(id,out var p))continue;
                    string badge=incoming.Contains(id)?"    받은 요청":outgoing.Contains(id)?"    보낸 요청":"";
                    if(chats && recent.TryGetValue(id,out var item))
                    {
                        var preview=item.text.Replace('\n',' ');
                        badge="\n"+preview;
                    }
                    rows.Add((id,"@"+p.handle+badge));
                }
                if (!visibleRows.SequenceEqual(rows))
                {
                    float position = scroll.verticalNormalizedPosition;
                    ClearRows();
                    visibleRows.Clear();
                    visibleRows.AddRange(rows);
                    foreach (var row in rows)
                    {
                        var profile = profiles[row.id];
                        if (chats)
                        {
                            recent.TryGetValue(row.id, out var conversation);
                            var card = Instantiate(friendCard, content, false);
                            card.ShowConversation(profile.handle, conversation?.text?.Replace('\n', ' ').Replace('\r', ' '),
                                () => Navigate(() => Chat(profile)));
                        }
                        else ShowFriendCard(profile, Relationship(profile), () => Navigate(() => Person(profile)));
                    }
                    Canvas.ForceUpdateCanvases();
                    scroll.verticalNormalizedPosition=position;
                }
                string count = chats ? $"{rows.Count}개" : $"{friends.Length}명";
                title.text=$"{(chats ? "대화" : "친구")}  <size={status.fontSize:0}><voffset=4.6>{count}</voffset></size>";
                SetStatus(chats && friends.Length == 0 ? "친구를 추가하면 대화를 시작할 수 있어요." : string.Empty);
        }

        private void ShowProfile()
        {
            Screen("profile","내 프로필",null);
            var identity = me;
            profileHandle.text=identity==null?"":"@"+identity.handle;
            copyHandle.interactable=editProfile.interactable=identity!=null;
            bool hasPlanet=ownPlanet!=null && ownPlanet.owner==PlanetApi.Player;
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
                if(ownPlanet==null || ownPlanet.owner!=player)
                {
                    var planet=await PlanetApi.Read(player);
                    if(!Current(token) || player!=PlanetApi.Player)return;
                    Remember(planet);
                }
                DrawProfile();
                if(!friendsReady) await Roster();
                if(Current(token))DrawProfile();
            }
            catch(Exception) { if(Current(token))SetStatus("프로필을 불러오지 못했어요."); }
        }

        private void DrawProfile()
        {
            var sky=catalog.Sky(ownPlanet.sky);
            profileSky.text=sky.displayName;
            skyPreview.sprite=sky.preview;
            skyPreview.enabled=sky.preview!=null;
            profileStats.text=(friendsReady?"친구 "+DisplayMembers(AvailableFriends(), Relation.Friend).Count()+"명      ":"")+"장식 "+ownPlanet.items.Length+"개";
        }

        private void EditHandle()
        {
            var identity=me;
            if(identity==null)return;
            DoHwa.UI.SystemUI.EditHandle(identity.handle, async value =>
            {
                if(PlanetApi.Player!=identity.playerId)throw new InvalidOperationException("다시 로그인해 주세요.");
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
                var post=chatOutbox.Add(sender,peer.playerId,text);
                input.SetTextWithoutNotify("");
                sendMessage.interactable = false;
                before=0;
                SendLocalChat(post);
            }
            else Search(text);
        }

        private async void SendLocalChat(LocalPost post)
        {
            var sending=chatOutbox.Send(post,p=>
            {
                if(p.sender!=PlanetApi.Player)throw new InvalidOperationException();
                return PlanetApi.Send("social/chat/"+Uri.EscapeDataString(p.target),"POST",
                    JsonUtility.ToJson(new ChatPost{id=p.id,text=p.text}));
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
            messages.TryGetValue(peer.playerId,out var cached);
            DrawMessages(cached ?? Array.Empty<ChatEntry>(),bottom,true);
        }

        private void Search(string text)
        {
            Run(async token => {
                DoHwa.UI.MobileButton.SetWorking(primary, true);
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
                        DoHwa.UI.MobileButton.SetWorking(primary, false);
                        primary.interactable = true;
                    }
                }
                if (!Current(token)) return;
                lastQuery = text;
                searchResults = results;
                ShowSearchResults();
            });
        }

        private void ShowSearchResults()
        {
            Screen("search","친구 검색","@아이디");
            input.SetTextWithoutNotify(lastQuery);
            SetStatus(searchResults.Length == 0 ? "일치하는 아이디가 없어요." : "검색 결과 " + searchResults.Length + "명");
            foreach (var profile in searchResults)
                ShowFriendCard(profile, Relationship(profile), () => Navigate(() => Person(profile)));
        }

        private PlanetFriendCard ShowFriendCard(SocialProfile profile, Relation relation, Action inspect)
        {
            var card = Instantiate(friendCard, content, false);
            string state = profile.playerId == PlanetApi.Player ? "나" : relation switch {
                Relation.Incoming => "받은 요청", Relation.Outgoing => "보낸 요청",
                Relation.Friend when view == "search" => "친구", _ => ""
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
                .Concat(requestChanges.Values.Where(change => change.target == relation).Select(change => change.profile.playerId));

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
            Screen("person","친구 프로필",null);
            var card = ShowFriendCard(p, shownRelationship, null);
            Action visitPlanet = () => menu.VisitPlayer(p.playerId, p.handle, card.VisitButton);
            if (shownRelationship == Relation.Friend)
                card.SetActions("대화하기", () => Navigate(() => Chat(p)), "", null, visitPlanet);
            else if (shownRelationship == Relation.Outgoing)
                card.SetActions("", null, "요청 취소", () => ChangeRequest(p, Relation.None, () => Friends.DeleteOutgoingFriendRequestAsync(p.playerId)), visitPlanet);
            else
            {
                bool incoming = shownRelationship == Relation.Incoming;
                card.SetActions(incoming ? "수락" : "친구 요청", () => ChangeRequest(p, incoming ? Relation.Friend : Relation.Outgoing, async () =>
                {
                    if (incoming) await Friends.AddFriendAsync(p.playerId);
                    else
                    {
                        await PlanetApi.Send("social/request/" + Uri.EscapeDataString(p.playerId), "POST");
                    }
                }),
                    "거절", incoming ? () => ChangeRequest(p, Relation.None, () => Friends.DeleteIncomingFriendRequestAsync(p.playerId)) : (Action)null, visitPlanet);
            }
            card.SetRelationshipActionsEnabled(!requestChanges.ContainsKey(p.playerId));
        }

        private void DrawRequestChanges()
        {
            if (!isActiveAndEnabled) return;
            if (view == "person") Person(peer);
            else if (view == "list" && friendsReady) DrawList(inbox);
            else if (view == "search")
            {
                string draft = input.text;
                ShowSearchResults();
                input.SetTextWithoutNotify(draft);
            }
            else if (view == "profile" && ownPlanet != null && ownPlanet.owner == owner) DrawProfile();
        }

        private async void ChangeRequest(SocialProfile profile, Relation target, Func<Task> write)
        {
            string id = profile.playerId;
            string player = PlanetApi.Player;
            if (player == null || owner != player || requestChanges.ContainsKey(id)) return;
            var change = new RequestChange { profile = profile, target = target };
            requestChanges.Add(id, change);
            profiles[id] = profile;
            DrawRequestChanges();
            bool current() => this && player == PlanetApi.Player && requestChanges.TryGetValue(id, out var active) && active == change;
            try { await write(); }
            catch (Exception)
            {
                if (!current()) return;
                requestChanges.Remove(id);
                DrawRequestChanges();
                ShowToast("친구 요청을 변경하지 못했어요. 다시 시도해 주세요.");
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

        private void Chat(SocialProfile p)
        {
            peer=p;before=0;newest=-1;
            Screen("chat","@"+p.handle,"메시지");
            if (messages.ContainsKey(p.playerId))
            {
                DrawLatest(true);
                if (!chatDirty && !inboxDirty && hasInbox &&
                    (loadingInbox is { IsCompleted: false } || Time.unscaledTime - inboxUpdated < ReconcileInterval))
                {
                    refreshAt = Time.unscaledTime + ReconcileInterval;
                    return;
                }
            }
            else if (chatOutbox.For(PlanetApi.Player,p.playerId).Any()) DrawLatest(true);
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
            var accepted=chatOutbox.Accepted(player,peer.playerId);
            var list=await ReadChatPage(peer.playerId, page == 0 ? long.MaxValue : page);
            if(!Current(token))return;
            if(before!=page || read!=chatRead || player!=PlanetApi.Player || !AvailableFriends().Contains(peer.playerId))return;
            if(page==0)
            {
                long seq=list.Length==0?0:list[list.Length-1].seq;
                if(newest>seq && messages.TryGetValue(peer.playerId,out var previous) && previous.Length>0 && previous[previous.Length-1].seq>seq)return;
                int count=chatOutbox.For(player,peer.playerId).Count();
                chatOutbox.Reconcile(player,peer.playerId,list.Where(e=>e.sender==player).Select(e=>e.id),accepted);
                if(count!=chatOutbox.For(player,peer.playerId).Count())newest=-1;
                CacheMessages(peer.playerId, list);
            }
            DrawMessages(list,bottom);
        }

        private void DrawMessages(ChatEntry[] list,bool bottom,bool force=false)
        {
            long latest=list.Length==0?0:list[list.Length-1].seq;
            if(!force && !bottom && before==0 && newest==latest)return;
            newest=latest;
            float position=scroll.verticalNormalizedPosition;
            ClearRows();
            var local=before==0 ? chatOutbox.For(PlanetApi.Player,peer.playerId).ToArray() : Array.Empty<LocalPost>();
            SetStatus(list.Length==0 && local.Length==0?"첫 메시지를 보내 보세요.":"");
            if(list.Length==50)Row("이전 메시지",()=>{before=list[0].seq;Run(t=>Messages(t,false));});
            DateTime? lastDate = null;
            void AddMessage(string body, bool mine, long sentAt, Action retry)
            {
                string time = string.Empty;
                if (sentAt > 0)
                {
                    var localTime = DateTimeOffset.FromUnixTimeMilliseconds(sentAt).LocalDateTime;
                    if (lastDate != localTime.Date)
                    {
                        var divider = Instantiate(chatDateDivider, content, false);
                        divider.text = localTime.ToString(localTime.Year == DateTime.Today.Year
                            ? "M월 d일" : "yyyy년 M월 d일");
                        lastDate = localTime.Date;
                    }
                    time = localTime.ToString("HH:mm");
                }
                Instantiate(messageBubble, content, false).Bind(body, mine, time, retry);
            }
            foreach (var entry in list)
                AddMessage(entry.text, entry.sender == PlanetApi.Player, entry.sentAt, null);
            foreach (var post in local.OrderBy(post => post.failed))
                AddMessage(post.text, true, post.sentAt, post.failed ? () => SendLocalChat(post) : (Action)null);
            if(before!=0)Row("최근 메시지",()=>{before=0;Run(t=>Messages(t,true));});
            Canvas.ForceUpdateCanvases();
            scroll.verticalNormalizedPosition=bottom?0:position;
        }
    }
}