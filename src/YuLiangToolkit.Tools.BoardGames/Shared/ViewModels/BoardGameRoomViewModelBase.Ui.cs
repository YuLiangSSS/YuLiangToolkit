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
    // ---------------------------------------------------------------- 主机：向客户端广播聊天

    /// <summary>主机把一条系统提示只广播给客户端（本机显示由调用方自己加）。</summary>
    private void HostBroadcastSystemChat(string text)
    {
        if (!IsHost || !IsOnline || _demoRoom) return;
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return;
        SendOnSession(s => s.BroadcastChatAsync(LocalName, trimmed, true));
    }

    // ---------------------------------------------------------------- 发送 / 工具

    private static void SendOnSessionCore(BoardRoomSession session, Func<BoardRoomSession, Task> send)
    {
        // 发送失败不该弹到界面上（对方可能已经掉了，StateChanged / MemberLeft 会给出提示）
        _ = Task.Run(async () =>
        {
            try { await send(session).ConfigureAwait(false); }
            catch { /* 忽略 */ }
        });
    }

    private void SendOnSession(Func<BoardRoomSession, Task> send)
    {
        var session = _session;
        if (session is null) return;
        SendOnSessionCore(session, send);
    }

    private Task UiRunAsync(Action action) => UiAsync(() => { action(); return Task.CompletedTask; });

    private static async Task SafeSendAsync(Func<Task> send)
    {
        try { await send().ConfigureAwait(false); } catch { /* 对方可能已经掉了 */ }
    }

    private static async Task DisposeSessionAsync(BoardRoomSession session)
    {
        try { await session.DisposeAsync().ConfigureAwait(false); } catch { /* 忽略 */ }
    }

    private void CopyToClipboard(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        try
        {
            Clipboard.SetText(text);
            SetNotice("已复制到剪贴板", "SuccessBrush");
        }
        catch (Exception ex)
        {
            SetNotice($"复制失败：{ex.Message}", "DangerBrush");
        }
    }

    private void InvalidateCommands()
    {
        try { CommandManager.InvalidateRequerySuggested(); } catch { /* 无头环境忽略 */ }
    }

    private void RebuildShareRows()
    {
        ShareRows.Clear();
        var session = _session;
        if (session is not null && session.IsHost)
        {
            var port = session.ListenPort;
            foreach (var address in session.ShareAddresses)
            {
                var text = RoomProtocol.WithPort(address.Text, port);
                if (text.Length == 0) continue;
                ShareRows.Add(new RoomShareRow
                {
                    AddressText = text,
                    DisplayText = text,
                    Family = address.Family,
                    InterfaceText = address.Interface + (address.IsRecommended ? "（推荐）" : ""),
                    IsRecommended = address.IsRecommended,
                });
            }
        }

        ShareRowsVisible.Clear();
        foreach (var row in ShareRows.Take(MaxShareRowsShown)) ShareRowsVisible.Add(row);

        OnPropertyChanged(nameof(HasShareRows));
        OnPropertyChanged(nameof(HasMoreShareRows));
        OnPropertyChanged(nameof(ShareMoreText));
        OnPropertyChanged(nameof(InviteText));
    }

    private void SetPendingWait(string type, string text)
    {
        _pendingWaitType = type;
        PendingWaitText = text;
        HasPendingWait = true;
    }

    private void ClearPendingWait()
    {
        _pendingWaitType = "";
        _hostWaitingType = "";
        _hostWaitingOpponentId = "";
        HasPendingWait = false;
        PendingWaitText = "";
    }

    private void ClearPendingPrompt()
    {
        _pendingRequestType = "";
        _pendingFromMemberId = "";
        _pendingFromName = "";
        HasPendingPrompt = false;
        PendingPromptText = "";
    }

    private void ClearPending()
    {
        ClearPendingPrompt();
        ClearPendingWait();
    }

    // ---------------------------------------------------------------- 状态维护 / 通知

    private void SetMode(BoardPlayMode mode)
    {
        if (_mode == mode)
        {
            RaiseAllDerived();
            return;
        }

        _mode = mode;
        RaiseAllDerived();
        try { OnModeChanged(); }
        catch (Exception ex) { SetNoticeInternal($"刷新界面状态失败：{ex.Message}", "DangerBrush"); }
    }

    /// <summary>把「所有跟房间 / 席位 / 成员 / 对局状态有关的派生属性」都通知一遍。</summary>
    private void RaiseAllDerived()
    {
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(IsLocalMode));
        OnPropertyChanged(nameof(IsHost));
        OnPropertyChanged(nameof(IsClient));
        OnPropertyChanged(nameof(IsDemoRoom));
        OnPropertyChanged(nameof(IsOnline));
        OnPropertyChanged(nameof(CanJoin));
        OnPropertyChanged(nameof(HasPeer));
        OnPropertyChanged(nameof(IsReconnecting));
        OnPropertyChanged(nameof(ReconnectStatusText));
        OnPropertyChanged(nameof(IsGameRunning));
        OnPropertyChanged(nameof(IsGamePaused));
        OnPropertyChanged(nameof(GamePauseStatusText));
        OnPropertyChanged(nameof(ShowJoinControls));
        OnPropertyChanged(nameof(CanLeaveRoom));
        OnPropertyChanged(nameof(LeaveRoomText));
        OnPropertyChanged(nameof(ModeBadgeText));
        OnPropertyChanged(nameof(ModeBadgeBrushKey));
        OnPropertyChanged(nameof(ConnectionSummary));
        OnPropertyChanged(nameof(LocalSideText));
        OnPropertyChanged(nameof(PeerSideText));

        OnPropertyChanged(nameof(Members));
        OnPropertyChanged(nameof(MemberCountText));
        OnPropertyChanged(nameof(LocalMemberId));
        OnPropertyChanged(nameof(IsSeatedPlayer));
        OnPropertyChanged(nameof(IsSpectator));
        OnPropertyChanged(nameof(LocalSide));
        OnPropertyChanged(nameof(SeatOneSide));
        OnPropertyChanged(nameof(SeatTwoSide));
        OnPropertyChanged(nameof(SeatOneSideText));
        OnPropertyChanged(nameof(SeatTwoSideText));
        OnPropertyChanged(nameof(SeatOneName));
        OnPropertyChanged(nameof(SeatTwoName));
        OnPropertyChanged(nameof(SeatOneOnline));
        OnPropertyChanged(nameof(SeatTwoOnline));
        OnPropertyChanged(nameof(SeatOneOnlineText));
        OnPropertyChanged(nameof(SeatTwoOnlineText));
        OnPropertyChanged(nameof(MyRoleText));
        OnPropertyChanged(nameof(SeatStatusText));
        OnPropertyChanged(nameof(SpectatorHintText));

        OnPropertyChanged(nameof(HostControlsVisible));
        OnPropertyChanged(nameof(CanEditSeats));
        OnPropertyChanged(nameof(CanStartNextGame));
        OnPropertyChanged(nameof(StartNextGameText));
        OnPropertyChanged(nameof(ShowStartNextGameButton));
        OnPropertyChanged(nameof(CanAbortGame));
        OnPropertyChanged(nameof(IsAbortConfirming));
        OnPropertyChanged(nameof(AbortGameText));
        OnPropertyChanged(nameof(ShowPlayerActions));

        OnPropertyChanged(nameof(SelectedSeatOneOption));
        OnPropertyChanged(nameof(SelectedSeatTwoOption));
        OnPropertyChanged(nameof(SelectedAutoRotateMode));
        OnPropertyChanged(nameof(SelectedAutoPickMode));
        OnPropertyChanged(nameof(AutoRotateEnabled));
        OnPropertyChanged(nameof(AutoRotateHintText));

        OnPropertyChanged(nameof(HasShareRows));
        OnPropertyChanged(nameof(HasMoreShareRows));
        OnPropertyChanged(nameof(ShareMoreText));
        OnPropertyChanged(nameof(InviteText));
        OnPropertyChanged(nameof(CanSendChat));
        OnPropertyChanged(nameof(PendingWaitText));
        InvalidateCommands();
    }

    // ---------------------------------------------------------------- 子类钩子安全调用

    private void SafeHook(Action hook)
    {
        try { hook(); }
        catch (Exception ex) { SetNoticeInternal($"刷新棋局状态失败：{ex.Message}", "DangerBrush"); }
    }

    private string? ValidateHostStartSafe()
    {
        try { return ValidateHostStart(); }
        catch (Exception ex) { return $"开局校验出错：{ex.Message}"; }
    }

    private static string SafeGetSide(Func<string> getter)
    {
        try { return (getter() ?? "").Trim(); }
        catch { return ""; }
    }

    // ---------------------------------------------------------------- 演示房间（YLT_BOARD_DEMO_ROOM）

    /// <summary>
    /// 演示房间初始化：只填「权威模型 + 界面集合」，<b>不回调任何 virtual 钩子</b>
    /// （它在子类构造函数里被 <see cref="AttachRoomConfig"/> 调起，那时子类字段可能还没初始化好）。
    /// </summary>
    private void InitDemoRoomIfNeeded()
    {
        if (DemoRoomEnv.Length == 0 || _demoInitialized) return;
        _demoInitialized = true;
        _demoRoom = true;

        var spectator = DemoRoomEnv == "spectator";
        var hostId = BoardRoomSession.HostMemberId;
        const string mingId = "m1";      // 小明
        const string gangId = "m2";      // 小刚（已打 1 局）
        const string hongId = "m3";      // 小红（没上过场，观战）
        _demoLocalMemberId = spectator ? hongId : hostId;

        var hostName = string.IsNullOrWhiteSpace(PlayerName) ? "房主" : PlayerName.Trim();

        lock (_roomGate)
        {
            _roomMembers.Clear();
            _roomMembers[hostId] = new BoardMemberInfo
            {
                MemberId = hostId, Name = hostName, IsHost = true, IsOnline = true,
                GamesPlayed = 1, JoinOrder = 0,
            };
            _roomMembers[mingId] = new BoardMemberInfo
            {
                MemberId = mingId, Name = "小明", IsHost = false, IsOnline = true,
                GamesPlayed = 1, JoinOrder = 1,
            };
            _roomMembers[gangId] = new BoardMemberInfo
            {
                MemberId = gangId, Name = "小刚", IsHost = false, IsOnline = true,
                GamesPlayed = 1, JoinOrder = 2,
            };
            _roomMembers[hongId] = new BoardMemberInfo
            {
                MemberId = hongId, Name = "小红", IsHost = false, IsOnline = true,
                GamesPlayed = 0, JoinOrder = 3,
            };

            // 房主默认坐席：按游戏的「房主执子」偏好；取不到就坐先手位
            var firstSide = SafeGetSide(() => FirstSeatSide);
            var preferred = SafeGetSide(() => PreferredHostSeatSide);
            if (preferred.Length == 0) preferred = firstSide;
            _seatOneMemberId = "";
            _seatTwoMemberId = "";
            if (firstSide.Length > 0 && !string.Equals(preferred, firstSide, StringComparison.Ordinal))
            {
                _seatOneMemberId = mingId;
                _seatTwoMemberId = hostId;
            }
            else
            {
                _seatOneMemberId = hostId;
                _seatTwoMemberId = mingId;
            }

            _autoRotateMode = BoardAutoRotateMode.LoserOut;
            _autoPickMode = BoardAutoPickMode.Rotation;
            _hasPlayedGame = true;
            _finishedNotified = false;
        }

        // 注意：这里在子类构造函数里（AttachRoomConfig 触发），只直接改字段、不调 virtual 钩子
        _mode = spectator ? BoardPlayMode.Client : BoardPlayMode.Host;
        SyncMembersView();
        RebuildSeatChoices();
        SetNoticeInternal(spectator
            ? "演示房间（观战视角）：你在观战，等房主安排上场"
            : "演示房间（房主视角）：安排席位 / 自动轮换后点「开始下一局」", "TextSecondaryBrush");
        AddChatItem(BoardChatItem.System(spectator
            ? "演示房间：你是观战者（YLT_BOARD_DEMO_ROOM=spectator）"
            : "演示房间：4 人房，房主 + 小明在场上（YLT_BOARD_DEMO_ROOM=1）"));
        RaiseAllDerived();
    }

    // ---------------------------------------------------------------- 命令

    /// <summary>房主：交换两个席位。</summary>
    public RelayCommand SwapSeatsCommand { get; }

    /// <summary>房主：清空两个席位。</summary>
    public RelayCommand ClearSeatsCommand { get; }

    /// <summary>房主：开始（下一）局。</summary>
    public RelayCommand StartNextGameCommand { get; }

    /// <summary>房主：结束本局（作废），需要点两次确认。</summary>
    public RelayCommand AbortGameCommand { get; }

    /// <summary>开房间（主机）。</summary>
    public AsyncRelayCommand StartHostCommand { get; }

    /// <summary>加入别人的房间。</summary>
    public AsyncRelayCommand JoinRoomCommand { get; }

    /// <summary>离开房间（停止监听 / 断开连接 / 停止重连）。</summary>
    public AsyncRelayCommand LeaveRoomCommand { get; }

    /// <summary>同机双人。</summary>
    public RelayCommand StartLocalCommand { get; }

    /// <summary>同意别人的请求（悔棋 / 求和 / 再来一局）。</summary>
    public RelayCommand AcceptPendingCommand { get; }

    /// <summary>拒绝别人的请求。</summary>
    public RelayCommand RejectPendingCommand { get; }

    /// <summary>发送聊天。</summary>
    public RelayCommand SendChatCommand { get; }

    /// <summary>清空聊天记录。</summary>
    public RelayCommand ClearChatCommand { get; }

    /// <summary>复制邀请文案。</summary>
    public RelayCommand CopyInviteCommand { get; }

    /// <summary>复制指定文本（CommandParameter = 要复制的文本）。</summary>
    public RelayCommand CopyTextCommand { get; }

    // ---------------------------------------------------------------- 生命周期

    /// <summary>工具被切走 / 关闭：停掉房间、取消自动重连并停掉状态刷新定时器（配置由基类 Flush）。</summary>
    protected override void OnClosed()
    {
        base.OnClosed();
        _closed = true;
        if (IsDemoRoom) return;
        CancelReconnect();                               // 关工具 = 放弃重连，循环不得再动界面
        _statusTimer?.Stop();
        var session = _session;
        _session = null;
        if (session is not null)
        {
            _ = Task.Run(async () =>
            {
                try { await session.StopAsync("工具已关闭").ConfigureAwait(false); } catch { /* 忽略 */ }
                try { await session.DisposeAsync().ConfigureAwait(false); } catch { /* 忽略 */ }
            });
        }
    }
}
