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
    // ---------------------------------------------------------------- 状态包（广播 / 应用）

    /// <summary>把当前棋局对象拍成快照缓存起来（只在 UI 线程调；stateFactory 在网络线程只读缓存）。</summary>
    private void CacheGameSnapshot()
    {
        try { _lastGameSnapshot = BuildGameSnapshot(); }
        catch { /* 保留上一份，别让一个坏状态把房间搞崩 */ }
    }

    /// <summary>
    /// 拼一个完整状态包装（房间权威模型 + 缓存的棋局快照）。
    /// <b>可能在网络线程被 stateFactory 调用</b>：这里只读加锁的模型和缓存，不碰 UI / 游戏对象。
    /// </summary>
    private JsonElement BuildWelcomeState()
    {
        try
        {
            var seq = Interlocked.Increment(ref _stateSeq);
            var room = BuildRoomState();
            return BoardProtocol.WrapState(seq, room, _lastGameSnapshot);
        }
        catch
        {
            return default;
        }
    }

    /// <summary>从权威模型复制一份房间状态（加锁；按进房顺序排好）。</summary>
    private BoardRoomState BuildRoomState()
    {
        var state = new BoardRoomState
        {
            SeatOneMemberId = "",
            SeatTwoMemberId = "",
            MaxMembers = BoardRoomSession.MaxMembers,
        };
        lock (_roomGate)
        {
            state.SeatOneMemberId = _seatOneMemberId;
            state.SeatTwoMemberId = _seatTwoMemberId;
            state.AutoRotateMode = BoardAutoModes.ToKey(_autoRotateMode);
            state.AutoPickMode = BoardAutoModes.ToKey(_autoPickMode);
            foreach (var member in _roomMembers.Values
                         .OrderBy(m => m.JoinOrder)
                         .ThenBy(m => m.MemberId, StringComparer.Ordinal))
            {
                state.Members.Add(member.Clone());
            }
        }
        return state;
    }

    /// <summary>主机：广播完整状态（房间 + 棋局）。</summary>
    private void BroadcastState()
    {
        if (!IsHost || !IsOnline) return;
        var session = _session;
        if (session is null) return;                     // demo 房间 / 尚未开房成功

        CacheGameSnapshot();
        JsonElement wrapped;
        try { wrapped = BuildWelcomeState(); }
        catch (Exception ex)
        {
            SetNoticeInternal($"生成房间状态失败：{ex.Message}", "DangerBrush");
            return;
        }
        SendOnSession(s => s.BroadcastStateAsync(wrapped));
    }

    /// <summary>客户端：应用主机广播的完整状态。</summary>
    private void ApplyStateEnvelope(JsonElement wrapped)
    {
        var envelope = BoardProtocol.ReadState(wrapped);
        if (envelope is null)
        {
            SetNoticeInternal("收到一个看不懂的房间状态，已忽略", "DangerBrush");
            return;
        }

        if (envelope.Seq > 0)
        {
            if (envelope.Seq < _stateSeq) return;        // 乱序的旧包丢掉
            _stateSeq = envelope.Seq;
        }

        var seatChanged = false;
        var membersChanged = false;
        if (envelope.Room is { } room)
            ApplyRoomState(room, out seatChanged, out membersChanged);

        try
        {
            if (envelope.Game is { } game && game.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null))
                ApplyGameSnapshot(game, LocalSide);
        }
        catch (Exception ex)
        {
            SetNoticeInternal($"同步棋局失败：{ex.Message}", "DangerBrush");
        }

        _lastMemberId = _session?.LocalMemberId ?? _lastMemberId;
        SyncMembersView();
        RebuildSeatChoices();
        if (seatChanged) SafeHook(OnSeatsChanged);
        if (membersChanged) SafeHook(OnMembersChanged);
        ClearPendingWait();
        RaiseAllDerived();
        SafeHook(OnSnapshotApplied);
    }

    /// <summary>把状态包里的房间部分写进本地模型；返回席位 / 成员列表有没有变。</summary>
    private void ApplyRoomState(BoardRoomState room, out bool seatChanged, out bool membersChanged)
    {
        var oldSignature = MemberSignature();
        var oldOne = _seatOneMemberId;
        var oldTwo = _seatTwoMemberId;
        var oldLocalSide = LocalSide;
        var oldRotate = _autoRotateMode;
        var oldPick = _autoPickMode;

        lock (_roomGate)
        {
            _roomMembers.Clear();
            foreach (var member in room.Members ?? new List<BoardMemberInfo>())
            {
                if (member is null) continue;
                var id = (member.MemberId ?? "").Trim();
                if (id.Length == 0) continue;
                var isHost = member.IsHost || string.Equals(id, BoardRoomSession.HostMemberId, StringComparison.Ordinal);
                _roomMembers[id] = new BoardMemberInfo
                {
                    MemberId = id,
                    Name = string.IsNullOrWhiteSpace(member.Name) ? id : member.Name.Trim(),
                    IsHost = isHost,
                    IsOnline = member.IsOnline,
                    GamesPlayed = Math.Max(0, member.GamesPlayed),
                    JoinOrder = member.JoinOrder,
                };
                if (member.GamesPlayed > 0) _hasPlayedGame = true;
            }
            _seatOneMemberId = (room.SeatOneMemberId ?? "").Trim();
            _seatTwoMemberId = (room.SeatTwoMemberId ?? "").Trim();
            _autoRotateMode = BoardAutoModes.ParseRotate(room.AutoRotateMode);
            _autoPickMode = BoardAutoModes.ParsePick(room.AutoPickMode);
        }

        seatChanged = !string.Equals(oldOne, _seatOneMemberId, StringComparison.Ordinal)
                      || !string.Equals(oldTwo, _seatTwoMemberId, StringComparison.Ordinal)
                      || !string.Equals(oldLocalSide, LocalSide, StringComparison.Ordinal)
                      || oldRotate != _autoRotateMode
                      || oldPick != _autoPickMode;
        membersChanged = !string.Equals(oldSignature, MemberSignature(), StringComparison.Ordinal);
    }

    /// <summary>成员列表的「指纹」：判断状态包有没有真的改成员列表。</summary>
    private string MemberSignature()
    {
        lock (_roomGate)
        {
            var parts = _roomMembers.Values
                .OrderBy(m => m.JoinOrder)
                .ThenBy(m => m.MemberId, StringComparer.Ordinal)
                .Select(m => $"{m.MemberId}:{m.Name}:{m.IsOnline}:{m.GamesPlayed}:{m.JoinOrder}");
            return string.Join("|", parts);
        }
    }

    // ---------------------------------------------------------------- 成员列表 / 席位下拉重建

    /// <summary>把权威模型同步到 <see cref="Members"/>（原地更新，尽量不重建行对象）。</summary>
    private void SyncMembersView()
    {
        var source = new List<BoardMemberInfo>();
        lock (_roomGate)
        {
            foreach (var member in _roomMembers.Values
                         .OrderBy(m => m.JoinOrder)
                         .ThenBy(m => m.MemberId, StringComparer.Ordinal))
            {
                source.Add(member.Clone());
            }
        }

        var target = new List<BoardMemberItem>(source.Count);
        var alive = new HashSet<string>(StringComparer.Ordinal);
        var me = LocalMemberId;
        var oneId = _seatOneMemberId;
        var twoId = _seatTwoMemberId;
        foreach (var info in source)
        {
            alive.Add(info.MemberId);
            if (!_memberItems.TryGetValue(info.MemberId, out var item))
            {
                item = new BoardMemberItem { MemberId = info.MemberId };
                _memberItems[info.MemberId] = item;
            }
            var seat = string.Equals(info.MemberId, oneId, StringComparison.Ordinal) ? "first"
                : string.Equals(info.MemberId, twoId, StringComparison.Ordinal) ? "second"
                : "";
            item.Apply(info.Name, info.IsHost || string.Equals(info.MemberId, BoardRoomSession.HostMemberId, StringComparison.Ordinal),
                string.Equals(info.MemberId, me, StringComparison.Ordinal),
                info.IsOnline, info.GamesPlayed, info.JoinOrder, seat);
            target.Add(item);
        }

        // 删掉已经不在房间里的行
        foreach (var id in _memberItems.Keys.Where(id => !alive.Contains(id)).ToList())
            _memberItems.Remove(id);

        // 按目标顺序原地同步 ObservableCollection
        for (var i = 0; i < target.Count; i++)
        {
            if (i < Members.Count && ReferenceEquals(Members[i], target[i])) continue;
            var existing = Members.IndexOf(target[i]);
            if (existing >= 0) Members.Move(existing, i);
            else Members.Insert(i, target[i]);
        }
        while (Members.Count > target.Count) Members.RemoveAt(Members.Count - 1);

        RefreshPeerName();
        OnPropertyChanged(nameof(MemberCountText));
    }

    /// <summary>重建两个席位下拉（成员 + 空位），并保持当前选中（不触发 setter 逻辑）。</summary>
    private void RebuildSeatChoices()
    {
        _suppressSeatSelection = true;
        try
        {
            var options = new List<BoardSeatOption> { BoardSeatOption.Empty() };
            List<BoardMemberInfo> members;
            lock (_roomGate)
            {
                members = _roomMembers.Values
                    .OrderBy(m => m.JoinOrder)
                    .ThenBy(m => m.MemberId, StringComparer.Ordinal)
                    .ToList();
            }
            var me = LocalMemberId;
            foreach (var member in members)
            {
                var name = string.IsNullOrWhiteSpace(member.Name) ? member.MemberId : member.Name.Trim();
                var suffix = "";
                if (string.Equals(member.MemberId, me, StringComparison.Ordinal)) suffix += "（你）";
                if (!member.IsOnline) suffix += "（离线）";
                options.Add(new BoardSeatOption(member.MemberId, name + suffix));
            }

            SeatOneChoices.Clear();
            SeatTwoChoices.Clear();
            foreach (var option in options)
            {
                SeatOneChoices.Add(option);
                SeatTwoChoices.Add(option);
            }
            OnPropertyChanged(nameof(SelectedSeatOneOption));
            OnPropertyChanged(nameof(SelectedSeatTwoOption));
        }
        finally
        {
            _suppressSeatSelection = false;
        }
    }

    private static BoardSeatOption? FindSeatOption(IEnumerable<BoardSeatOption> options, string memberId)
    {
        var id = (memberId ?? "").Trim();
        foreach (var option in options)
        {
            if (string.Equals(option.MemberId, id, StringComparison.Ordinal)) return option;
        }
        return null;
    }

    /// <summary>刷新兼容字段 <see cref="HasPeer"/> / <see cref="PeerName"/>（多客户端时取「席上对手」或第一个在线成员）。</summary>
    private void RefreshPeerName()
    {
        var name = "";
        bool hasPeer;
        var me = LocalMemberId;

        if (_demoRoom)
        {
            hasPeer = Members.Any(m => !m.IsHost && m.IsOnline);
            name = Members.FirstOrDefault(m => !m.IsHost && m.IsOnline)?.Name ?? "";
        }
        else if (IsClient)
        {
            hasPeer = IsOnline;
            name = HostMemberName;
        }
        else if (IsHost)
        {
            string? opponentId = me.Length > 0 ? OtherSeatMemberId(me) : null;
            var opponent = opponentId is { Length: > 0 } ? FindMemberSnapshot(opponentId) : null;
            if (opponent is { IsOnline: true }) name = opponent.Name;
            else
            {
                var firstOnline = FindFirstOnlineMember();
                name = firstOnline?.Name ?? "";
            }
            hasPeer = FindFirstOnlineMember() is not null;
        }
        else
        {
            hasPeer = false;
        }

        _peerName = name;
        OnPropertyChanged(nameof(PeerName));
        if (_hasPeer != hasPeer)
        {
            _hasPeer = hasPeer;
            OnPropertyChanged(nameof(HasPeer));
        }
    }

    private BoardMemberInfo? FindMemberSnapshot(string memberId)
    {
        lock (_roomGate)
        {
            return _roomMembers.TryGetValue(memberId, out var member) ? member.Clone() : null;
        }
    }

    private BoardMemberInfo? FindFirstOnlineMember()
    {
        lock (_roomGate)
        {
            return _roomMembers.Values
                .Where(m => !m.IsHost && m.IsOnline)
                .OrderBy(m => m.JoinOrder)
                .FirstOrDefault()?
                .Clone();
        }
    }

    /// <summary>客户端视角的房主名字。</summary>
    private string HostMemberName
    {
        get
        {
            lock (_roomGate)
            {
                return _roomMembers.TryGetValue(BoardRoomSession.HostMemberId, out var host) && !string.IsNullOrWhiteSpace(host.Name)
                    ? host.Name.Trim()
                    : "房主";
            }
        }
    }

    private bool IsMemberOnline(string memberId)
    {
        if (_demoRoom) return true;
        lock (_roomGate)
        {
            return _roomMembers.TryGetValue(memberId, out var member) && member.IsOnline;
        }
    }

    private string MemberDisplayName(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return "空位";
        lock (_roomGate)
        {
            if (!_roomMembers.TryGetValue(id, out var member)) return "已离开的玩家";
            return string.IsNullOrWhiteSpace(member.Name) ? id : member.Name.Trim();
        }
    }

    private bool IsSeatedPlayerOnly(string memberId)
    {
        var id = (memberId ?? "").Trim();
        return id.Length > 0
               && (string.Equals(id, _seatOneMemberId, StringComparison.Ordinal)
                   || string.Equals(id, _seatTwoMemberId, StringComparison.Ordinal));
    }

    private string OtherSeatMemberId(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return "";
        if (string.Equals(id, _seatOneMemberId, StringComparison.Ordinal)) return _seatTwoMemberId;
        if (string.Equals(id, _seatTwoMemberId, StringComparison.Ordinal)) return _seatOneMemberId;
        return "";
    }

    private string SideOfMember(string memberId)
    {
        var id = (memberId ?? "").Trim();
        if (id.Length == 0) return "";
        if (string.Equals(id, _seatOneMemberId, StringComparison.Ordinal)) return SeatOneSide;
        if (string.Equals(id, _seatTwoMemberId, StringComparison.Ordinal)) return SeatTwoSide;
        return "";
    }
}
