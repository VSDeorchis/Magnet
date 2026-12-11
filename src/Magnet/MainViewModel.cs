using System.Collections.ObjectModel;
using System.Media;
using System.Windows.Threading;
using Magnet.Models;
using Magnet.Services;

namespace Magnet;

public sealed class MainViewModel : ObservableObject
{
    private const int MaxTrackedPeers = 64;
    private const int MaxRetainedMessagesPerAcknowledgmentState = 300;

    private readonly NetworkService _network;
    private readonly DispatcherTimer _relativeTimeTimer;
    private UserPreferences _preferences;
    private string _draftMessage = "";
    private RosterItem _selectedRecipient;
    private bool _hasNoOnlineUsers = true;
    private bool _hasMessages;
    private bool _hasScanStatuses;
    private bool _isEmojiPopupOpen;
    private int _onlineUserCount;

    public MainViewModel(NetworkService network, UserPreferences preferences)
    {
        _network = network;
        _preferences = preferences;

        var everyone = new RosterItem("Everyone")
        {
            PeerId = "*",
            IsEveryone = true,
            IsOnline = true,
            IsSelected = true
        };

        Roster.Add(everyone);
        _selectedRecipient = everyone;

        SendMessageCommand = new RelayCommand(async _ => await SendCurrentMessageAsync());
        SelectRecipientCommand = new RelayCommand(parameter => SelectRecipient(parameter as RosterItem));
        QuickActionCommand = new RelayCommand(async parameter => await SendQuickActionAsync(parameter as string));
        AcknowledgeCommand = new RelayCommand(async parameter => await AcknowledgeAsync(parameter as ChatMessageModel));
        EmojiPickedCommand = new RelayCommand(parameter => InsertEmoji(parameter as string));
        ToggleEmojiPopupCommand = new RelayCommand(_ => IsEmojiPopupOpen = !IsEmojiPopupOpen);

        Messages.CollectionChanged += (_, _) => HasMessages = Messages.Count > 0;
        ScanStatuses.CollectionChanged += (_, _) => HasScanStatuses = ScanStatuses.Count > 0;

        _relativeTimeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _relativeTimeTimer.Tick += (_, _) => RefreshRelativeTimestamps();
        _relativeTimeTimer.Start();

        _network.PeerDiscovered += (_, peer) => UpsertPeer(peer);
        _network.PeerChanged += (_, peer) => UpsertPeer(peer);
        _network.PeerDeparted += (_, peerId) => MarkPeerOffline(peerId);
        _network.ChatReceived += (_, message) => ReceiveChat(message);
        _network.AcknowledgmentReceived += (_, acknowledgment) => ReceiveAcknowledgment(acknowledgment);
    }

    public ObservableCollection<RosterItem> Roster { get; } = [];
    public ObservableCollection<ConversationEntryModel> Messages { get; } = [];
    public ObservableCollection<ScanEtaStatusModel> ScanStatuses { get; } = [];

    public IReadOnlyList<string> EmojiItems { get; } =
    [
        "😀", "😊", "😂", "😍", "👍", "🙏", "👋", "✅",
        "⚠️", "🔔", "🧲", "🩺", "🏥", "📋", "⏱️", "💬"
    ];

    public RelayCommand SendMessageCommand { get; }
    public RelayCommand SelectRecipientCommand { get; }
    public RelayCommand QuickActionCommand { get; }
    public RelayCommand AcknowledgeCommand { get; }
    public RelayCommand EmojiPickedCommand { get; }
    public RelayCommand ToggleEmojiPopupCommand { get; }

    public event EventHandler<string>? EmojiInsertRequested;
    public event EventHandler? ScrollToEndRequested;
    public event EventHandler? QuickMessageReceived;
    public event EventHandler? ScanEtaPromptRequested;

    public UserPreferences Preferences => _preferences;

    public string DraftMessage
    {
        get => _draftMessage;
        set => SetProperty(ref _draftMessage, value);
    }

    public bool HasNoOnlineUsers
    {
        get => _hasNoOnlineUsers;
        private set => SetProperty(ref _hasNoOnlineUsers, value);
    }

    public bool HasNoDetectedUsers => Roster.All(item => item.IsEveryone);

    public bool HasMessages
    {
        get => _hasMessages;
        private set => SetProperty(ref _hasMessages, value);
    }

