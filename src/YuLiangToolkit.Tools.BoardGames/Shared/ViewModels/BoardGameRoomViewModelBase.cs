using System.Collections.ObjectModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Net;
using YuLiangToolkit.Tools.BoardGames.Shared;

namespace YuLiangToolkit.Tools.BoardGames.Shared.ViewModels;

/// <summary>
/// 棋牌功能配置里「房间」相关的字段（五子棋 / 象棋的 Config 都实现它）。
/// 基类只碰这些，其余设置项是各游戏自己的事。
/// </summary>
public interface IBoardGameRoomConfig
{
    /// <summary>玩家名（别人看到的名字）。</summary>
    string PlayerName { get; set; }

    /// <summary>上次加入过的主机地址（下次打开自动带出来）。</summary>
    string LastJoinAddress { get; set; }

    /// <summary>开房时监听的端口（0 = 让系统分配）。</summary>
    int ListenPort { get; set; }

    /// <summary>房主上次选的自动上场方式（<c>manual</c> / <c>loserOut</c> / <c>bothOut</c>）。</summary>
    string AutoRotateMode { get; set; }

    /// <summary>房主上次选的补位方式（<c>rotation</c> / <c>random</c>）。</summary>
    string AutoPickMode { get; set; }
}

/// <summary>当前处于哪种玩法。</summary>
public enum BoardPlayMode
{
    /// <summary>没进房间（也没同机双人）：棋盘可以看，但不能下。</summary>
    Offline = 0,

    /// <summary>同机双人：两个人轮流用这一台电脑。</summary>
    Local = 1,

    /// <summary>主机（房主）：本端开房间，可以坐席位也可以只当房主/观战。</summary>
    Host = 2,

    /// <summary>客户端：连到别人的房间（坐席位 = 比赛，不坐 = 观战）。</summary>
    Client = 3,
}

/// <summary>
/// 一局棋的「状态快照」，基类用它判断暂停 / 能不能开始下一局 / 要不要自动轮换。
/// </summary>
/// <param name="Started">这一局已经开始（棋盘上真的有棋）。</param>
/// <param name="Over">这一局已经结束（分胜负 / 和棋 / 认输 / 禁手判负都算）。</param>
/// <param name="WinnerSide">赢家执哪边（<c>black</c>/<c>white</c>/<c>red</c>）；平局 / 不知道为 null。</param>
public readonly record struct BoardGameStatus(bool Started, bool Over, string? WinnerSide);

/// <summary>
/// 两个棋牌游戏 ViewModel 的公共基类，<b>多人房间版（协议 v2）</b>：
/// 房间生命周期、成员列表、两个上场席位、房主安排上场、自动轮换、观战 / 请求路由、断线重连。
///
/// <para><b>分工</b>：这里<b>不碰任何棋盘规则</b> —— 规则全在子类的 abstract 方法 / 钩子里；
/// 基类负责「谁是房主、谁在线、谁坐上哪个席位、下一局该谁上、请求该转给谁」。</para>
///
/// <para><b>线程约定</b>：<see cref="BoardRoomSession"/> 的事件都在后台线程触发，
/// 而且 <c>MemberJoined/MemberReconnected</c> 会在「网络线程、stateFactory 之前」同步回调 ——
/// 所以本类把<b>权威房间模型</b>（成员表 + 两个席位 + 自动轮换设置）加锁维护，
/// 事件处理器里<b>同步</b>更新模型；界面（<c>Members</c> 等）随后用 <c>Ui(...)</c> 刷新。
/// stateFactory 只读「权威房间模型 + 缓存的棋局快照」，不碰 UI 线程的游戏对象。</para>
///
/// <para><b>子类可以认为所有 virtual 钩子都在 UI 线程被调用</b>（demo 房间初始化那一下除外，
/// 它只填数据、不回调钩子）。</para>
/// </summary>
public abstract partial class BoardGameRoomViewModelBase : ToolViewModelBase
{
    /// <summary>聊天列表最多保留多少条（再多就丢最老的，避免长时间聊天把界面拖慢）。</summary>
    private const int MaxChatItems = 400;

