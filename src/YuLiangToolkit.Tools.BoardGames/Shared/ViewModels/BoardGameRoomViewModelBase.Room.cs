using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Net;
using YuLiangToolkit.Tools.BoardGames.Shared;

namespace YuLiangToolkit.Tools.BoardGames.Shared.ViewModels;

public abstract partial class BoardGameRoomViewModelBase
{
    // ---------------------------------------------------------------- 房间 / 连接状态

    /// <summary>当前玩法。</summary>
    public BoardPlayMode Mode => _mode;

    /// <summary>同机双人。</summary>
    public bool IsLocalMode => _mode == BoardPlayMode.Local;

    /// <summary>本端是主机（房主）。demo 房间（YLT_BOARD_DEMO_ROOM=1）也算。</summary>
    public bool IsHost => _mode == BoardPlayMode.Host;

    /// <summary>本端是客户端。</summary>
    public bool IsClient => _mode == BoardPlayMode.Client;

    /// <summary>在线：主机监听中 / 客户端握手完成（断线重连期间是 false，看 <see cref="IsReconnecting"/>）。</summary>
    public bool IsOnline => _demoRoom || _session?.IsOnline == true;

    /// <summary>是不是 YLT_BOARD_DEMO_ROOM 生效的演示房间（不联网；游戏侧据此只注入演示棋、跳过同机双人）。</summary>
    public bool IsDemoRoom => _demoRoom;

    /// <summary>还没在线、不在重连、也不在开房/连接中（三个「进入房间」按钮的可用条件）。</summary>
    public bool CanJoin => !IsOnline && !IsReconnecting && !_isRoomBusy
                           && _mode is not (BoardPlayMode.Host or BoardPlayMode.Client);

    /// <summary>开房 / 连接中（按钮禁用，防连点）。</summary>
    public bool IsRoomBusy
    {
        get => _isRoomBusy;
        private set
        {
            if (!Set(ref _isRoomBusy, value)) return;
            OnPropertyChanged(nameof(CanJoin));
            InvalidateCommands();
        }
    }

    /// <summary>房间里有没有别的在线成员（兼容旧 API；多客户端语义 = 至少一个客户端在线）。</summary>
    public bool HasPeer
    {
        get => _demoRoom || _hasPeer;
        private set
        {
            if (!Set(ref _hasPeer, value)) return;
            OnPropertyChanged(nameof(PeerSideText));
            OnPropertyChanged(nameof(IsGamePaused));
            OnPropertyChanged(nameof(GamePauseStatusText));
        }
    }

    /// <summary>
    /// 客户端正在自动重连：<see cref="Mode"/> 仍保持 <see cref="BoardPlayMode.Client"/>，
    /// 但 <see cref="IsOnline"/> 为 false、棋盘只读、不能重复点加入；点「离开房间」= 停止重连。
    /// <para>设了 <c>YLT_BOARD_DEMO_PAUSE=1</c> 时恒为 true（仅截图演示）。</para>
    /// </summary>
    public bool IsReconnecting
    {
        get => DemoPaused || _isReconnecting;
        private set
        {
            if (!Set(ref _isReconnecting, value)) return;
            RaiseAllDerived();
        }
    }

    /// <summary>重连进度文案，例如「连接断开，正在重连（第 3 次）…」；没在重连时为空。</summary>
    public string ReconnectStatusText
    {
        get => DemoPaused ? "正在重连（第 3 次，还剩 25 次）…" : _reconnectStatusText;
        private set => Set(ref _reconnectStatusText, value);
    }

    /// <summary>当前棋局状态（子类没实现好 / 抛异常时按「未开始」处理，不让界面崩）。</summary>
    private BoardGameStatus CurrentGameStatus()
    {
        try { return ReportGameStatus(); }
        catch { return default; }
    }

    /// <summary>本局正在进行中（已开始、还没结束）。</summary>
    public bool IsGameRunning
    {
        get
        {
            var status = CurrentGameStatus();
            return status.Started && !status.Over;
        }
    }