    public bool HasScanStatuses
    {
        get => _hasScanStatuses;
        private set => SetProperty(ref _hasScanStatuses, value);
    }

    public bool IsEmojiPopupOpen
    {
        get => _isEmojiPopupOpen;
        set => SetProperty(ref _isEmojiPopupOpen, value);
    }

    public int OnlineUserCount
    {
        get => _onlineUserCount;
        private set
        {
            if (SetProperty(ref _onlineUserCount, value))
            {
                OnPropertyChanged(nameof(StatusSummary));
            }
        }
    }

    public bool ShowMriTechFeatures => _preferences.ShowMriTechFeatures;
    public bool AlwaysOnTop => _preferences.AlwaysOnTop;
    public string SelectedRecipientName => _selectedRecipient.DisplayName;
    public string StatusSummary => OnlineUserCount == 0
        ? "No other users detected online"
        : $"{OnlineUserCount} user{(OnlineUserCount == 1 ? "" : "s")} online";

    public async Task StartAsync()
    {
        await _network.StartAsync();
    }

    public void AddMessage(ChatMessageModel message)
    {
        EnsureDateDivider(DateTime.Today);
        Messages.Add(message);
        TrimMessages(requiresAcknowledgment: true);
        TrimMessages(requiresAcknowledgment: false);
        RemoveEmptyDateDividers();
    }

    public bool AddOrUpdateScanEta(ChatMessage message, bool isMine, string deliveryStatus = "")
    {
        var status = ScanEtaStatusModel.FromNetwork(message, isMine, deliveryStatus);
        if (status is null)
        {
            return false;
        }

        for (var index = 0; index < ScanStatuses.Count; index++)
        {
            if (ScanStatuses[index].SenderIdentityKey == status.SenderIdentityKey)
            {
                ScanStatuses[index] = status;
                return true;
            }
        }

        ScanStatuses.Add(status);
        return true;
    }

    public void RefreshScanStatuses()
    {
        for (var index = ScanStatuses.Count - 1; index >= 0; index--)
        {
            if (ScanStatuses[index].IsExpired)
            {
                ScanStatuses.RemoveAt(index);
            }
            else
            {
                ScanStatuses[index].RefreshCountdown();
            }
        }
    }

    private IEnumerable<ChatMessageModel> ChatMessages()
    {
        return Messages.OfType<ChatMessageModel>();
    }

    private void EnsureDateDivider(DateTime date)
    {
        var lastDivider = Messages.OfType<DateDividerModel>().LastOrDefault();
        if (lastDivider?.Date != date.Date)
        {
            Messages.Add(new DateDividerModel(date));
        }
    }

    private void TrimMessages(bool requiresAcknowledgment)
    {
        while (ChatMessages().Count(message => HasPendingAcknowledgment(message) == requiresAcknowledgment) >
               MaxRetainedMessagesPerAcknowledgmentState)
        {
            var removalIndex = -1;
            for (var index = 0; index < Messages.Count; index++)
            {
                if (Messages[index] is ChatMessageModel message &&
                    HasPendingAcknowledgment(message) == requiresAcknowledgment)
                {
                    removalIndex = index;
                    break;
                }
            }

            if (removalIndex < 0)
            {
                return;
            }

            Messages.RemoveAt(removalIndex);
        }
    }

    private void RemoveEmptyDateDividers()
    {
        for (var dividerIndex = 0; dividerIndex < Messages.Count; dividerIndex++)
        {
            if (Messages[dividerIndex] is not DateDividerModel)
            {
                continue;
            }

            var hasChatBeforeNextDivider = false;
            for (var index = dividerIndex + 1; index < Messages.Count; index++)
            {
                if (Messages[index] is DateDividerModel)
                {
                    break;
                }

                if (Messages[index] is ChatMessageModel)
                {
                    hasChatBeforeNextDivider = true;
                    break;
                }
            }

            if (!hasChatBeforeNextDivider)
            {
                Messages.RemoveAt(dividerIndex);
                dividerIndex--;
            }
        }
    }

    private void RefreshRelativeTimestamps()
    {
        RefreshScanStatuses();

        if (ChatMessages().Any())
        {
            EnsureDateDivider(DateTime.Today);
        }

        foreach (var message in ChatMessages())
        {
            message.RefreshRelativeTimestamp();
        }
    }