    /// <summary>自动重连：两次尝试之间的间隔（毫秒）。自检可用环境变量 YLT_BOARD_RECONNECT_MS 临时缩短。</summary>
    private static readonly int ReconnectIntervalMs = ReadIntEnv("YLT_BOARD_RECONNECT_MS", 2_000);

    /// <summary>自动重连：最多尝试多少次。自检可用环境变量 YLT_BOARD_RECONNECT_TRIES 临时减少。</summary>
    private static readonly int ReconnectMaxAttempts = ReadIntEnv("YLT_BOARD_RECONNECT_TRIES", 30);

    /// <summary>自动重连：总共最多等多久（毫秒，默认 2 秒 × 30 次 = 60 秒）。</summary>
    private static readonly int ReconnectWindowMs = ReconnectIntervalMs * ReconnectMaxAttempts;

    /// <summary>「结束本局（作废）」的二次确认有效期（毫秒）：点第一下后 3 秒内没再点就自动取消。</summary>
    private const int AbortConfirmMs = 3_000;

    /// <summary>截图 / 演示开关：设了环境变量 <c>YLT_BOARD_DEMO_PAUSE=1</c> 时，界面固定表现为暂停状态（不联网）。</summary>
    private static readonly bool DemoPaused = Environment.GetEnvironmentVariable("YLT_BOARD_DEMO_PAUSE") is not null;

    /// <summary>
    /// 截图 / 演示开关：<c>YLT_BOARD_DEMO_ROOM=1</c> 假装房主开着一个 4 人房间；
    /// <c>=spectator</c> 假装客户端观战（本端 = 小红，不坐席位）。<b>不联网、不影响真实房间</b>。
    /// </summary>
    private static readonly string DemoRoomEnv =
        (Environment.GetEnvironmentVariable("YLT_BOARD_DEMO_ROOM") ?? "").Trim().ToLowerInvariant();

    /// <summary>读一个正整数环境变量（给自检 / 排错用；非法值用默认值）。</summary>
    private static int ReadIntEnv(string name, int fallback)
    {
        var text = Environment.GetEnvironmentVariable(name);
        return int.TryParse(text, out var value) && value is >= 1 and <= 600 ? value : fallback;
    }

    private readonly DispatcherTimer? _statusTimer;

    /// <summary>权威房间模型的锁（成员表 + 两席 id + 自动轮换设置）：网络线程和 UI 线程都会摸。</summary>
    private readonly object _roomGate = new();

    /// <summary>权威成员表（房主 + 客户端 + 掉线保留的成员）。会话的成员表<b>不含房主</b>，这里合并。</summary>
    private readonly Dictionary<string, BoardMemberInfo> _roomMembers = new(StringComparer.Ordinal);

    /// <summary>成员列表行（原地更新，界面直接绑）。</summary>
    private readonly Dictionary<string, BoardMemberItem> _memberItems = new(StringComparer.Ordinal);

    /// <summary>最近一次在 UI 线程生成的棋局快照（stateFactory 在网络线程只读它，不碰游戏对象）。</summary>
    private JsonElement _lastGameSnapshot;

    private IBoardGameRoomConfig? _roomCfg;
    private BoardRoomSession? _session;
    private BoardPlayMode _mode = BoardPlayMode.Offline;
    private bool _isRoomBusy;
    private bool _hasPeer;
    private string _peerName = "";
    private string _noticeText = "还没进入房间：开个房间等别人加入，或填地址加入别人的房间，也可以同机双人";
    private string _noticeBrushKey = "TextSecondaryBrush";
    private string _chatText = "";
    private string _listenPortText = "";
    private int _stateSeq;
    private int _fallbackJoinOrder;