    /// <summary>
    /// 对局暂停：演示开关 / 客户端重连中 / 对局进行中但席位上有人掉线或席位空着。
    /// 观战者掉线不影响；房主换人 / 作废 / 重开会解除。
    /// </summary>
    public bool IsGamePaused
    {
        get
        {
            if (DemoPaused) return true;
            if (IsReconnecting) return true;
            if (IsLocalMode || _demoRoom) return false;
            var status = CurrentGameStatus();
            if (!status.Started || status.Over) return false;
            var oneId = _seatOneMemberId;
            var twoId = _seatTwoMemberId;
            if (oneId.Length == 0 || twoId.Length == 0) return true;
            return !IsMemberOnline(oneId) || !IsMemberOnline(twoId);
        }
    }

    /// <summary>暂停时给界面看的一句人话（没暂停时为空）。</summary>
    public string GamePauseStatusText
    {
        get
        {
            if (DemoPaused) return "对局暂停 · 等待对方重连";
            if (!IsGamePaused) return "";
            if (IsReconnecting) return "对局暂停 · 连接断开，正在重连…";
            if (_seatOneMemberId.Length == 0 || _seatTwoMemberId.Length == 0)
                return "对局暂停 · 席位空着，等待房主安排上场";
            return "对局暂停 · 等席上的玩家重连回来";
        }
    }

    /// <summary>「开房 / 加入房间」输入区要不要显示（在线、房间开着、重连中都不显示）。</summary>
    public bool ShowJoinControls => !IsOnline && !IsReconnecting
                                    && _mode is not (BoardPlayMode.Host or BoardPlayMode.Client);

    /// <summary>有没有可离开的房间 / 可停止的重连。</summary>
    public bool CanLeaveRoom => IsOnline || IsReconnecting;

    /// <summary>离开按钮的文案：重连中是「停止重连」，其它时候是「离开房间」。</summary>
    public string LeaveRoomText => IsReconnecting ? "停止重连" : "离开房间";

    /// <summary>兼容旧界面：房间里另一个人的名字（客户端=房主；主机=对手/第一个在线成员）。</summary>
    public string PeerName
    {
        get => _peerName;
        private set
        {
            if (!Set(ref _peerName, value)) return;
            OnPropertyChanged(nameof(PeerSideText));
            OnPropertyChanged(nameof(ConnectionSummary));
        }
    }

    /// <summary>状态徽标文案。</summary>
    public string ModeBadgeText => IsReconnecting
        ? "◌ 正在重连…"
        : _mode switch
        {
            BoardPlayMode.Local => "● 同机双人",
            BoardPlayMode.Host => IsOnline ? (IsGamePaused ? "● 对局暂停" : "● 房间开着") : "○ 未连接",
            BoardPlayMode.Client => IsOnline ? (IsSeatedPlayer ? "● 对局中" : "● 观战中") : "○ 未连接",
            _ => "○ 未连接",
        };

    /// <summary>状态徽标要用的画刷资源名（RoomPanel 用 DataTrigger 映射）。</summary>
    public string ModeBadgeBrushKey => IsReconnecting || IsGamePaused
        ? "DangerBrush"
        : _mode == BoardPlayMode.Local || IsOnline ? "SuccessBrush" : "TextSecondaryBrush";

    /// <summary>一行连接摘要：本机监听地址 / 房间人数 / 延迟 / 重连进度。</summary>
    public string ConnectionSummary
    {
        get
        {
            if (_demoRoom)
                return IsHost ? "演示房间：房主视角（不联网，YLT_BOARD_DEMO_ROOM=1）" : "演示房间：观战视角（不联网）";
            if (IsReconnecting)
                return ReconnectStatusText.Length > 0 ? ReconnectStatusText : "连接断开，正在自动重连…";

            var session = _session;
            return _mode switch
            {
                BoardPlayMode.Host when session is not null => session.IsOnline
                    ? $"本机监听 {session.ListenText}（真实端口 {session.ListenPort}）　房间 {Members.Count} / {BoardRoomSession.MaxMembers} 人"
                      + (HasPeer ? $"　延迟 {session.LatencyMs} ms" : "　等别人加入")
                    : "正在开房间…",
                BoardPlayMode.Client when session is not null => session.IsOnline
                    ? $"已连接 {HostMemberName}　延迟 {session.LatencyMs} ms　房间 {Members.Count} / {BoardRoomSession.MaxMembers} 人"
                    : "正在连接…",
                BoardPlayMode.Client => "连接已断开",
                BoardPlayMode.Local => "两个人轮流用这一台电脑操作",
                _ => "未连接（可以开房间、加入房间，或同机双人）",
            };
        }
    }

