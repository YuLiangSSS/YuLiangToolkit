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
    // ---------------------------------------------------------------- 房主控制（公开给界面）

    /// <summary>房主控制区可见：房主 && 在线。</summary>
    public bool HostControlsVisible => IsHost && IsOnline;

    /// <summary>能不能改席位：房主 && 在线 && 对局没在进行中（演示房间不受棋局状态限制，方便截图核对）。</summary>
    public bool CanEditSeats => HostControlsVisible && (_demoRoom || !IsGameRunning);

    /// <summary>两个席位都安排好了、且都在线（开始下一局的前置条件之一）。</summary>
    private bool SeatsReadyForStart(out string reason)
    {
        var oneId = _seatOneMemberId;
        var twoId = _seatTwoMemberId;
        if (oneId.Length == 0 || twoId.Length == 0)
        {
            reason = "两个席位都要有人才能开始对局";
            return false;
        }
        if (string.Equals(oneId, twoId, StringComparison.Ordinal))
        {
            reason = "两个人不能坐同一个席位";
            return false;
        }
        if (!IsMemberOnline(oneId) || !IsMemberOnline(twoId))
        {
            reason = "席位上有人不在线：等对方重连，或换一个在线的人";
            return false;
        }
        reason = "";
        return true;
    }

    /// <summary>房主能开始（下一）局：在线 && 对局没在进行中 && 两席都有人且在线 && 开局校验通过。</summary>
    public bool CanStartNextGame
    {
        get
        {
            if (!HostControlsVisible) return false;
            if (!_demoRoom && IsGameRunning) return false;
            if (!SeatsReadyForStart(out _)) return false;
            return ValidateHostStartSafe() is null;
        }
    }

    /// <summary>开始按钮的文案：「开始对局」/「开始下一局」。</summary>
    public string StartNextGameText => _hasPlayedGame ? "开始下一局" : "开始对局";

    /// <summary>开始按钮可不可见（房主 && 在线；本地 / 观战不显示）。</summary>
    public bool ShowStartNextGameButton => HostControlsVisible;

    /// <summary>能不能「结束本局（作废）」：房主 && 在线 && 对局进行中。</summary>
    public bool CanAbortGame => HostControlsVisible && (_demoRoom || IsGameRunning);

    /// <summary>「结束本局（作废）」是不是在等第二次确认。</summary>
    public bool IsAbortConfirming
    {
        get => _isAbortConfirming;
        private set
        {
            if (!Set(ref _isAbortConfirming, value)) return;
            OnPropertyChanged(nameof(AbortGameText));
            InvalidateCommands();
        }
    }

    /// <summary>「结束本局（作废）」按钮文案。</summary>
    public string AbortGameText => _isAbortConfirming ? "再点一次确认作废本局" : "结束本局（作废）";

    /// <summary>悔棋 / 认输 / 求和这些「玩家操作」要不要显示：同机双人 || 坐在席位上。</summary>
    public bool ShowPlayerActions => IsLocalMode || IsSeatedPlayer;

    // ---------------------------------------------------------------- 席位下拉

    /// <summary>先手位下拉的选项（成员 + 「空位」）。</summary>
    public ObservableCollection<BoardSeatOption> SeatOneChoices { get; } = new();

    /// <summary>后手位下拉的选项。</summary>
    public ObservableCollection<BoardSeatOption> SeatTwoChoices { get; } = new();

    private bool _suppressSeatSelection;

    /// <summary>先手位当前选中项；<b>set 即生效并广播</b>（只有房主 && 对局未进行中能改）。</summary>
    public BoardSeatOption? SelectedSeatOneOption
    {
        get => FindSeatOption(SeatOneChoices, _seatOneMemberId);
        set
        {
            if (_suppressSeatSelection || value is null) return;
            if (!CanEditSeats)
            {
                OnPropertyChanged();
                return;
            }
            if (string.Equals(value.MemberId, _seatOneMemberId, StringComparison.Ordinal))
            {
                OnPropertyChanged();
                return;
            }
            var newId = value.MemberId;
            string chat;
            lock (_roomGate)
            {
                if (newId.Length > 0 && string.Equals(newId, _seatTwoMemberId, StringComparison.Ordinal))
                {
                    // 选中的成员已经坐在另一席 → 两席交换
                    _seatTwoMemberId = _seatOneMemberId;
                    _seatOneMemberId = newId;
                    chat = $"房主把两席交换了：{SeatOneSideText} = {MemberDisplayName(newId)}";
                }
                else
                {
                    _seatOneMemberId = newId;
                    chat = newId.Length == 0
                        ? "房主清空了先手位"
                        : $"房主把{SeatOneSideText}安排给了「{MemberDisplayName(newId)}」";
                }
            }
            CommitSeatChanged(chat);
        }
    }

    /// <summary>后手位当前选中项；set 即生效并广播。</summary>
    public BoardSeatOption? SelectedSeatTwoOption
    {
        get => FindSeatOption(SeatTwoChoices, _seatTwoMemberId);
        set
        {
            if (_suppressSeatSelection || value is null) return;
            if (!CanEditSeats)
            {
                OnPropertyChanged();
                return;
            }
            if (string.Equals(value.MemberId, _seatTwoMemberId, StringComparison.Ordinal))
            {
                OnPropertyChanged();
                return;
            }
            var newId = value.MemberId;
            string chat;
            lock (_roomGate)
            {
                if (newId.Length > 0 && string.Equals(newId, _seatOneMemberId, StringComparison.Ordinal))
                {
                    _seatOneMemberId = _seatTwoMemberId;
                    _seatTwoMemberId = newId;
                    chat = $"房主把两席交换了：{SeatTwoSideText} = {MemberDisplayName(newId)}";
                }
                else
                {
                    _seatTwoMemberId = newId;
                    chat = newId.Length == 0
                        ? "房主清空了后手位"
                        : $"房主把{SeatTwoSideText}安排给了「{MemberDisplayName(newId)}」";
                }
            }
            CommitSeatChanged(chat);
        }
    }

    /// <summary>交换两席（房主）。</summary>
    private void SwapSeats()
    {
        if (!CanEditSeats) return;
        string one, two;
        lock (_roomGate)
        {
            if (_seatOneMemberId.Length == 0 && _seatTwoMemberId.Length == 0) return;
            (one, two) = (_seatTwoMemberId, _seatOneMemberId);
            _seatOneMemberId = one;
            _seatTwoMemberId = two;
        }
        CommitSeatChanged("房主交换了先手位与后手位");
    }

    /// <summary>清空两席（房主）。</summary>
    private void ClearSeats()
    {
        if (!CanEditSeats) return;
        lock (_roomGate)
        {
            if (_seatOneMemberId.Length == 0 && _seatTwoMemberId.Length == 0) return;
            _seatOneMemberId = "";
            _seatTwoMemberId = "";
        }
        CommitSeatChanged("房主清空了两个席位");
    }

    /// <summary>席位改了之后的统一收尾：刷新列表 / 下拉 / 派生属性、调子类钩子、广播状态、聊天提示。</summary>
    private void CommitSeatChanged(string chatText)
    {
        RebuildSeatChoices();
        SyncMembersView();
        RaiseAllDerived();
        SafeHook(OnSeatsChanged);
        if (IsHost && IsOnline) BroadcastState();
        if (chatText.Length > 0)
        {
            Ui(() => AddChatItem(BoardChatItem.System(chatText)));
            HostBroadcastSystemChat(chatText);
        }
        SetNotice(chatText.Length > 0 ? chatText : "席位已更新", "TextSecondaryBrush");
    }

    // ---------------------------------------------------------------- 自动轮换设置

    /// <summary>自动上场方式下拉选项。</summary>
    public IReadOnlyList<OptionItem<string>> AutoRotateModeOptions { get; } = OptionItem.From(
        ("manual", "手动安排（房主自己选人）"),
        ("loserOut", "输的下场（赢家留场，输家下场）"),
        ("bothOut", "双方都下场（两个人一起换）"));

    /// <summary>补位方式下拉选项。</summary>
    public IReadOnlyList<OptionItem<string>> AutoPickModeOptions { get; } = OptionItem.From(
        ("rotation", "轮流上场（没上过场优先，再按进房顺序）"),
        ("random", "随机上场（没上过场的人里随机挑）"));

    /// <summary>当前自动上场方式；set = 存配置 + 广播（房主）。</summary>
    public OptionItem<string> SelectedAutoRotateMode
    {
        get => OptionItem<string>.Find(AutoRotateModeOptions, BoardAutoModes.ToKey(_autoRotateMode)) ?? AutoRotateModeOptions[0];
        set
        {
            if (value is null) return;
            var mode = BoardAutoModes.ParseRotate(value.Value);
            if (mode == _autoRotateMode) return;
            lock (_roomGate) _autoRotateMode = mode;
            if (_roomCfg is not null) _roomCfg.AutoRotateMode = BoardAutoModes.ToKey(mode);
            OnPropertyChanged();
            RaiseAllDerived();
            if (IsHost && IsOnline && !_demoRoom)
            {
                BroadcastState();
                HostBroadcastSystemChat($"房主把自动上场方式改成了「{BoardAutoModes.Describe(mode)}」");
            }
        }
    }

    /// <summary>当前补位方式；set = 存配置 + 广播（房主）。</summary>
    public OptionItem<string> SelectedAutoPickMode
    {
        get => OptionItem<string>.Find(AutoPickModeOptions, BoardAutoModes.ToKey(_autoPickMode)) ?? AutoPickModeOptions[0];
        set
        {
            if (value is null) return;
            var mode = BoardAutoModes.ParsePick(value.Value);
            if (mode == _autoPickMode) return;
            lock (_roomGate) _autoPickMode = mode;
            if (_roomCfg is not null) _roomCfg.AutoPickMode = BoardAutoModes.ToKey(mode);
            OnPropertyChanged();
            RaiseAllDerived();
            if (IsHost && IsOnline && !_demoRoom)
            {
                BroadcastState();
                HostBroadcastSystemChat($"房主把补位方式改成了「{BoardAutoModes.Describe(mode)}」");
            }
        }
    }

    /// <summary>是不是开了自动轮换（不是「手动安排」）。</summary>
    public bool AutoRotateEnabled => _autoRotateMode != BoardAutoRotateMode.Manual;

    /// <summary>自动轮换的一句话规则说明（RosterPanel 小字）。</summary>
    public string AutoRotateHintText
    {
        get
        {
            var pick = BoardAutoModes.Describe(_autoPickMode);
            return _autoRotateMode switch
            {
                BoardAutoRotateMode.LoserOut =>
                    $"输的下场：一局结束后赢家留在场上，输家下场；空位按「{pick}」从没上场的人里补。"
                    + "人数不够时保持原上场；排好后房主点「开始下一局」。",
                BoardAutoRotateMode.BothOut =>
                    $"双方都下场：一局结束后两个人都下场；空位按「{pick}」从没上场的人里补。"
                    + "人数不够时保持原上场；排好后房主点「开始下一局」。",
                _ => "手动安排：每局结束后由你（房主）选下一局上场的两个人，选好点「开始下一局」。",
            };
        }
    }

    // ---------------------------------------------------------------- 联机请求（悔棋 / 求和 / 再来一局 / 认输）

    /// <summary>请求悔棋（联机时按角色发给对手 / 房主；同机双人由子类自己处理，别调这个）。</summary>
    public void RequestUndo() => RequestPeer(BoardRequestTypes.Undo);

    /// <summary>求和。</summary>
    public void OfferDraw() => RequestPeer(BoardRequestTypes.Draw);

    /// <summary>
    /// 请求再来一局：客户端玩家 = 发请求给房主（房主决定）；房主自己 = 直接开始下一局。
    /// <b>同机双人 / 离线不要调这个</b>（子类自己改棋局状态即可）。
    /// </summary>
    public void RequestRematch()
    {
        if (IsLocalMode) return;
        if (!IsOnline)
        {
            SetNotice("还没进房间，不能请求再来一局", "DangerBrush");
            return;
        }
        if (IsHost)
        {
            if (CanStartNextGame) StartNextGameFromUi();
            else SetNotice("现在还不能开始下一局：两席都要有在线的选手，且本局已经结束", "DangerBrush");
            return;
        }
        if (!IsSeatedPlayer)
        {
            SetNotice("你在观战，不能请求再来一局（等房主安排上场）", "DangerBrush");
            return;
        }
        RequestPeer(BoardRequestTypes.Rematch);
    }

    /// <summary>
    /// 认输（联机）：房主是玩家时直接判负并广播；客户端玩家发请求给房主执行。
    /// <b>同机双人 / 离线不要调这个</b>。
    /// </summary>
    public void ResignOnline()
    {
        if (IsLocalMode) return;
        if (!IsOnline)
        {
            SetNotice("还没进房间，不能认输", "DangerBrush");
            return;
        }
        if (!IsSeatedPlayer)
        {
            SetNotice("你在观战，不能认输", "DangerBrush");
            return;
        }
        if (IsHost)
        {
            var side = LocalSide;
            try { ApplyResign(side); }
            catch (Exception ex) { SetNoticeInternal($"认输处理失败：{ex.Message}", "DangerBrush"); return; }
            SetNotice("你认输了，本局结束", "DangerBrush");
            AnnounceSystemChat("你认输了，本局结束");
            CacheGameSnapshot();
            BroadcastState();
            return;
        }

        SetNotice("已向房主认输，等待对局结束…", "DangerBrush");
        AppendNoticeChat("你认输了，等房主确认");
        SendOnSession(s => s.SendRequestAsync(BoardRequestTypes.Resign));
    }

    /// <summary>有没有「别人请求你，等你点同意 / 拒绝」。</summary>
    public bool HasPendingPrompt
    {
        get => _hasPendingPrompt;
        private set
        {
            if (!Set(ref _hasPendingPrompt, value)) return;
            InvalidateCommands();
        }
    }

    /// <summary>待确认请求的文案。</summary>
    public string PendingPromptText
    {
        get => _pendingPromptText;
        private set => Set(ref _pendingPromptText, value);
    }

    /// <summary>自己发的请求还在等对方回应。</summary>
    public bool HasPendingWait
    {
        get => _hasPendingWait;
        private set => Set(ref _hasPendingWait, value);
    }

    /// <summary>等待回应的文案。</summary>
    public string PendingWaitText
    {
        get => _pendingWaitText;
        private set => Set(ref _pendingWaitText, value);
    }

    /// <summary>本端（坐席玩家）主动发一个请求：房主直接按成员 id 发给对手，客户端发给房主转达。</summary>
    private void RequestPeer(string type)
    {
        if (IsLocalMode || _demoRoom) return;
        if (!IsOnline)
        {
            SetNotice("还没进房间，不能发这个请求", "DangerBrush");
            return;
        }
        if (!IsSeatedPlayer)
        {
            SetNotice("只有场上的选手才能发这个请求（你在观战）", "DangerBrush");
            return;
        }
        if (_hasPendingWait || _hasPendingPrompt)
        {
            SetNotice("已经有一个请求在处理中了，等它结束再说", "DangerBrush");
            return;
        }

        if (IsHost)
        {
            var opponentId = OtherSeatMemberId(LocalMemberId);
            if (opponentId.Length == 0)
            {
                SetNotice("另一席上没有人，发不了请求", "DangerBrush");
                return;
            }
            _hostWaitingOpponentId = opponentId;
            _hostWaitingType = type;
            SetPendingWait(type, $"已请求{RequestLabel(type)}，等待对方回应…");
            SetNotice($"已向{MemberDisplayName(opponentId)}请求{RequestLabel(type)}", "TextSecondaryBrush");
            AppendNoticeChat($"你请求{RequestLabel(type)}");
            SendOnSession(s => s.SendRequestToAsync(opponentId, type, null));
            return;
        }

        SetPendingWait(type, $"已请求{RequestLabel(type)}，等待房主转达对方回应…");
        SetNotice($"已请求{RequestLabel(type)}，等待回应…", "TextSecondaryBrush");
        AppendNoticeChat($"你请求{RequestLabel(type)}");
        SendOnSession(s => s.SendRequestAsync(type));
    }
}