    // ------- 权威房间模型（读写都进 _roomGate）-------
    private string _seatOneMemberId = "";
    private string _seatTwoMemberId = "";
    private BoardAutoRotateMode _autoRotateMode = BoardAutoRotateMode.Manual;
    private BoardAutoPickMode _autoPickMode = BoardAutoPickMode.Rotation;

    // ------- 对局 / 自动轮换 -------
    private bool _finishedNotified;
    private bool _hasPlayedGame;
    private bool _isAbortConfirming;
    private int _abortConfirmGeneration;

    // ------- 请求 / 应答 -------
    private bool _hasPendingPrompt;
    private string _pendingPromptText = "";
    private string _pendingRequestType = "";
    private string _pendingFromMemberId = "";
    private string _pendingFromName = "";
    private bool _hasPendingWait;
    private string _pendingWaitText = "";
    private string _pendingWaitType = "";
    private string _hostWaitingOpponentId = "";
    private string _hostWaitingType = "";
    private readonly Dictionary<string, PendingRelay> _relayPending = new(StringComparer.Ordinal);

    // ------- 断线重连 -------
    private bool _isReconnecting;
    private string _reconnectStatusText = "";
    private bool _clientOnline;
    private bool _closed;
    private int _reconnectGeneration;
    private string _lastMemberId = "";

    // ------- 演示房间 -------
    private bool _demoRoom;
    private bool _demoInitialized;
    private string _demoLocalMemberId = "";

    /// <summary>待转达的请求（房主是裁判：客户端 A 请求 → 房主转给对手 B → B 回应后房主应用）。</summary>
    private sealed record PendingRelay(string RequesterMemberId, string RequesterName, string Type);

    /// <summary>创建棋牌房间基类。</summary>
    /// <param name="toolId">功能 Id（同时是游戏 Id：<c>gomoku</c> / <c>xiangqi</c>）。</param>
    /// <param name="gameName">游戏中文名（用在文案里，例如「五子棋」）。</param>
    protected BoardGameRoomViewModelBase(string toolId, string gameName) : base(toolId)
    {
        GameName = string.IsNullOrWhiteSpace(gameName) ? "棋牌" : gameName.Trim();

        // ------- 命令（XAML 直接绑）-------
        StartHostCommand = new AsyncRelayCommand(_ => StartHostInternalAsync(), _ => CanJoin);
        JoinRoomCommand = new AsyncRelayCommand(_ => JoinRoomInternalAsync(), _ => CanJoin);
        LeaveRoomCommand = new AsyncRelayCommand(_ => LeaveRoomInternalAsync(), _ => CanLeaveRoom);
        StartLocalCommand = new RelayCommand(_ => StartLocalMode(), _ => !IsOnline && !_isRoomBusy);
        AcceptPendingCommand = new RelayCommand(_ => _ = AcceptPendingAsync(), _ => HasPendingPrompt);
        RejectPendingCommand = new RelayCommand(_ => _ = RejectPendingAsync(), _ => HasPendingPrompt);
        SendChatCommand = new RelayCommand(_ => SendChat(), _ => CanSendChat);
        ClearChatCommand = new RelayCommand(_ => ResetChat());
        CopyInviteCommand = new RelayCommand(_ => CopyToClipboard(InviteText));
        CopyTextCommand = new RelayCommand(p => CopyToClipboard(p as string ?? ""));

        SwapSeatsCommand = new RelayCommand(_ => SwapSeats(), _ => CanEditSeats);
        ClearSeatsCommand = new RelayCommand(_ => ClearSeats(), _ => CanEditSeats);
        StartNextGameCommand = new RelayCommand(_ => StartNextGameFromUi(), _ => CanStartNextGame);
        AbortGameCommand = new RelayCommand(_ => AbortGame(), _ => CanAbortGame);

        // ------- 延迟 / 对方名字会变，定时刷新一下摘要 -------
        if (Application.Current is not null)
        {
            _statusTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
            _statusTimer.Tick += (_, _) =>
            {
                if (!IsOnline) return;
                OnPropertyChanged(nameof(ConnectionSummary));
                OnPropertyChanged(nameof(ModeBadgeText));
            };
            _statusTimer.Start();
        }
    }