    /// <summary>我方执子文案（RoomPanel 用；游戏界面请用 <see cref="MyRoleText"/>）。</summary>
    public string LocalSideText => _mode switch
    {
        BoardPlayMode.Local => "同机轮流（换手）",
        BoardPlayMode.Offline => "我方：未定",
        _ => LocalSide.Length > 0
            ? $"我方：{SideDisplayName(LocalSide)}"
            : IsOnline ? "我方：观战中" : "我方：未定",
    };

    /// <summary>对方执子文案（RoomPanel 用）。</summary>
    public string PeerSideText
    {
        get
        {
            if (_mode == BoardPlayMode.Local) return "同机轮流（换手）";
            if (_mode == BoardPlayMode.Offline) return "对方：未定";
            if (!IsOnline) return IsClient ? "房主：已断开" : "对方：未定";
            if (IsSeatedPlayer)
            {
                var opponentId = OtherSeatMemberId(LocalMemberId);
                if (opponentId.Length == 0) return "对手：空位";
                var name = MemberDisplayName(opponentId);
                return name.Length > 0 ? $"对手：{name}" : "对手：未定";
            }
            return "对手：—（你在观战）";
        }
    }

    /// <summary>最近一条系统提示。</summary>
    public string NoticeText
    {
        get => _noticeText;
        private set => Set(ref _noticeText, value);
    }

    /// <summary>提示要用的画刷资源名（RoomPanel 用 DataTrigger 映射）。</summary>
    public string NoticeBrushKey
    {
        get => _noticeBrushKey;
        private set => Set(ref _noticeBrushKey, value);
    }

    // ---------------------------------------------------------------- 地址分享

    /// <summary>主机开房后的「地址:端口」若干行（客户端 / 离线时为空）。</summary>
    public ObservableCollection<RoomShareRow> ShareRows { get; } = new();

    private const int MaxShareRowsShown = 3;

    /// <summary>房间卡实际显示的那几行地址（前 3 行）。</summary>
    public ObservableCollection<RoomShareRow> ShareRowsVisible { get; } = new();

    /// <summary>有没有可分享的地址。</summary>
    public bool HasShareRows => ShareRows.Count > 0;

    /// <summary>地址太多、被折叠掉了一部分。</summary>
    public bool HasMoreShareRows => ShareRows.Count > MaxShareRowsShown;

    /// <summary>被折叠时的提示文案。</summary>
    public string ShareMoreText => HasMoreShareRows
        ? $"…另外 {ShareRows.Count - MaxShareRowsShown} 个地址已折叠；点「复制邀请」会把推荐地址一起发过去"
        : "";

    /// <summary>一键邀请文案（含地址:端口；没有可分享地址时为空）。</summary>
    public string InviteText
    {
        get
        {
            if (ShareRows.Count == 0) return "";
            var row = ShareRows.FirstOrDefault(r => r.IsRecommended && !r.IsIpv6)
                      ?? ShareRows.FirstOrDefault(r => !r.IsIpv6)
                      ?? ShareRows[0];
            return $"来联机下{GameName}！我开好房间了，地址：{row.AddressText}";
        }
    }

    // ---------------------------------------------------------------- 聊天

    /// <summary>房间聊天记录（系统提示也在里面，用灰字）。</summary>
    public ObservableCollection<BoardChatItem> ChatItems { get; } = new();

    /// <summary>聊天输入框内容。</summary>
    public string ChatText
    {
        get => _chatText;
        set
        {
            if (!Set(ref _chatText, value)) return;
            OnPropertyChanged(nameof(CanSendChat));
            InvalidateCommands();
        }
    }

    /// <summary>可以发送聊天（在线 + 非空）。</summary>
    public bool CanSendChat => IsOnline && ChatText.Trim().Length > 0;

    /// <summary>往聊天记录里加一条系统提示（灰字，只在本端显示）。可从任意线程调用。</summary>
    public void AppendSystemChat(string text) => AppendNoticeChat(text, alsoNotice: false);