    private static bool HasPendingAcknowledgment(ChatMessageModel message)
    {
        if (!message.RequiresAcknowledgment)
        {
            return false;
        }

        if (!message.IsMine)
        {
            return message.CanAcknowledge;
        }

        return message.ExpectedAcknowledgments > 0 &&
               message.AcknowledgedBy.Count < message.ExpectedAcknowledgments;
    }

    public bool ApplyPreferences(UserPreferences preferences)
    {
        if (string.IsNullOrWhiteSpace(preferences.DisplayName))
        {
            preferences.DisplayName = UserPreferences.DefaultDisplayName;
        }

        _preferences = preferences;
        var saved = true;
        try
        {
            PreferencesStore.Save(preferences);
        }
        catch
        {
            saved = false;
        }

        _network.UpdateIdentity(preferences.DisplayName, preferences.ShowMriTechFeatures);
        foreach (var status in ScanStatuses.Where(status => status.IsMine))
        {
            status.SenderName = preferences.DisplayName;
        }

        OnPropertyChanged(nameof(ShowMriTechFeatures));
        OnPropertyChanged(nameof(AlwaysOnTop));
        return saved;
    }

    private void SelectRecipient(RosterItem? recipient)
    {
        if (recipient is null)
        {
            return;
        }

        foreach (var item in Roster)
        {
            item.IsSelected = ReferenceEquals(item, recipient);
        }

        _selectedRecipient = recipient;
        OnPropertyChanged(nameof(SelectedRecipientName));
    }

    private async Task SendCurrentMessageAsync()
    {
        var draft = DraftMessage;
        var body = draft.Trim();
        if (body.Length == 0)
        {
            return;
        }

        var sent = await SendChatMessageAsync(body, "normal", requiresAcknowledgment: false);
        if (sent && DraftMessage == draft)
        {
            DraftMessage = "";
        }
    }

    private async Task SendQuickActionAsync(string? action)
    {
        if (action == "eta")
        {
            ScanEtaPromptRequested?.Invoke(this, EventArgs.Empty);
            return;
        }

        var (body, kind, requiresAcknowledgment) = action switch
        {
            "ready" => ("Ready for next patient", "ready", true),
            "inMagnet" => ("Patient is in the magnet", "patientInMagnet", false),
            _ => ("Ready for next patient", "ready", true)
        };

        await SendChatMessageAsync(body, kind, requiresAcknowledgment);
    }

    public async Task SendScanEtaAsync(int etaMinutes)
    {
        etaMinutes = Math.Clamp(etaMinutes, 1, 480);
        var body = $"Scan is estimated to complete in {etaMinutes} minute{(etaMinutes == 1 ? "" : "s")}.";
        await SendChatMessageAsync(body, "scanEta", requiresAcknowledgment: false, etaMinutes);
    }

    private async Task<bool> SendChatMessageAsync(string body, string kind, bool requiresAcknowledgment, int? etaMinutes = null)
    {
        var targetPeerIds = GetTargetPeerIds().ToList();
        var message = new ChatMessage
        {
            SenderId = _network.PeerId,
            SenderName = _preferences.DisplayName,
            SenderDeviceFingerprint = _network.DeviceFingerprint,
            RecipientId = _selectedRecipient.IsEveryone ? "*" : _selectedRecipient.PeerId,
            RecipientDeviceFingerprint = _selectedRecipient.IsEveryone ? "" : _selectedRecipient.DeviceFingerprint,
            Body = body,
            Kind = kind,
            RequiresAcknowledgment = requiresAcknowledgment,
            EtaMinutes = etaMinutes,
            SentAt = DateTimeOffset.Now
        };

        if (kind == "scanEta")
        {
            if (targetPeerIds.Count == 0)
            {
                AddMessage(ChatMessageModel.System("Scan ETA not sent — no other users detected online"));
                ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
                return false;
            }

            var etaResult = await _network.SendChatAsync(message, targetPeerIds);
            if (etaResult.Sent > 0)
            {
                AddOrUpdateScanEta(message, isMine: true, FormatDeliveryStatus(etaResult));
                return true;
            }

            AddMessage(ChatMessageModel.System("Scan ETA not delivered — no encrypted peer connection is available"));
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
            return false;
        }

        var model = ChatMessageModel.FromNetwork(message, isMine: true);
        model.ExpectedAcknowledgments = requiresAcknowledgment ? targetPeerIds.Count : 0;

        if (targetPeerIds.Count == 0)
        {
            model.DeliveryStatus = "Not sent — no other users detected online";
            AddMessage(model);
            ScrollToEndRequested?.Invoke(this, EventArgs.Empty);
            return false;
        }

        if (requiresAcknowledgment)
        {
            model.ExpectedAcknowledgmentIds.UnionWith(targetPeerIds);
            model.AcknowledgmentStatus = $"Waiting for acknowledgment (0/{targetPeerIds.Count})";
        }

        AddMessage(model);
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);

