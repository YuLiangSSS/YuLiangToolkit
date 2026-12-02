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
    // ---------------------------------------------------------------- 对局生命周期（开始 / 作废 / 结束）

    private void StartNextGameFromUi()
    {
        if (!TryStartNextGameCore()) return;
        SetNotice("对局开始！", "SuccessBrush");
        AnnounceSystemChat($"房主开始了{(StartNextGameText == "开始下一局" ? "下一局" : "对局")}：{SeatOneName}（{SideDisplayName(SeatOneSide)}）vs {SeatTwoName}（{SideDisplayName(SeatTwoSide)}）");
        RaiseAllDerived();
    }

    /// <summary>开始（下一）局：校验 → BeginNewGame → 广播。成功返回 true。</summary>
    private bool TryStartNextGameCore()
    {
        if (!HostControlsVisible) return false;
        // 演示房间（YLT_BOARD_DEMO_ROOM）允许直接开始下一局，方便截图核对控制区；真实房间进行中要拦住
        if (!_demoRoom && IsGameRunning)
        {
            SetNoticeInternal("对局还在进行中：等它下完，或点「结束本局（作废）」", "DangerBrush");
            return false;
        }
        if (!SeatsReadyForStart(out var reason))
        {
            SetNoticeInternal(reason, "DangerBrush");
            return false;
        }
        var validation = ValidateHostStartSafe();
        if (!string.IsNullOrWhiteSpace(validation))
        {
            SetNoticeInternal(validation!, "DangerBrush");
            return false;
        }

        try { BeginNewGame(swapSides: false); }
        catch (Exception ex)
        {
            SetNoticeInternal($"开始对局失败：{ex.Message}", "DangerBrush");
            return false;
        }
        _finishedNotified = false;
        _hasPlayedGame = true;
        ResetAbortConfirm();
        ClearPending();
        _relayPending.Clear();
        CacheGameSnapshot();
        RaiseAllDerived();
        BroadcastState();
        return true;
    }

    /// <summary>「结束本局（作废）」：第一次点进入二次确认，3 秒内再点一次才作废。</summary>
    private void AbortGame()
    {
        if (!CanAbortGame) return;
        if (!_isAbortConfirming)
        {
            IsAbortConfirming = true;
            var generation = ++_abortConfirmGeneration;
            SetNotice("再点一次「结束本局（作废）」确认作废这一局", "DangerBrush");
            _ = AutoCancelAbortAsync(generation);
            return;
        }

        _abortConfirmGeneration++;
        IsAbortConfirming = false;
        try { ResetGameToWaiting(); }
        catch (Exception ex) { SetNoticeInternal($"作废本局失败：{ex.Message}", "DangerBrush"); return; }
        _finishedNotified = false;
        _hasPlayedGame = true;
        ClearPending();
        _relayPending.Clear();
        CacheGameSnapshot();
        RaiseAllDerived();
        BroadcastState();
        SafeHook(OnSeatsChanged);
        SetNotice("本局已作废，可以重新安排后再开始", "TextSecondaryBrush");
        AnnounceSystemChat("本局作废（房主结束了这一局）");
    }

    private async Task AutoCancelAbortAsync(int generation)
    {
        try { await Task.Delay(AbortConfirmMs).ConfigureAwait(false); }
        catch { return; }
        Ui(() =>
        {
            if (generation != _abortConfirmGeneration || !_isAbortConfirming) return;
            IsAbortConfirming = false;
            SetNoticeInternal("作废确认已取消（3 秒内没再点一次）", "TextSecondaryBrush");
        });
    }

    private void ResetAbortConfirm()
    {
        _abortConfirmGeneration++;
        if (_isAbortConfirming) IsAbortConfirming = false;
    }

    /// <summary>对局结束处理（主机，只在 <see cref="NotifyGameFinishedIfNeeded"/> 里调用一次）。</summary>
    private void HandleGameFinished(BoardGameStatus status)
    {
        _finishedNotified = true;
        _hasPlayedGame = true;

        string oneId, twoId;
        lock (_roomGate)
        {
            oneId = _seatOneMemberId;
            twoId = _seatTwoMemberId;
        }

        // 上场次数：完整打完一局 +1（作废 / 中途退出不算）
        if (oneId.Length > 0) AddGamePlayed(oneId);
        if (twoId.Length > 0) AddGamePlayed(twoId);
        SyncMembersView();

        var winnerSide = (status.WinnerSide ?? "").Trim();
        string? winnerId = null;
        string? loserId = null;
        if (winnerSide.Length > 0)
        {
            if (string.Equals(winnerSide, SeatOneSide, StringComparison.OrdinalIgnoreCase))
            {
                winnerId = oneId.Length > 0 ? oneId : null;
                loserId = twoId.Length > 0 ? twoId : null;
            }
            else if (string.Equals(winnerSide, SeatTwoSide, StringComparison.OrdinalIgnoreCase))
            {
                winnerId = twoId.Length > 0 ? twoId : null;
                loserId = oneId.Length > 0 ? oneId : null;
            }
        }

        var title = winnerId is not null
            ? $"本局结束：{MemberDisplayName(winnerId)}（{SideDisplayName(winnerSide)}）获胜"
            : "本局结束：平局";

        ClearPending();
        _relayPending.Clear();

        BoardAutoRotateMode rotate;
        BoardAutoPickMode pick;
        lock (_roomGate)
        {
            rotate = _autoRotateMode;
            pick = _autoPickMode;
        }

        if (rotate == BoardAutoRotateMode.Manual)
        {
            SetNoticeInternal($"{title}。房主可安排下一局上场选手", "TextSecondaryBrush");
            AnnounceSystemChat($"{title}。房主可安排下一局上场选手");
            CacheGameSnapshot();
            BroadcastState();
            RaiseAllDerived();
            return;
        }

        var result = BoardRotationPlanner.Plan(
            rotate, pick, oneId, twoId, winnerId, loserId, BuildRotationCandidates());

        if (result.Changed)
        {
            lock (_roomGate)
            {
                _seatOneMemberId = result.SeatOneMemberId;
                _seatTwoMemberId = result.SeatTwoMemberId;
            }
            RebuildSeatChoices();
            SyncMembersView();
            RaiseAllDerived();
            SafeHook(OnSeatsChanged);
            SetNoticeInternal($"{title}。自动安排下一局：{result.Reason}。房主点「开始下一局」开始", "SuccessBrush");
            AnnounceSystemChat($"{title}。自动安排下一局：{result.Reason}。等房主开始下一局");
        }
        else
        {
            SetNoticeInternal($"{title}。{result.Reason}。房主可手动调整后开始下一局", "TextSecondaryBrush");
            AnnounceSystemChat($"{title}。{result.Reason}");
        }
        CacheGameSnapshot();
        BroadcastState();
        RaiseAllDerived();
    }

    /// <summary>给自动轮换用的候选成员（含当前场上的两人，planner 内部自己筛）。</summary>
    private IReadOnlyList<BoardRotationCandidate> BuildRotationCandidates()
    {
        var list = new List<BoardRotationCandidate>();
        lock (_roomGate)
        {
            foreach (var member in _roomMembers.Values
                         .OrderBy(m => m.JoinOrder)
                         .ThenBy(m => m.MemberId, StringComparer.Ordinal))
            {
                list.Add(new BoardRotationCandidate(
                    member.MemberId,
                    string.IsNullOrWhiteSpace(member.Name) ? member.MemberId : member.Name.Trim(),
                    member.IsOnline,
                    member.GamesPlayed,
                    member.JoinOrder));
            }
        }
        return list;
    }

    private void AddGamePlayed(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return;
        lock (_roomGate)
        {
            if (_roomMembers.TryGetValue(id, out var member)) member.GamesPlayed = Math.Max(0, member.GamesPlayed) + 1;
        }
    }

    // ---------------------------------------------------------------- 请求路由

    private void HandleIncomingRequest(string fromMemberId, string fromName, string type, JsonElement? payload)
    {
        if (string.IsNullOrWhiteSpace(type)) return;
        if (!IsOnline) return;
        if (IsHost) HandleHostIncomingRequest(fromMemberId, fromName, type, payload);
        else HandleClientIncomingRequest(fromMemberId, fromName, type, payload);
    }

    /// <summary>房主收到请求：认输直接判负；再来一局房主决定；悔棋 / 求和按「房主是玩家 or 裁判」路由。</summary>
    private void HandleHostIncomingRequest(string fromMemberId, string fromName, string type, JsonElement? payload)
    {
        _ = payload;
        var name = string.IsNullOrWhiteSpace(fromName) ? MemberDisplayName(fromMemberId) : fromName.Trim();

        // 房主不在这张客户端成员表里；请求来自客户端一定是客户端成员
        var requesterSide = SideOfMember(fromMemberId);
        if (requesterSide.Length == 0)
        {
            SetNoticeInternal($"{name} 不是场上的选手，请求已回绝", "DangerBrush");
            SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, false));
            return;
        }

        // 认输：房主直接执行，不需要确认
        if (type == BoardRequestTypes.Resign)
        {
            try { ApplyResign(requesterSide); }
            catch (Exception ex) { SetNoticeInternal($"处理认输失败：{ex.Message}", "DangerBrush"); return; }
            var text = $"{name} 认输了，本局结束";
            SetNoticeInternal(text, "DangerBrush");
            AddChatItem(BoardChatItem.System(text));
            HostBroadcastSystemChat(text);
            CacheGameSnapshot();
            BroadcastState();
            SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, true));
            RaiseAllDerived();
            return;
        }

        // 再来一局：房主决定（同意 = 开始下一局）
        if (type == BoardRequestTypes.Rematch)
        {
            if (_hasPendingPrompt)
            {
                SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, false));
                SetNoticeInternal("已经有一个请求在等房主处理了，稍后再试", "DangerBrush");
                return;
            }
            _pendingRequestType = type;
            _pendingFromMemberId = fromMemberId;
            _pendingFromName = name;
            PendingPromptText = $"{name} 请求再来一局，是否开始下一局？";
            HasPendingPrompt = true;
            SetNoticeInternal(PendingPromptText, "TextSecondaryBrush");
            return;
        }

        // 悔棋 / 求和：对手是谁？
        var opponentId = OtherSeatMemberId(fromMemberId);
        if (opponentId.Length == 0 || !IsMemberOnline(opponentId))
        {
            SetNoticeInternal("对手不在线，请求已回绝", "DangerBrush");
            SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, false));
            return;
        }

        if (string.Equals(opponentId, BoardRoomSession.HostMemberId, StringComparison.Ordinal))
        {
            // 房主本人就是对手：弹给房主确认
            if (_hasPendingPrompt)
            {
                SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, false));
                SetNoticeInternal("已经有一个请求在等房主处理了，稍后再试", "DangerBrush");
                return;
            }
            _pendingRequestType = type;
            _pendingFromMemberId = fromMemberId;
            _pendingFromName = name;
            PendingPromptText = $"{name} 请求{RequestLabel(type)}，是否同意？";
            HasPendingPrompt = true;
            SetNoticeInternal(PendingPromptText, "TextSecondaryBrush");
            return;
        }

        // 房主是裁判（两席都是客户端）：把请求转给对手
        var relayKey = RelayKey(opponentId, type);
        if (_relayPending.ContainsKey(relayKey))
        {
            SendOnSession(s => s.SendResponseToAsync(fromMemberId, type, false));
            SetNoticeInternal("上一个同样的请求还没回应，稍后再试", "DangerBrush");
            return;
        }
        _relayPending[relayKey] = new PendingRelay(fromMemberId, name, type);
        SendOnSession(s => s.SendRequestToAsync(opponentId, type, new { fromName = name }));
        SetNoticeInternal($"已把 {name} 的{RequestLabel(type)}请求转达给 {MemberDisplayName(opponentId)}，等回应…", "TextSecondaryBrush");
    }

    /// <summary>客户端收到请求（房主本人发 / 房主转达）：弹确认，回给房主。</summary>
    private void HandleClientIncomingRequest(string fromMemberId, string fromName, string type, JsonElement? payload)
    {
        _ = payload;
        if (!IsSeatedPlayer)
        {
            // 观战者不该收到请求；防御性回绝
            SendOnSession(s => s.SendResponseAsync(type, false));
            return;
        }
        if (type == BoardRequestTypes.Resign)
        {
            SetNoticeInternal("房主通知：有人认输了，等待对局结束…", "TextSecondaryBrush");
            return;
        }
        if (_hasPendingPrompt)
        {
            SendOnSession(s => s.SendResponseAsync(type, false));
            return;
        }

        var name = string.IsNullOrWhiteSpace(fromName) || fromName == HostMemberName ? "房主" : fromName.Trim();
        _pendingRequestType = type;
        _pendingFromMemberId = fromMemberId;
        _pendingFromName = name;
        PendingPromptText = $"{name} 请求{RequestLabel(type)}，是否同意？";
        HasPendingPrompt = true;
        SetNoticeInternal(PendingPromptText, "TextSecondaryBrush");
    }

    private async Task AcceptPendingAsync()
    {
        if (!_hasPendingPrompt) return;
        var type = _pendingRequestType;
        var fromMemberId = _pendingFromMemberId;
        ClearPendingPrompt();
        var session = _session;
        if (session is null || !IsOnline)
        {
            SetNoticeInternal("房间已经关掉了", "DangerBrush");
            return;
        }

        if (IsHost)
        {
            if (type == BoardRequestTypes.Rematch)
            {
                var started = TryStartNextGameCore();
                await SafeSendAsync(() => session.SendResponseToAsync(fromMemberId, type, started));
                if (started)
                {
                    SetNoticeInternal("已同意对方的再来一局请求，新的一局开始", "SuccessBrush");
                    AnnounceSystemChat("房主同意了再来一局，新的一局开始");
                }
                else
                {
                    SetNoticeInternal("现在还不能开始下一局，已替你拒绝", "DangerBrush");
                }
                return;
            }

            var requesterSide = SideOfMember(fromMemberId);
            if (requesterSide.Length > 0 && TryApplyRequest(type, requesterSide))
            {
                CacheGameSnapshot();
                BroadcastState();
                await SafeSendAsync(() => session.SendResponseToAsync(fromMemberId, type, true));
                var text = $"已同意{_pendingFromName}的{RequestLabel(type)}";
                SetNoticeInternal(text, "SuccessBrush");
                AddChatItem(BoardChatItem.System(text));
                HostBroadcastSystemChat(text);
                RaiseAllDerived();
            }
            else
            {
                await SafeSendAsync(() => session.SendResponseToAsync(fromMemberId, type, false));
                SetNoticeInternal($"{RequestLabel(type)}现在执行不了，已替你拒绝", "DangerBrush");
            }
            return;
        }

        // 客户端：只表示同意，等房主应用后广播状态
        await SafeSendAsync(() => session.SendResponseAsync(type, true));
        SetPendingWait(type, $"已同意{RequestLabel(type)}，等待房主同步…");
    }

    private async Task RejectPendingAsync()
    {
        if (!_hasPendingPrompt) return;
        var type = _pendingRequestType;
        var fromMemberId = _pendingFromMemberId;
        var fromName = _pendingFromName;
        ClearPendingPrompt();
        var session = _session;
        if (session is null) return;

        if (IsHost) await SafeSendAsync(() => session.SendResponseToAsync(fromMemberId, type, false));
        else await SafeSendAsync(() => session.SendResponseAsync(type, false));

        SetNoticeInternal($"已拒绝{fromName}的{RequestLabel(type)}", "TextSecondaryBrush");
        AddChatItem(BoardChatItem.System($"你拒绝了{fromName}的{RequestLabel(type)}"));
    }

    /// <summary>收到应答：房主处理「转达请求的回应 / 自己请求的回应」；客户端只更新等待状态。</summary>
    private void HandleIncomingResponse(string fromMemberId, string type, bool accept)
    {
        if (string.IsNullOrWhiteSpace(type)) return;
        if (!IsHost)
        {
            var mine = _hasPendingWait && string.Equals(_pendingWaitType, type, StringComparison.Ordinal);
            if (mine) ClearPendingWait();
            if (accept)
            {
                SetNoticeInternal($"对方同意了{RequestLabel(type)}，等待房主同步…", "SuccessBrush");
                AddChatItem(BoardChatItem.System($"对方同意了{RequestLabel(type)}"));
            }
            else
            {
                SetNoticeInternal($"对方拒绝了{RequestLabel(type)}", "DangerBrush");
                AddChatItem(BoardChatItem.System($"对方拒绝了{RequestLabel(type)}"));
            }
            RaiseAllDerived();
            return;
        }

        var relayKey = RelayKey(fromMemberId, type);
        if (_relayPending.TryGetValue(relayKey, out var relay))
        {
            _relayPending.Remove(relayKey);
            var responderName = MemberDisplayName(fromMemberId);
            if (!accept)
            {
                SendOnSession(s => s.SendResponseToAsync(relay.RequesterMemberId, type, false));
                var text = $"{responderName} 拒绝了{RequestLabel(type)}";
                SetNoticeInternal(text, "TextSecondaryBrush");
                AddChatItem(BoardChatItem.System(text));
                HostBroadcastSystemChat(text);
                return;
            }

            var requesterSide = SideOfMember(relay.RequesterMemberId);
            if (requesterSide.Length > 0 && TryApplyRequest(type, requesterSide))
            {
                CacheGameSnapshot();
                BroadcastState();
                SendOnSession(s => s.SendResponseToAsync(relay.RequesterMemberId, type, true));
                var text = $"{responderName} 同意了{RequestLabel(type)}，已生效";
                SetNoticeInternal(text, "SuccessBrush");
                AddChatItem(BoardChatItem.System(text));
                HostBroadcastSystemChat(text);
                RaiseAllDerived();
            }
            else
            {
                SendOnSession(s => s.SendResponseToAsync(relay.RequesterMemberId, type, false));
                SetNoticeInternal($"{RequestLabel(type)}现在执行不了，已替你拒绝", "DangerBrush");
            }
            return;
        }

        // 房主自己（玩家）发出的请求的回应
        if (_hasPendingWait && string.Equals(_pendingWaitType, type, StringComparison.Ordinal)
            && string.Equals(fromMemberId, _hostWaitingOpponentId, StringComparison.Ordinal))
        {
            ClearPendingWait();
            if (!accept)
            {
                SetNoticeInternal($"对方拒绝了{RequestLabel(type)}", "DangerBrush");
                AddChatItem(BoardChatItem.System($"对方拒绝了{RequestLabel(type)}"));
                return;
            }
            var ok = TryApplyRequest(type, LocalSide);
            if (ok)
            {
                CacheGameSnapshot();
                BroadcastState();
                SetNoticeInternal($"对方同意了{RequestLabel(type)}", "SuccessBrush");
                AddChatItem(BoardChatItem.System($"对方同意了{RequestLabel(type)}"));
                RaiseAllDerived();
            }
            else
            {
                SetNoticeInternal($"对方同意了{RequestLabel(type)}，但现在执行不了", "DangerBrush");
            }
        }
    }

    /// <summary>主机执行一个被同意的请求；返回 false 表示当前状态不允许。</summary>
    private bool TryApplyRequest(string type, string requesterSide)
    {
        try
        {
            return type switch
            {
                BoardRequestTypes.Undo => ApplyUndoFor(requesterSide),
                BoardRequestTypes.Draw => ApplyDrawResult(),
                _ => false,
            };
        }
        catch (Exception ex)
        {
            SetNoticeInternal($"执行{RequestLabel(type)}失败：{ex.Message}", "DangerBrush");
            return false;
        }
    }

    private bool ApplyDrawResult()
    {
        ApplyDraw();
        return true;
    }

    /// <summary>主机收到客户端动作：校验发送者确实坐在席位上，再交给游戏落子。</summary>
    private void HandleRemoteAction(string memberId, string type, JsonElement? payload)
    {
        if (!IsHost) return;
        var side = SideOfMember(memberId);
        if (side.Length == 0)
        {
            SetNoticeInternal("收到非场上玩家的动作，已忽略（观战者不能走子）", "DangerBrush");
            return;
        }
        try { OnHostAction(memberId, side, type, payload); }
        catch (Exception ex) { SetNoticeInternal($"处理对方动作失败：{ex.Message}", "DangerBrush"); }
    }

    /// <summary>客户端收到系统聊天 / 普通聊天。</summary>
    private void OnChatReceived(string memberId, string name, string text, bool isSystem)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0) return;
        if (isSystem)
        {
            AddChatItem(BoardChatItem.System(trimmed));
            return;
        }
        var isSelf = string.Equals(memberId, LocalMemberId, StringComparison.Ordinal);
        AddChatItem(BoardChatItem.Chat(string.IsNullOrWhiteSpace(name) ? "对方" : name, trimmed, isSelf));
    }

    private static string RelayKey(string responderMemberId, string type)
        => $"{(responderMemberId ?? "").Trim()}|{(type ?? "").Trim()}";

    private static string RequestLabel(string type) => type switch
    {
        BoardRequestTypes.Undo => "悔棋",
        BoardRequestTypes.Draw => "和棋",
        BoardRequestTypes.Rematch => "再来一局",
        BoardRequestTypes.Resign => "认输",
        _ => type,
    };

    private void ClearPendingForMember(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return;
        if (string.Equals(_pendingFromMemberId, id, StringComparison.Ordinal)) ClearPendingPrompt();
        if (string.Equals(_hostWaitingOpponentId, id, StringComparison.Ordinal)) ClearPendingWait();
        foreach (var key in _relayPending.Keys.ToList())
        {
            var relay = _relayPending[key];
            if (string.Equals(relay.RequesterMemberId, id, StringComparison.Ordinal)
                || key.StartsWith(id + "|", StringComparison.Ordinal))
                _relayPending.Remove(key);
        }
    }
}
