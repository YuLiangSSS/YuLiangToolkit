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
    // ---------------------------------------------------------------- 会话事件接线

    private void WireSession(BoardRoomSession session)
    {
        _clientOnline = false;
        session.StateChanged += () => OnSessionStateChanged(session);

        // 主机事件（网络线程：同步更新权威模型！界面随后 Ui 刷新）
        session.MemberJoined += info => OnHostMemberJoined(session, info);
        session.MemberLeft += (info, kind, reason) => OnHostMemberLeft(session, info, kind, reason);
        session.MemberReconnected += info => OnHostMemberReconnected(session, info);
        session.MemberUpdated += info => OnHostMemberUpdated(session, info);

        session.ChatReceived += (memberId, name, text, isSystem) =>
            UiForSession(session, () => OnChatReceived(memberId, name, text, isSystem));
        session.RequestReceived += (fromMemberId, fromName, type, payload) =>
            UiForSession(session, () => HandleIncomingRequest(fromMemberId, fromName, type, payload));
        session.ResponseReceived += (fromMemberId, type, accept, payload) =>
            UiForSession(session, () => HandleIncomingResponse(fromMemberId, type, accept));
        session.ActionReceived += (memberId, type, payload) =>
            UiForSession(session, () => HandleRemoteAction(memberId, type, payload));
        session.StateReceived += wrapped => UiForSession(session, () => ApplyStateEnvelope(wrapped));
    }

    /// <summary>只在「事件来自当前这一次会话」时才在 UI 线程执行（旧会话的余波全部丢掉）。</summary>
    private void UiForSession(BoardRoomSession session, Action action)
    {
        Ui(() =>
        {
            if (!ReferenceEquals(_session, session)) return;
            try { action(); }
            catch (Exception ex)
            {
                // 子类钩子 / 我们的处理抛异常不能把联机流程弄断
                SetNoticeInternal($"房间操作出错：{ex.Message}", "DangerBrush");
            }
        });
    }

    /// <summary>会话状态变化（后台线程）：主机只刷新界面；客户端在这里发现「断线了」并决定要不要重连。</summary>
    private void OnSessionStateChanged(BoardRoomSession session)
    {
        if (!ReferenceEquals(_session, session)) return;

        if (session.IsHost)
        {
            UiForSession(session, RaiseAllDerived);
            return;
        }

        if (session.IsClientConnected)
        {
            _clientOnline = true;
            UiForSession(session, RaiseAllDerived);
            return;
        }

        if (!_clientOnline) return;                      // 本来就没连上（开房/重连尝试中），不重复处理
        _clientOnline = false;
        var kind = session.LastDisconnectKind;
        var reason = session.LastDisconnectReason;
        UiForSession(session, () => HandleClientDisconnected(session, kind, reason));
    }

    // ---------------------------------------------------------------- 主机：成员事件（同步改权威模型）

    private void OnHostMemberJoined(BoardRoomSession session, BoardMemberInfo info)
    {
        if (!ReferenceEquals(_session, session)) return;
        UpsertMember(info, online: true);

        // 网络线程：先不要广播（welcome 会带最新状态给新人），界面刷新与广播都排到 UI 线程
        UiForSession(session, () =>
        {
            SyncMembersView();
            RebuildSeatChoices();
            RaiseAllDerived();
            var name = NameOfMember(info.MemberId);
            var text = $"{name} 加入了房间（{Members.Count} / {BoardRoomSession.MaxMembers} 人）";
            SetNoticeInternal(text, "SuccessBrush");
            AddChatItem(BoardChatItem.System(text));
            HostBroadcastSystemChat(text);
            SafeHook(OnPeerJoined);
            SafeHook(OnMembersChanged);
            BroadcastState();
        });
    }

    private void OnHostMemberLeft(BoardRoomSession session, BoardMemberInfo info, BoardDisconnectKind kind, string reason)
    {
        if (!ReferenceEquals(_session, session)) return;

        var byBye = kind == BoardDisconnectKind.PeerBye;
        var name = "";
        var seatChanged = false;
        lock (_roomGate)
        {
            if (_roomMembers.TryGetValue(info.MemberId, out var member))
            {
                name = string.IsNullOrWhiteSpace(member.Name) ? info.MemberId : member.Name;
                if (byBye)
                {
                    _roomMembers.Remove(info.MemberId);
                    if (string.Equals(_seatOneMemberId, info.MemberId, StringComparison.Ordinal))
                    {
                        _seatOneMemberId = "";
                        seatChanged = true;
                    }
                    if (string.Equals(_seatTwoMemberId, info.MemberId, StringComparison.Ordinal))
                    {
                        _seatTwoMemberId = "";
                        seatChanged = true;
                    }
                }
                else
                {
                    member.IsOnline = false;
                }
            }
        }

        UiForSession(session, () =>
        {
            ClearPendingForMember(info.MemberId);
            SyncMembersView();
            RebuildSeatChoices();
            RaiseAllDerived();
            var text = byBye
                ? $"{name} 离开了房间"
                : $"{name} 掉线了，席位保留，等他重连（{(string.IsNullOrWhiteSpace(reason) ? "网络断开" : reason)}）";
            SetNoticeInternal(text, byBye ? "TextSecondaryBrush" : "DangerBrush");
            AddChatItem(BoardChatItem.System(text));
            HostBroadcastSystemChat(text);
            SafeHook(() => OnPeerLeft(text));
            SafeHook(OnMembersChanged);
            if (seatChanged) SafeHook(OnSeatsChanged);
            BroadcastState();
        });
    }

    private void OnHostMemberReconnected(BoardRoomSession session, BoardMemberInfo info)
    {
        if (!ReferenceEquals(_session, session)) return;
        UpsertMember(info, online: true);

        UiForSession(session, () =>
        {
            SyncMembersView();
            RebuildSeatChoices();
            RaiseAllDerived();
            var name = NameOfMember(info.MemberId);
            var text = $"{name} 重新连接了";
            SetNoticeInternal(text + (IsGamePaused ? "，对局继续" : ""), "SuccessBrush");
            AddChatItem(BoardChatItem.System(text));
            HostBroadcastSystemChat(text);
            SafeHook(OnReconnected);
            SafeHook(OnMembersChanged);
            if (IsSeatedPlayerOnly(info.MemberId) || !IsGameRunning) SafeHook(OnSeatsChanged);
            BroadcastState();
        });
    }

    private void OnHostMemberUpdated(BoardRoomSession session, BoardMemberInfo info)
    {
        if (!ReferenceEquals(_session, session)) return;
        UpsertMember(info, online: info.IsOnline);
        UiForSession(session, () =>
        {
            SyncMembersView();
            RaiseAllDerived();
            BroadcastState();
        });
    }

    /// <summary>把一个成员合并进权威成员表（已存在则保留「上场次数 / 进房顺序」）。</summary>
    private void UpsertMember(BoardMemberInfo info, bool online)
    {
        if (info is null) return;
        var id = (info.MemberId ?? "").Trim();
        if (id.Length == 0) return;
        lock (_roomGate)
        {
            if (_roomMembers.TryGetValue(id, out var existing))
            {
                if (!string.IsNullOrWhiteSpace(info.Name)) existing.Name = info.Name.Trim();
                existing.IsOnline = online;
                if (info.JoinOrder > 0) existing.JoinOrder = info.JoinOrder;
                return;
            }
            _roomMembers[id] = new BoardMemberInfo
            {
                MemberId = id,
                Name = string.IsNullOrWhiteSpace(info.Name) ? id : info.Name.Trim(),
                IsHost = false,
                IsOnline = online,
                GamesPlayed = Math.Max(0, info.GamesPlayed),
                JoinOrder = info.JoinOrder > 0 ? info.JoinOrder : ++_fallbackJoinOrder,
            };
        }
    }

    private void UpdateHostMemberName(string name)
    {
        lock (_roomGate)
        {
            if (_roomMembers.TryGetValue(BoardRoomSession.HostMemberId, out var host))
                host.Name = string.IsNullOrWhiteSpace(name) ? "房主" : name.Trim();
        }
        SyncMembersView();
        RaiseAllDerived();
    }

    // ---------------------------------------------------------------- 客户端断线 / 自动重连

    private void HandleClientDisconnected(BoardRoomSession session, BoardDisconnectKind kind, string reason)
    {
        var text = FriendlyClientDisconnectedText(kind, reason);
        ClearPending();
        _relayPending.Clear();

        if (kind is BoardDisconnectKind.PeerBye or BoardDisconnectKind.LocalLeave)
        {
            // 房主关房 / 被移出房间：不重连，直接回离线
            _session = null;
            SetMode(BoardPlayMode.Offline);
            _ = DisposeSessionAsync(session);
            ClearRoomState();
            SetNoticeInternal(text, "DangerBrush");
            AddChatItem(BoardChatItem.System(text));
            RaiseAllDerived();
            return;
        }

        // 网络问题：保留棋局，开始自动重连
        var address = JoinAddress.Trim();
        if (address.Length == 0)
        {
            _session = null;
            SetMode(BoardPlayMode.Offline);
            _ = DisposeSessionAsync(session);
            ClearRoomState();
            SetNoticeInternal("连接断开，而且没有可重试的房间地址，请手动加入房间", "DangerBrush");
            AddChatItem(BoardChatItem.System("连接断开，请手动加入房间"));
            RaiseAllDerived();
            return;
        }

        _session = null;
        _ = DisposeSessionAsync(session);
        RaiseAllDerived();
        StartReconnect(kind);
    }

    /// <summary>把客户端断线原因翻译成人话。</summary>
    private static string FriendlyClientDisconnectedText(BoardDisconnectKind kind, string? reason)
    {
        var tail = string.IsNullOrWhiteSpace(reason) ? "" : $"（{reason.Trim()}）";
        return kind switch
        {
            BoardDisconnectKind.PeerBye => $"房主关闭了房间{tail}",
            BoardDisconnectKind.LocalLeave => $"已离开房间{tail}",
            BoardDisconnectKind.PeerClosed => $"连接被断开{tail}",
            _ => $"网络连接中断{tail}",
        };
    }

    /// <summary>客户端意外断线：启动自动重连循环（2 秒一次，最多 30 次 / 60 秒）。</summary>
    private void StartReconnect(BoardDisconnectKind kind)
    {
        _ = kind;
        if (_closed) return;

        var address = JoinAddress.Trim();
        if (address.Length == 0)
        {
            SetMode(BoardPlayMode.Offline);
            RaiseAllDerived();
            SetNoticeInternal("连接断开，而且没有可重试的房间地址，请手动加入房间", "DangerBrush");
            return;
        }

        var generation = Interlocked.Increment(ref _reconnectGeneration);
        IsReconnecting = true;
        ReconnectStatusText = "连接断开，正在自动重连…";
        SetNoticeInternal("连接断开，正在自动重连…", "DangerBrush");
        AddChatItem(BoardChatItem.System("连接断开，正在自动重连…"));
        RaiseAllDerived();
        _ = ReconnectLoopAsync(address, generation);
    }

    private bool IsReconnectCanceled(int generation) => Volatile.Read(ref _reconnectGeneration) != generation;

    private async Task ReconnectLoopAsync(string address, int generation)
    {
        var startedTicks = Environment.TickCount64;
        var lastError = "";
        var attempt = 0;
        var previousMemberId = _lastMemberId;
        try
        {
            while (!IsReconnectCanceled(generation)
                   && attempt < ReconnectMaxAttempts
                   && Environment.TickCount64 - startedTicks < ReconnectWindowMs)
            {
                attempt++;
                await Task.Delay(ReconnectIntervalMs).ConfigureAwait(false);
                if (IsReconnectCanceled(generation)) return;

                var status = $"连接断开，正在重连（第 {attempt} 次 / 最多 {ReconnectMaxAttempts} 次）…";
                await UiRunAsync(() =>
                {
                    if (!IsReconnectCanceled(generation)) ReconnectStatusText = status;
                }).ConfigureAwait(false);
                if (IsReconnectCanceled(generation)) return;

                var session = new BoardRoomSession(GameId, LocalName);
                WireSession(session);
                await UiRunAsync(() =>
                {
                    if (!IsReconnectCanceled(generation)) _session = session;
                }).ConfigureAwait(false);
                if (IsReconnectCanceled(generation))
                {
                    await DisposeSessionAsync(session).ConfigureAwait(false);
                    return;
                }

                string error;
                try { error = await session.ConnectAsync(address, 0, previousMemberId).ConfigureAwait(false); }
                catch (Exception ex) { error = RoomLink.Describe(ex); }

                if (IsReconnectCanceled(generation))
                {
                    await UiRunAsync(() =>
                    {
                        if (ReferenceEquals(_session, session)) _session = null;
                    }).ConfigureAwait(false);
                    await DisposeSessionAsync(session).ConfigureAwait(false);
                    return;
                }

                if (error.Length == 0)
                {
                    var newMemberId = session.LocalMemberId;
                    await UiRunAsync(() =>
                    {
                        _lastMemberId = newMemberId.Length > 0 ? newMemberId : _lastMemberId;
                        if (ReferenceEquals(_session, session)) MarkReconnectSucceeded();
                    }).ConfigureAwait(false);
                    return;
                }

                lastError = error;
                await UiRunAsync(() =>
                {
                    if (ReferenceEquals(_session, session)) _session = null;
                    if (!IsReconnectCanceled(generation))
                        ReconnectStatusText = $"连接断开，正在重连（第 {attempt} 次 / 最多 {ReconnectMaxAttempts} 次）…"
                                              + $"上次失败：{error}";
                }).ConfigureAwait(false);
                await DisposeSessionAsync(session).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            lastError = RoomLink.Describe(ex);
        }

        if (IsReconnectCanceled(generation)) return;
        await UiRunAsync(() => GiveUpReconnect(lastError, address)).ConfigureAwait(false);
    }

    /// <summary>重连成功：清掉重连 / 暂停状态并提示「已重新连接，继续对局」。</summary>
    private void MarkReconnectSucceeded()
    {
        _clientOnline = true;
        IsReconnecting = false;
        ReconnectStatusText = "";
        SetNoticeInternal("已重新连接，继续对局", "SuccessBrush");
        AddChatItem(BoardChatItem.System("已重新连接，继续对局"));
        RaiseAllDerived();
        SafeHook(OnReconnected);
    }

    /// <summary>60 秒 / 30 次仍失败：停止自动重试，回到离线但保留加入地址。</summary>
    private void GiveUpReconnect(string lastError, string address)
    {
        if (IsReconnectCanceled(_reconnectGeneration)) return;
        _session = null;
        SetMode(BoardPlayMode.Offline);
        IsReconnecting = false;
        ReconnectStatusText = "";
        ClearRoomState();
        var tail = lastError.Length > 0 ? $"（最后一次错误：{lastError}）" : "";
        SetNoticeInternal($"自动重连失败，请手动点「加入房间」{tail}；地址已保留：{address}", "DangerBrush");
        AddChatItem(BoardChatItem.System("自动重连失败，请手动点「加入房间」"));
        RaiseAllDerived();
    }

    /// <summary>取消正在跑的重连循环（用户离开 / 切同机双人 / 重新开房 / 关工具时调）。</summary>
    private void CancelReconnect()
    {
        Interlocked.Increment(ref _reconnectGeneration);
        if (!IsReconnecting && _reconnectStatusText.Length == 0) return;
        _isReconnecting = false;
        _reconnectStatusText = "";
        OnPropertyChanged(nameof(IsReconnecting));
        OnPropertyChanged(nameof(ReconnectStatusText));
        OnPropertyChanged(nameof(IsGamePaused));
        OnPropertyChanged(nameof(GamePauseStatusText));
        InvalidateCommands();
    }

    /// <summary>清掉「暂停 / 重连」两个状态位（手动开房、加入、离开、切同机双人时调）。</summary>
    private void ResetPauseState()
    {
        _isReconnecting = false;
        _reconnectStatusText = "";
        OnPropertyChanged(nameof(IsReconnecting));
        OnPropertyChanged(nameof(ReconnectStatusText));
        OnPropertyChanged(nameof(IsGamePaused));
        OnPropertyChanged(nameof(GamePauseStatusText));
    }
}