    /// <summary>加一条系统提示，同时更新状态栏提示（只在本端显示）。</summary>
    public void AppendNoticeChat(string text) => AppendNoticeChat(text, alsoNotice: true);

    private void AppendNoticeChat(string text, bool alsoNotice)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return;
        Ui(() =>
        {
            AddChatItem(BoardChatItem.System(trimmed));
            if (alsoNotice) SetNoticeInternal(trimmed, "TextSecondaryBrush");
        });
    }

    /// <summary>清空聊天记录（切模式 / 重新开房时也用它）。</summary>
    public void ResetChat() => Ui(() => ChatItems.Clear());

    private void AddChatItem(BoardChatItem item)
    {
        ChatItems.Add(item);
        while (ChatItems.Count > MaxChatItems) ChatItems.RemoveAt(0);
    }

    private void SendChat()
    {
        var text = ChatText.Trim();
        if (text.Length == 0) return;
        if (!IsOnline)
        {
            SetNotice("还没进房间，发不了聊天", "DangerBrush");
            return;
        }

        ChatText = "";
        AddChatItem(BoardChatItem.Chat(LocalName, text, isSelf: true));
        if (_demoRoom) return;
        if (IsHost) SendOnSession(s => s.BroadcastChatAsync(LocalName, text, false));
        else SendOnSession(s => s.SendChatAsync(text));
    }

    /// <summary>
    /// 主机往聊天里发一条系统提示：本机加一条，并广播给所有客户端（客户端也当成系统聊天显示）。
    /// 客户端调用 = 只在本机加一条（不会往上发）。
    /// </summary>
    protected void AnnounceSystemChat(string text)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return;
        Ui(() =>
        {
            AddChatItem(BoardChatItem.System(trimmed));
            if (IsHost && IsOnline && !_demoRoom)
                SendOnSession(s => s.BroadcastChatAsync(LocalName, trimmed, true));
        });
    }

    // ---------------------------------------------------------------- 成员列表（公开给界面）

    /// <summary>房间成员列表（房主在第一位，其余按进房顺序；原地更新）。</summary>
    public ObservableCollection<BoardMemberItem> Members { get; } = new();

    /// <summary>人数文案：「3 / 16 人」。</summary>
    public string MemberCountText => $"{Members.Count} / {BoardRoomSession.MaxMembers} 人";

    /// <summary>本端成员 id：房主固定 <c>host</c>，客户端为主机分配的 id；离线 / 未进房为空。</summary>
    public string LocalMemberId
    {
        get
        {
            if (IsLocalMode || !IsOnline) return "";
            if (IsHost) return BoardRoomSession.HostMemberId;
            if (_demoRoom) return _demoLocalMemberId;
            var id = _session?.LocalMemberId ?? "";
            return id.Length > 0 ? id : _lastMemberId;
        }
    }

    /// <summary>本端是不是正坐在某个上场席位上（在线 && 坐席）。</summary>
    public bool IsSeatedPlayer
    {
        get
        {
            if (IsLocalMode || !IsOnline) return false;
            var me = LocalMemberId;
            if (me.Length == 0) return false;
            return string.Equals(me, _seatOneMemberId, StringComparison.Ordinal)
                   || string.Equals(me, _seatTwoMemberId, StringComparison.Ordinal);
        }
    }

    /// <summary>本端是不是观战（在线 && 没坐席位）。</summary>
    public bool IsSpectator => !IsLocalMode && IsOnline && !IsSeatedPlayer;

    /// <summary>
    /// 本端执哪一边：<b>只有「联机 && 坐在席位上」才返回边字符串</b>（<c>black</c>/<c>white</c>/<c>red</c>）；
    /// 观战 / 同机双人 / 离线 / 未入座一律空字符串。
    /// </summary>
    public string LocalSide
    {
        get
        {
            if (IsLocalMode || !IsOnline) return "";
            var me = LocalMemberId;
            if (me.Length == 0) return "";
            if (string.Equals(me, _seatOneMemberId, StringComparison.Ordinal)) return SeatOneSide;
            if (string.Equals(me, _seatTwoMemberId, StringComparison.Ordinal)) return SeatTwoSide;
            return "";
        }
    }

    /// <summary>先手位执哪边（五子棋 = 黑棋，象棋 = 红方）。</summary>
    public string SeatOneSide => FirstSeatSide;

    /// <summary>后手位执哪边。</summary>
    public string SeatTwoSide => OppositeSide(FirstSeatSide);

    /// <summary>先手位文案，例如「先手位（黑棋）」。</summary>
    public string SeatOneSideText => $"先手位（{SideDisplayName(SeatOneSide)}）";

    /// <summary>后手位文案，例如「后手位（白棋）」。</summary>
    public string SeatTwoSideText => $"后手位（{SideDisplayName(SeatTwoSide)}）";

    /// <summary>先手位上的成员名（空位 = "空位"）。</summary>
    public string SeatOneName => MemberDisplayName(_seatOneMemberId);

    /// <summary>后手位上的成员名。</summary>
    public string SeatTwoName => MemberDisplayName(_seatTwoMemberId);

    /// <summary>先手位上的成员在不在线（空位 = false）。</summary>
    public bool SeatOneOnline => _seatOneMemberId.Length > 0 && IsMemberOnline(_seatOneMemberId);

    /// <summary>后手位上的成员在不在线。</summary>
    public bool SeatTwoOnline => _seatTwoMemberId.Length > 0 && IsMemberOnline(_seatTwoMemberId);

    /// <summary>先手位状态文案（在线 / 离线 / 空位）。</summary>
    public string SeatOneOnlineText => _seatOneMemberId.Length == 0 ? "空位" : SeatOneOnline ? "在线" : "离线";

    /// <summary>后手位状态文案。</summary>
    public string SeatTwoOnlineText => _seatTwoMemberId.Length == 0 ? "空位" : SeatTwoOnline ? "在线" : "离线";

    /// <summary>
    /// 本端身份一句话（醒目展示）：「房主 · 先手位（黑棋）」/「观战中」/「同机双人」/「未进房间」。
    /// </summary>
    public string MyRoleText
    {
        get
        {
            if (IsLocalMode) return "同机双人";
            if (!IsOnline) return "未进房间";
            var me = LocalMemberId;
            var seat = "";
            if (me.Length > 0)
            {
                if (string.Equals(me, _seatOneMemberId, StringComparison.Ordinal)) seat = SeatOneSideText;
                else if (string.Equals(me, _seatTwoMemberId, StringComparison.Ordinal)) seat = SeatTwoSideText;
            }
            if (IsSeatedPlayer)
                return (IsHost ? "房主" : "选手") + " · " + seat;
            return IsHost ? "房主 · 观战中" : "观战中";
        }
    }

    /// <summary>
    /// 本端情况一句话（灰字）：等待房主安排 / 你在先手位… / 观战中…。
    /// </summary>
    public string SeatStatusText
    {
        get
        {
            if (IsReconnecting) return "连接断开，正在自动重连…";
            if (IsLocalMode) return "同机双人：两个人轮流用这一台电脑";
            if (!IsOnline) return "还没进入房间：开个房间等别人加入，或加入别人的房间";

            var status = CurrentGameStatus();
            var running = status.Started && !status.Over;
            var me = LocalMemberId;
            var seat = "";
            if (me.Length > 0 && string.Equals(me, _seatOneMemberId, StringComparison.Ordinal)) seat = SeatOneSideText;
            else if (me.Length > 0 && string.Equals(me, _seatTwoMemberId, StringComparison.Ordinal)) seat = SeatTwoSideText;

            if (IsSeatedPlayer)
            {
                if (running)
                    return IsGamePaused ? $"你在{seat}，对局暂停中（有人掉线 / 席位空着）" : $"你在{seat}，对局进行中";
                if (IsHost)
                    return $"你在{seat}，点「{StartNextGameText}」开始这一局";
                return $"你在{seat}，等房主点「{StartNextGameText}」";
            }

            if (IsHost) return "你在观战；点上面的席位下拉安排下一局上场的两个人";
            return "你在观战，等房主安排上场；可以看棋、聊天。";
        }
    }

    /// <summary>观战提示一句话（客户端 / 房主自己不下场时显示在 RosterPanel 里）。</summary>
    public string SpectatorHintText => IsHost
        ? "你在观战；用上面的席位下拉安排下一局上场的人（也可以把自己排上去）。"
        : "你在观战，等房主安排上场；可以看棋、聊天。";
}
