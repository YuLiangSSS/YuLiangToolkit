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
    // ---------------------------------------------------------------- 子类必须实现（游戏规则全在这里）

    /// <summary>先手位执哪边（"black" = 五子棋先手 / "red" = 象棋先手）。</summary>
    protected abstract string FirstSeatSide { get; }

    /// <summary>房主开房时默认坐哪一边（读游戏配置；默认坐先手位）。</summary>
    protected virtual string PreferredHostSeatSide => FirstSeatSide;

    /// <summary>某一边的对面（"black" ↔ "white"、"red" ↔ "black"）。</summary>
    protected abstract string OppositeSide(string side);

    /// <summary>边的显示名（"黑棋"/"白棋"/"红方"/"黑方"）。</summary>
    protected abstract string SideDisplayName(string side);

    /// <summary>当前对局状态快照（基类判断暂停 / 开始 / 自动轮换用）。</summary>
    protected abstract BoardGameStatus ReportGameStatus();

    /// <summary>回到「未开始」：重置棋盘、<c>Started=false</c>（开房 / 作废本局时由基类调用；不要写聊天）。</summary>
    protected abstract void ResetGameToWaiting();

    /// <summary>游戏状态（含 started / result / moves 等，具体结构由游戏自己定）。主机广播时用。</summary>
    protected abstract JsonElement BuildGameSnapshot();

    /// <summary>客户端收到包装状态后更新自己的棋局；<paramref name="mySide"/> 是本端执边（观战时为空字符串）。</summary>
    protected abstract void ApplyGameSnapshot(JsonElement game, string mySide);

    /// <summary>主机执行某个成员的动作（例如走棋）；执行完由子类自己调 <see cref="BroadcastSnapshot"/>。</summary>
    /// <param name="fromMemberId">发动作的成员 id。</param>
    /// <param name="fromSide">该成员执哪边（基类已按席位校验过）。</param>
    /// <param name="type">动作类型。</param>
    /// <param name="payload">动作数据。</param>
    protected abstract void OnHostAction(string fromMemberId, string fromSide, string type, JsonElement? payload);

    /// <summary>主机：撤销到「请求方该走」；返回 false 表示撤不了（会回 response(false)）。</summary>
    protected abstract bool ApplyUndoFor(string requesterSide);

    /// <summary>主机：判和。</summary>
    protected abstract void ApplyDraw();

    /// <summary>主机：某方认输。</summary>
    protected abstract void ApplyResign(string side);

    /// <summary>开始（下一）局：重置棋盘并 <c>Started=true</c>（联机与本地新局都走它）。</summary>
    /// <param name="swapSides">要不要换边（新版由席位安排决定，基类传 false）。</param>
    protected abstract void BeginNewGame(bool swapSides);

    /// <summary>开房成功（子类做提示 / 补充状态；棋局已在 <see cref="ResetGameToWaiting"/> 里重置）。</summary>
    protected virtual void OnHostRoomOpened() { }

    /// <summary>进入同机双人（子类重置棋局并开局）。</summary>
    protected virtual void OnLocalModeStarted() { }

    /// <summary>有人加入（主机 = 新客户端；客户端 = 自己加入成功）。</summary>
    protected virtual void OnPeerJoined() { }

    /// <summary>有人离开 / 掉线（参数是可读原因）。</summary>
    protected virtual void OnPeerLeft(string? reason) { }

    /// <summary>
    /// 断线后恢复连接（UI 线程）：客户端 = 自动重连成功并已应用最新状态；主机 = 掉线的玩家重新连回来了。
    /// </summary>
    protected virtual void OnReconnected() { }

    /// <summary>玩法变化（Offline / Local / Host / Client 互相切换时调用，UI 线程）。</summary>
    protected virtual void OnModeChanged() { }

    /// <summary>客户端收到并应用完主机的状态包后调用（UI 线程）。</summary>
    protected virtual void OnSnapshotApplied() { }

    /// <summary>
    /// 席位变化 / 本端座位变化（UI 线程）：子类在这里刷新 <c>_mySide</c> / 能不能下棋之类的状态。
    /// <para>「应用状态包之后」也会触发一次（客户端靠它同步本端执边）。</para>
    /// </summary>
    protected virtual void OnSeatsChanged() { }

    /// <summary>成员列表变化（UI 线程）：子类刷新依赖在线人数 / 座位名字的界面状态。</summary>
    protected virtual void OnMembersChanged() { }

    /// <summary>开房 / 开始下一局前的校验（例如象棋摆棋有误），返回错误文案；null = 可以开。</summary>
    protected virtual string? ValidateHostStart() => null;

    /// <summary>「离开房间」前的确认钩子（UI 线程，只在房间在线时询问；默认直接同意）。</summary>
    protected virtual bool ConfirmLeaveRoom() => true;

    // ---------------------------------------------------------------- 供子类使用

    /// <summary>
    /// 主机：把「完整房间状态 + 当前棋局」广播给所有客户端（没有客户端时静默忽略）。
    /// <b>任何会改棋局 / 可影响别人的操作之后，都由子类调它</b>，客户端只从状态包更新。
    /// </summary>
    protected void BroadcastSnapshot() => BroadcastState();

    /// <summary>客户端：上报一个游戏动作（例如 <c>SendAction("move", new { x, y })</c>）。</summary>
    protected void SendAction(string type, object? payload = null)
    {
        var session = _session;
        if (session is null || !IsClient) return;
        SendOnSession(s => s.SendActionAsync(type, payload));
    }

    /// <summary>设置状态栏提示（<paramref name="brushKey"/> 用 App.xaml 资源名：TextSecondaryBrush / SuccessBrush / DangerBrush）。</summary>
    protected void SetNotice(string text, string brushKey = "TextSecondaryBrush") => Ui(() => SetNoticeInternal(text, brushKey));

    private void SetNoticeInternal(string text, string brushKey)
    {
        NoticeText = text ?? "";
        NoticeBrushKey = brushKey;
    }

    /// <summary>成员 id 对应的玩家名（找不到 / 空 id → "空位"）。</summary>
    protected string NameOfMember(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return "空位";
        lock (_roomGate)
        {
            return _roomMembers.TryGetValue(id, out var member)
                ? (string.IsNullOrWhiteSpace(member.Name) ? id : member.Name.Trim())
                : "已离开的玩家";
        }
    }

    /// <summary>
    /// 游戏 VM 在 <c>RefreshAll()</c>（或任何会改棋局状态的地方）末尾调用：
    /// 基类判断「本局是否从进行中变成结束」，每局只处理一次（加分 / 自动轮换 / 广播 / 提示）。
    /// 客户端调用无副作用（非主机直接返回）。
    /// </summary>
    protected void NotifyGameFinishedIfNeeded()
    {
        if (!IsHost || _demoRoom) return;
        var status = CurrentGameStatus();
        if (!status.Over) return;
        if (_finishedNotified) return;
        _finishedNotified = true;
        HandleGameFinished(status);
    }

    // ---------------------------------------------------------------- 房间生命周期

    private async Task StartHostInternalAsync()
    {
        if (IsOnline)
        {
            SetNotice("已经在房间里了，先离开房间", "DangerBrush");
            return;
        }

        CancelReconnect();                               // 手动开房 = 放弃之前的重连
        ResetPauseState();
        var validation = ValidateHostStartSafe();
        if (!string.IsNullOrWhiteSpace(validation))
        {
            SetNotice(validation!, "DangerBrush");
            return;
        }

        IsRoomBusy = true;
        var session = new BoardRoomSession(GameId, LocalName);
        WireSession(session);
        _session = session;
        SetMode(BoardPlayMode.Host);                     // 先切模式，握手事件回来时钩子看到的就是正确状态
        PrepareHostRoom();
        RaiseAllDerived();
        try
        {
            var error = await session.StartHostAsync(ListenPort, BuildWelcomeState);
            if (error.Length > 0)
            {
                _session = null;
                SetMode(BoardPlayMode.Offline);
                ClearRoomState();
                await DisposeSessionAsync(session);
                SetNotice($"开房间失败：{error}", "DangerBrush");
                return;
            }

            RebuildShareRows();
            // 开房瞬间 PrepareHostRoom 里 IsOnline 还没就绪，成员行的「你」标记 / 席位下拉的「（你）」
            // 会是旧值；监听成功后再同步一次，保证开房后的第一帧就是正确身份。
            SyncMembersView();
            RebuildSeatChoices();
            SetNotice($"房间已开（真实端口 {session.ListenPort}）"
                      + (session.IsDualStack ? "，IPv4 与 IPv6 都能连" : "")
                      + "。把下面的地址发给别人", "SuccessBrush");
            AnnounceSystemChat($"房间已开：监听 {session.ListenText}，最多 {BoardRoomSession.MaxMembers} 人");
            RaiseAllDerived();
            SafeHook(OnSeatsChanged);                 // 在线后本端执边才算得出来（房主默认坐席）
            SafeHook(OnHostRoomOpened);
        }
        catch (Exception ex)
        {
            _session = null;
            SetMode(BoardPlayMode.Offline);
            ClearRoomState();
            await DisposeSessionAsync(session);
            SetNotice($"开房间失败：{RoomLink.Describe(ex)}", "DangerBrush");
        }
        finally
        {
            IsRoomBusy = false;
        }
    }

    /// <summary>开房：搭好权威房间模型（房主入成员表、按偏好坐席、重置棋局、读回自动轮换设置）。</summary>
    private void PrepareHostRoom()
    {
        ClearPending();
        _relayPending.Clear();
        _clientOnline = false;
        _lastMemberId = "";
        lock (_roomGate)
        {
            _roomMembers.Clear();
            _roomMembers[BoardRoomSession.HostMemberId] = new BoardMemberInfo
            {
                MemberId = BoardRoomSession.HostMemberId,
                Name = LocalName,
                IsHost = true,
                IsOnline = true,
                GamesPlayed = 0,
                JoinOrder = 0,
            };
            _fallbackJoinOrder = 0;
            _autoRotateMode = BoardAutoModes.ParseRotate(_roomCfg?.AutoRotateMode);
            _autoPickMode = BoardAutoModes.ParsePick(_roomCfg?.AutoPickMode);
            _seatOneMemberId = "";
            _seatTwoMemberId = "";
        }

        // 房主默认坐席：按游戏的「房主执子」偏好（先手位 / 后手位）
        var firstSide = SafeGetSide(() => FirstSeatSide);
        var preferred = SafeGetSide(() => PreferredHostSeatSide);
        if (preferred.Length == 0) preferred = firstSide;
        lock (_roomGate)
        {
            if (firstSide.Length > 0 && !string.Equals(preferred, firstSide, StringComparison.Ordinal))
                _seatTwoMemberId = BoardRoomSession.HostMemberId;
            else
                _seatOneMemberId = BoardRoomSession.HostMemberId;
        }

        _finishedNotified = false;
        _hasPlayedGame = false;
        ResetAbortConfirm();
        try { ResetGameToWaiting(); }
        catch (Exception ex) { SetNoticeInternal($"重置棋局失败：{ex.Message}", "DangerBrush"); }
        CacheGameSnapshot();
        SyncMembersView();
        RebuildSeatChoices();
        RaiseAllDerived();
        SafeHook(OnSeatsChanged);
        SafeHook(OnMembersChanged);
    }

    private async Task JoinRoomInternalAsync()
    {
        if (IsOnline)
        {
            SetNotice("已经在房间里了，先离开房间", "DangerBrush");
            return;
        }

        var address = JoinAddress.Trim();
        if (address.Length == 0)
        {
            SetNotice("请先填写主机地址（例如 192.168.1.5:5310）", "DangerBrush");
            return;
        }

        CancelReconnect();                               // 手动加入 = 放弃之前的重连
        ResetPauseState();
        IsRoomBusy = true;
        var session = new BoardRoomSession(GameId, LocalName);
        WireSession(session);
        _session = session;
        SetMode(BoardPlayMode.Client);
        RaiseAllDerived();
        try
        {
            var error = await session.ConnectAsync(address);
            if (error.Length > 0)
            {
                _session = null;
                SetMode(BoardPlayMode.Offline);
                ClearRoomState();
                await DisposeSessionAsync(session);
                SetNotice($"加入房间失败：{error}", "DangerBrush");
                return;
            }

            _clientOnline = true;
            _lastMemberId = session.LocalMemberId;
            RebuildShareRows();
            SetNotice("已加入房间，等房主安排上场", "SuccessBrush");
            AnnounceSystemChat("已加入房间");
            RaiseAllDerived();
        }
        catch (Exception ex)
        {
            _session = null;
            SetMode(BoardPlayMode.Offline);
            ClearRoomState();
            await DisposeSessionAsync(session);
            SetNotice($"加入房间失败：{RoomLink.Describe(ex)}", "DangerBrush");
        }
        finally
        {
            IsRoomBusy = false;
        }
    }

    private async Task LeaveRoomInternalAsync()
    {
        if (_demoRoom)
        {
            SetNotice("这是演示房间（YLT_BOARD_DEMO_ROOM），不能离开", "TextSecondaryBrush");
            return;
        }

        var wasReconnecting = IsReconnecting;

        // 在线时给子类一次确认机会（例如「再点一次确认」）；重连中是「停止重连」，不再问
        if (!wasReconnecting && IsOnline)
        {
            bool confirmed;
            try { confirmed = ConfirmLeaveRoom(); }
            catch { confirmed = true; }
            if (!confirmed) return;
        }

        CancelReconnect();                               // 点「离开房间 / 停止重连」= 立刻放弃自动重连
        ResetPauseState();
        if (_isRoomBusy) return;

        IsRoomBusy = true;
        var session = _session;
        _session = null;
        try
        {
            SetMode(BoardPlayMode.Offline);
            ClearRoomState();
            if (wasReconnecting)
            {
                SetNotice("已停止自动重连，回到离线状态", "TextSecondaryBrush");
                AnnounceSystemChat("已停止自动重连");
            }
            else
            {
                SetNotice("已离开房间", "TextSecondaryBrush");
                AnnounceSystemChat("你离开了房间");
            }
            if (session is not null)
            {
                try { await session.StopAsync("本端离开了房间"); } catch { /* 已经断了 */ }
                await DisposeSessionAsync(session);
            }
        }
        finally
        {
            IsRoomBusy = false;
        }
    }

    private void StartLocalMode()
    {
        if (IsOnline)
        {
            SetNotice("还在房间里，先离开房间再进入同机双人", "DangerBrush");
            return;
        }

        var wasReconnecting = IsReconnecting;
        CancelReconnect();                               // 切同机双人 = 放弃自动重连
        ResetPauseState();
        var session = _session;
        _session = null;
        if (session is not null) SendOnSessionCore(session, s => s.StopAsync("切换到同机双人"));

        SetMode(BoardPlayMode.Local);
        ClearRoomState();
        ResetChat();
        SetNotice(wasReconnecting ? "已停止重连，进入同机双人" : "已进入同机双人：两个人轮流用这一台电脑下棋", "SuccessBrush");
        AnnounceSystemChat("已进入同机双人");
        SafeHook(OnLocalModeStarted);
    }

    /// <summary>清空房间模型（离开 / 切模式 / 开房失败时用）：成员、席位、待处理请求、下拉。</summary>
    private void ClearRoomState()
    {
        lock (_roomGate)
        {
            _roomMembers.Clear();
            _seatOneMemberId = "";
            _seatTwoMemberId = "";
            _autoRotateMode = BoardAutoModes.ParseRotate(_roomCfg?.AutoRotateMode);
            _autoPickMode = BoardAutoModes.ParsePick(_roomCfg?.AutoPickMode);
        }
        _clientOnline = false;
        _lastMemberId = "";
        _finishedNotified = false;
        _hasPlayedGame = false;
        ResetAbortConfirm();
        ClearPending();
        _relayPending.Clear();
        _lastGameSnapshot = default;
        HasPeer = false;
        PeerName = "";
        RebuildShareRows();
        SyncMembersView();
        RebuildSeatChoices();
        RaiseAllDerived();
    }
}