        var result = await _network.SendChatAsync(message, targetPeerIds);
        model.DeliveryStatus = FormatDeliveryStatus(result);

        if (requiresAcknowledgment)
        {
            model.ExpectedAcknowledgments = result.Sent;
            model.ExpectedAcknowledgmentIds.RemoveWhere(peerId => !result.DeliveredPeerIds.Contains(peerId));
            UpdateAcknowledgmentStatus(model);
        }

        return result.Sent > 0;
    }

    private static string FormatDeliveryStatus(SendResult result)
    {
        return result.Sent switch
        {
            0 => "Not delivered — no encrypted peer connection is available",
            var sent when result.Failed == 0 => $"Sent to {sent} recipient{(sent == 1 ? "" : "s")}",
            var sent => $"Sent to {sent}; failed for {result.Failed}"
        };
    }

    private IEnumerable<string> GetTargetPeerIds()
    {
        if (!_selectedRecipient.IsEveryone)
        {
            if (_selectedRecipient.IsOnline)
            {
                yield return _selectedRecipient.PeerId;
            }

            yield break;
        }

        foreach (var peer in Roster.Where(item => !item.IsEveryone && item.IsOnline))
        {
            yield return peer.PeerId;
        }
    }

    private void ReceiveChat(ChatMessage message)
    {
        if (message.Kind == "scanEta")
        {
            if (AddOrUpdateScanEta(message, isMine: false))
            {
                NotifyQuickMessageReceived();
            }

            return;
        }

        var model = ChatMessageModel.FromNetwork(message, isMine: false);
        AddMessage(model);
        ScrollToEndRequested?.Invoke(this, EventArgs.Empty);

        if (message.IsQuickAction)
        {
            NotifyQuickMessageReceived();
        }
    }

    private void NotifyQuickMessageReceived()
    {
        if (_preferences.PlayAlertSounds)
        {
            SystemSounds.Exclamation.Play();
        }

        QuickMessageReceived?.Invoke(this, EventArgs.Empty);
    }

    private async Task AcknowledgeAsync(ChatMessageModel? model)
    {
        if (model is null || model.Acknowledged || !model.CanAcknowledge)
        {
            return;
        }

        var acknowledgment = new AckMessage
        {
            MessageId = model.Id,
            AcknowledgedById = _network.PeerId,
            AcknowledgedByName = _preferences.DisplayName,
            AcknowledgedAt = DateTimeOffset.Now
        };

        var sent = await _network.SendAcknowledgmentAsync(acknowledgment, model.SenderId);
        if (!sent)
        {
            model.DeliveryStatus = "Acknowledgment could not be delivered";
            return;
        }

        model.Acknowledged = true;
        model.CanAcknowledge = false;
        model.AcknowledgmentStatus = $"Acknowledged at {acknowledgment.AcknowledgedAt.ToLocalTime():h:mm tt}";
    }

    private void ReceiveAcknowledgment(AckMessage acknowledgment)
    {
        var model = ChatMessages().FirstOrDefault(message => message.Id == acknowledgment.MessageId);
        if (model is null ||
            !model.IsMine ||
            !model.ExpectedAcknowledgmentIds.Contains(acknowledgment.AcknowledgedById) ||
            !model.AcknowledgedByIds.Add(acknowledgment.AcknowledgedById))
        {
            return;
        }

        model.AcknowledgedBy.Add(acknowledgment.AcknowledgedByName);
        UpdateAcknowledgmentStatus(model);
    }

    private static void UpdateAcknowledgmentStatus(ChatMessageModel model)
    {
        if (model.ExpectedAcknowledgments == 0)
        {
            model.AcknowledgmentStatus = "";
            return;
        }

        var acknowledged = model.AcknowledgedBy.Count;
        var names = string.Join(", ", model.AcknowledgedBy);
        model.AcknowledgmentStatus = acknowledged >= model.ExpectedAcknowledgments
            ? $"Acknowledged by all: {names}"
            : acknowledged == 0
                ? $"Waiting for acknowledgment (0/{model.ExpectedAcknowledgments})"
                : $"Acknowledged {acknowledged}/{model.ExpectedAcknowledgments}: {names}";
    }

    private void UpsertPeer(PeerInfo peer)
    {
        var existing = Roster.FirstOrDefault(item => item.PeerId == peer.PeerId);
        if (existing is null)
        {
            var supersededDevice = Roster.FirstOrDefault(item =>
                !item.IsEveryone &&
                item.PeerId != peer.PeerId &&
                !string.IsNullOrWhiteSpace(peer.DeviceFingerprint) &&
                string.Equals(item.DeviceFingerprint, peer.DeviceFingerprint, StringComparison.OrdinalIgnoreCase));
            if (supersededDevice is not null)
            {
                Roster.Remove(supersededDevice);
            }

            if (Roster.Count(item => !item.IsEveryone) >= MaxTrackedPeers)
            {
                var departedPeer = Roster.FirstOrDefault(item =>
                    !item.IsEveryone && !item.IsOnline && !ReferenceEquals(item, _selectedRecipient));
                if (departedPeer is null)
                {
                    return;
                }

                Roster.Remove(departedPeer);
            }

            var item = new RosterItem(peer.DisplayName)
            {
                PeerId = peer.PeerId,
                DeviceFingerprint = peer.DeviceFingerprint,
                IsOnline = true
            };

            var insertIndex = Roster.Count;
            for (var index = 1; index < Roster.Count; index++)
            {
                if (string.Compare(Roster[index].DisplayName, item.DisplayName, StringComparison.CurrentCultureIgnoreCase) > 0)
                {
                    insertIndex = index;
                    break;
                }
            }

            Roster.Insert(insertIndex, item);
            if (!_selectedRecipient.IsEveryone &&
                _selectedRecipient.PeerId != item.PeerId &&
                !string.IsNullOrWhiteSpace(item.DeviceFingerprint) &&
                string.Equals(_selectedRecipient.DeviceFingerprint, item.DeviceFingerprint, StringComparison.OrdinalIgnoreCase))
            {
                SelectRecipient(item);
            }
        }
        else
        {
            existing.DisplayName = peer.DisplayName;
            existing.IsOnline = true;
        }

        UpdateScanStatusSenderNames(peer);
        RefreshPresenceState();
    }

    private void UpdateScanStatusSenderNames(PeerInfo peer)
    {
        foreach (var status in ScanStatuses)
        {
            var sameDevice = !string.IsNullOrWhiteSpace(peer.DeviceFingerprint) &&
                             !string.IsNullOrWhiteSpace(status.SenderDeviceFingerprint) &&
                             string.Equals(
                                 peer.DeviceFingerprint,
                                 status.SenderDeviceFingerprint,
                                 StringComparison.OrdinalIgnoreCase);
            if (sameDevice || status.SenderId == peer.PeerId)
            {
                status.SenderName = peer.DisplayName;
            }
        }
    }

    private void MarkPeerOffline(string peerId)
    {
        var existing = Roster.FirstOrDefault(item => item.PeerId == peerId);
        if (existing is not null)
        {
            existing.IsOnline = false;
        }

        RefreshPresenceState();
    }

    private void RefreshPresenceState()
    {
        OnlineUserCount = Roster.Count(item => !item.IsEveryone && item.IsOnline);
        HasNoOnlineUsers = OnlineUserCount == 0;
        OnPropertyChanged(nameof(HasNoDetectedUsers));
    }

    private void InsertEmoji(string? emoji)
    {
        if (string.IsNullOrWhiteSpace(emoji))
        {
            return;
        }

        EmojiInsertRequested?.Invoke(this, emoji);
        IsEmojiPopupOpen = false;
    }
}