    // ---------------------------------------------------------------- 子类接入点

    /// <summary>游戏中文名（"五子棋" / "中国象棋"）。</summary>
    public string GameName { get; }

    /// <summary>游戏 Id（默认等于工具 Id；两个游戏不需要重写）。</summary>
    protected virtual string GameId => ToolId;

    /// <summary>当前这次房间会话（只读，<b>给自检 / 排错用</b>：例如 <c>CurrentSession?.AbortConnection()</c> 模拟断网）。</summary>
    public BoardRoomSession? CurrentSession => _session;

    /// <summary>
    /// 子类在构造里 <c>LoadConfig&lt;T&gt;()</c> 之后调用，把配置交给基类
    /// （玩家名 / 上次加入地址 / 监听端口 / 自动轮换设置双向绑定并自动落盘）。
    /// </summary>
    protected void AttachRoomConfig(IBoardGameRoomConfig cfg)
    {
        _roomCfg = cfg;
        _listenPortText = cfg.ListenPort is >= 0 and <= 65535 ? cfg.ListenPort.ToString() : "0";
        lock (_roomGate)
        {
            _autoRotateMode = BoardAutoModes.ParseRotate(cfg.AutoRotateMode);
            _autoPickMode = BoardAutoModes.ParsePick(cfg.AutoPickMode);
        }
        OnPropertyChanged(nameof(PlayerName));
        OnPropertyChanged(nameof(JoinAddress));
        OnPropertyChanged(nameof(ListenPortText));
        OnPropertyChanged(nameof(ListenPort));
        InitDemoRoomIfNeeded();
    }

    /// <summary>本端玩家名（空的话给个默认名，免得别人看到一个空白名字）。</summary>
    protected string LocalName => string.IsNullOrWhiteSpace(PlayerName) ? "玩家" : PlayerName.Trim();

    // ---------------------------------------------------------------- 配置绑定

    /// <summary>玩家名（双向落 <see cref="IBoardGameRoomConfig.PlayerName"/>）。</summary>
    public string PlayerName
    {
        get => _roomCfg?.PlayerName ?? "";
        set
        {
            if (_roomCfg is null || _roomCfg.PlayerName == value) return;
            _roomCfg.PlayerName = value ?? "";
            OnPropertyChanged();
            // 房主在房间里改名字：更新权威模型里的房主名（下一局 / 下次广播生效）
            if (IsHost && IsOnline && !_demoRoom) UpdateHostMemberName(LocalName);
        }
    }

    /// <summary>加入房间时要连的地址（<c>192.168.1.5:5310</c> / <c>[::1]:5310</c> / 域名:端口）。</summary>
    public string JoinAddress
    {
        get => _roomCfg?.LastJoinAddress ?? "";
        set
        {
            if (_roomCfg is null || _roomCfg.LastJoinAddress == value) return;
            _roomCfg.LastJoinAddress = value ?? "";
            OnPropertyChanged();
        }
    }

    /// <summary>开房端口文本（<c>0</c> = 自动挑；非法文本按上次有效值处理）。</summary>
    public string ListenPortText
    {
        get => _listenPortText;
        set
        {
            var text = value ?? "";
            if (_listenPortText == text) return;
            _listenPortText = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ListenPort));
            if (_roomCfg is not null && int.TryParse(text.Trim(), out var port) && port is >= 0 and <= 65535)
                _roomCfg.ListenPort = port;
        }
    }

    /// <summary>实际要用的监听端口（0 = 让系统分配）。</summary>
    public int ListenPort
    {
        get
        {
            var text = ListenPortText.Trim();
            if (text.Length > 0 && int.TryParse(text, out var parsed) && parsed is >= 0 and <= 65535)
                return parsed;
            return _roomCfg?.ListenPort is >= 0 and <= 65535 ? _roomCfg.ListenPort : 0;
        }
    }

}
