using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using YuLiangToolkit.App.Models;
using YuLiangToolkit.App.Rendering;
using YuLiangToolkit.App.Themes;
using YuLiangToolkit.App.Views;
using YuLiangToolkit.Core.Configuration;
using YuLiangToolkit.Core.Effects;
using YuLiangToolkit.Core.Input;
using YuLiangToolkit.Core.Maintenance;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Core.Services;
using YuLiangToolkit.Core.Shell;
using YuLiangToolkit.Core.Storage;
using YuLiangToolkit.Core.Tools;

// 避开 System.Windows.ThemeMode（WPF 自带的同名枚举）：本文件的 ThemeMode 一律指外壳的深浅模式
using ThemeMode = YuLiangToolkit.App.Themes.ThemeMode;

namespace YuLiangToolkit.App.ViewModels;

public partial class MainViewModel
{
    // ---------- 工具切换 / 后台保活 ----------

    /// <summary>
    /// 「导入配置」写完盘之后刷新界面：与 <see cref="RefreshAfterShellConfigReset"/> 同样的重放清单，
    /// 但<b>不</b>把任何东西改成默认值 —— 一切以刚导入的配置为准。
    ///
    /// <para>与重置版的差别：不清调试覆盖（用户可能正用 <c>YLT_THEME</c> 之类的调试参数）、
    /// 不 <see cref="ResetRenderGpu"/>（渲染 GPU 是系统级设置、要重启才生效，交给用户自己决定）、
    /// 不把标签墙 / 特效勾选的「临时展开状态」推回默认。</para>
    /// </summary>
    public void RefreshAfterConfigImport(IReadOnlyList<string> affectedToolIds)
    {
        // 被覆盖配置的功能很可能还开着旧界面 / 旧内存配置：丢掉缓存，下次进来按新配置重建
        foreach (var toolId in affectedToolIds)
        {
            if (string.Equals(toolId, ShellToolId, StringComparison.OrdinalIgnoreCase)) continue;
            DropCachedToolView(toolId);
        }

        // 外壳自己的配置（主题 / 背景 / 粒子 / 主页卡片…）——这些都不是绑定，要重放一遍
        InitializeThemePalettes();          // 配色卡片按导入进来的配色重新选默认项
        EnsureSystemThemeTimer();
        ApplyTheme(force: true);            // 主题 / 色调 / 外观模式
        ReloadBackgroundImage();            // 背景图（导入包里已换成新文件 / 新路径，这里读配置重挂）
        ReloadCustomCursorImage();          // 自定义光标

        InitializeEffects();
        OnPropertyChanged(nameof(AutoEffectOptions));
        OnPropertyChanged(nameof(ClickEffectOptions));
        NotifyTuningChanged();
        SyncThemeBlurOptions();
        SyncContextMenuOptions();
        SyncCloudOptions();
        ApplyPaneSplitterHintOpacity();     // 分隔条提示线透明度

        OnPropertyChanged(nameof(RenderGpuRestartPending));   // 导入的渲染设置可能要重启才生效
        SyncStartWithWindowsOnStartup();     // 导入的开机自启设置要落到注册表（不影响本次运行）
        OnPropertyChanged(string.Empty);     // 其余所有绑定（主题单选、粒子颜色、关闭行为、标签墙…）全部重读
        NotifyUiThemeChanged();
        RebuildNavItems();                   // 快捷栏开关 / 内容
        RefreshToolCards();                  // 「最近使用」等卡片状态
        RefreshHeader();
    }

    /// <summary>
    /// 切换功能前通知上一个工具：落盘未保存的配置、停止后台任务。
    /// <para>如果它说自己要「后台继续」（<see cref="IBackgroundTool"/>），就**把视图留着不销毁**
    /// —— 视图一销毁，里面的播放器也就没了；左下角的迷你条会接管暂停 / 换歌。</para>
    /// </summary>
    private void CloseCurrentTool()
    {
        if (CurrentView is not FrameworkElement fe || fe.DataContext is not ToolViewModelBase vm) return;

        if (vm is IBackgroundTool background && background.KeepAliveOnLeave)
        {
            KeepAliveView(fe, vm, background);
            return;
        }

        // 其它工具：把视图连同 ViewModel 一起留着，切回来原样挂回去 —— 打开的文件 / 文件夹 / 列表 /
        // 游戏局面 / 下载进度都还在。真释放只发生在三种情况：缓存超上限被淘汰、重建配置、程序退出。
        CacheToolView(fe, vm);

        // 当前这个工具不再要求后台保活：只有「保活的就是它自己」时才放掉（并且先停声）。
        if (ReferenceEquals(_keptAliveView, fe))
        {
            ClearKeptAlive(stopPlayback: true);
        }
    }

    /// <summary>把工具视图放进缓存（只留一份；同一工具已有旧视图时先真的 Dispose 掉旧的）。</summary>
    private void CacheToolView(FrameworkElement view, ToolViewModelBase vm)
    {
        try { vm.ConfigStore.Flush(); } catch { /* 落盘失败不影响切换 */ }

        var id = vm.ToolId;
        if (_toolViewCache.TryGetValue(id, out var old) && !ReferenceEquals(old, view))
        {
            DisposeToolView(old);
        }

        _toolViewCache[id] = view;
        _toolViewCacheOrder.Remove(id);
        _toolViewCacheOrder.Add(id);

        while (_toolViewCacheOrder.Count > MaxCachedToolViews)
        {
            var oldest = _toolViewCacheOrder[0];
            _toolViewCacheOrder.RemoveAt(0);
            if (_toolViewCache.Remove(oldest, out var evicted)) DisposeToolView(evicted);
        }
    }

    /// <summary>从缓存取回某个工具的视图（取不到 / 工具 Id 对不上返回 null）。</summary>
    private FrameworkElement? TryTakeCachedToolView(string toolId)
    {
        if (!_toolViewCache.Remove(toolId, out var view)) return null;

        _toolViewCacheOrder.Remove(toolId);

        if (view.DataContext is ToolViewModelBase vm
            && string.Equals(vm.ToolId, toolId, StringComparison.OrdinalIgnoreCase))
        {
            vm.NotifyOpened();   // 恢复后台自动保存（离开时 Flush 过，但没 StopWatching 也不冲突）
            return view;
        }

        DisposeToolView(view);
        return null;
    }

    /// <summary>真的丢掉一个缓存视图：先让工具清理（停定时器 / 后台任务 / 释放文档），再 Dispose。</summary>
    private static void DisposeToolView(FrameworkElement view)
    {
        if (view.DataContext is not ToolViewModelBase vm) return;
        try { vm.NotifyClosed(); } catch { /* 清理失败不影响切换 */ }
        try { vm.Dispose(); } catch { /* 同上 */ }
    }

    /// <summary>
    /// 程序退出 / 系统关机前，把当前工具和所有缓存工具都关掉（本来就该在 App.Exit 里调）。
    /// 不调用的话，缓存里的定时器 / 后台任务会一直活到进程结束。
    /// </summary>
    public void ShutdownTools()
    {
        _systemThemeTimer.Stop();
        _titleBarClockTimer.Stop();

        if (CurrentView is FrameworkElement current) DisposeToolView(current);
        CurrentView = null;

        foreach (var view in _toolViewCache.Values.ToList()) DisposeToolView(view);
        _toolViewCache.Clear();
        _toolViewCacheOrder.Clear();

        ClearKeptAlive(stopPlayback: true);
    }

    /// <summary>
    /// 真正退出前问一遍所有还活着的工具「有没有未保存的东西」。
    ///
    /// <para>只认实现了 <see cref="ICloseConfirmer"/> 的工具（目前是谱面编辑器）。
    /// 任意一个返回 false（用户点了「取消」）就中止退出。</para>
    ///
    /// <para>⚠ 顺序：先问**当前页**（用户眼前那个），再问缓存里的 —— 缓存里的工具也改过东西。</para>
    /// </summary>
    /// <returns>true = 可以退出；false = 用户取消。</returns>
    public bool ConfirmCloseTools()
    {
        var seen = new HashSet<ToolViewModelBase>();

        // 当前页优先（用户眼前那个）
        if (CurrentView is FrameworkElement currentPage &&
            currentPage.DataContext is ToolViewModelBase currentVm &&
            !ConfirmOne(currentVm, seen))
        {
            return false;
        }

        // 缓存里的工具也改过东西
        foreach (var view in _toolViewCache.Values)
        {
            if (view.DataContext is not ToolViewModelBase vm) continue;
            if (!ConfirmOne(vm, seen)) return false;
        }

        return true;
    }

    private static bool ConfirmOne(ToolViewModelBase vm, HashSet<ToolViewModelBase> seen)
    {
        if (!seen.Add(vm)) return true;
        if (vm is not ICloseConfirmer confirmer) return true;

        try
        {
            return confirmer.ConfirmClose();
        }
        catch
        {
            // 确认流程出错时不要困住用户（但也别吞掉真正需要的保存：错误已由工具自己记日志）
            return true;
        }
    }

    /// <summary>「重建配置」后把该工具缓存里的旧视图丢掉，下次打开按新配置重新建（否则界面还是旧设置）。</summary>
    private void DropCachedToolView(string toolId)
    {
        if (!_toolViewCache.Remove(toolId, out var view)) return;
        _toolViewCacheOrder.Remove(toolId);
        DisposeToolView(view);
    }

    /// <summary>留住一个后台视图（只留一份；旧视图真要丢掉时先停声）。</summary>
    private void KeepAliveView(FrameworkElement view, ToolViewModelBase vm, IBackgroundTool background)
    {
        if (ReferenceEquals(_keptAliveView, view)) return;

        ClearKeptAlive(stopPlayback: true);   // 旧的背景视图不会再回来：先停声，避免两个播放器同时响

        _keptAliveView = view;
        _keptAliveTool = Tools.FirstOrDefault(t => t.Id == vm.ToolId);
        _keptAliveBackground = background;
        background.BackgroundStateChanged -= OnBackgroundStateChanged;
        background.BackgroundStateChanged += OnBackgroundStateChanged;

        UpdateMiniPanel();
    }

    /// <summary>
    /// 放掉后台视图的引用。
    /// <para><paramref name="stopPlayback"/> = true 表示这个视图**真的不要了**（不会再挂回界面）：
    /// 必须让工具先停掉后台播放（<see cref="IBackgroundTool.StopBackgroundPlayback"/>），
    /// 否则 MediaElement 还挂着媒体继续出声、又没人能控制它 —— 就是「重复音频 / 偶发断音」的来源。</para>
    /// <para>只是「拿到引用、马上原样复用」时传 false（例如打开播放器复用保活的视图）。</para>
    /// </summary>
    private void ClearKeptAlive(bool stopPlayback)
    {
        if (_keptAliveBackground is not null)
        {
            _keptAliveBackground.BackgroundStateChanged -= OnBackgroundStateChanged;
            if (stopPlayback)
            {
                try { _keptAliveBackground.StopBackgroundPlayback(); }
                catch { /* 释放流程里别把切换页面搞崩 */ }
            }
        }

        _keptAliveView = null;
        _keptAliveTool = null;
        _keptAliveBackground = null;
        UpdateMiniPanel();
    }

    private void OnBackgroundStateChanged(object? sender, EventArgs e) => UpdateMiniPanel();

    /// <summary>
    /// 迷你条只在「后台工具不在前台」且「它自己说该显示」时出现。
    /// 前台 / 后台的判定用视图实例比较，不需要工具自己汇报。
    /// </summary>
    private void UpdateMiniPanel()
    {
        var show = _keptAliveView is not null
                   && _keptAliveBackground is not null
                   && !ReferenceEquals(CurrentView, _keptAliveView)
                   && _keptAliveBackground.ShowMiniPanel;

        MiniPanelSource = show ? _keptAliveView!.DataContext : null;
        MiniPanelVisible = show;
    }

    /// <summary>记一笔“这个功能刚被用过”（“最近使用”排序与卡片提示都靠它）。</summary>
    private void MarkToolUsed(string toolId)
    {
        _shell.MarkUsed(toolId);   // 字典改动会被 ToolConfigStore 的后台内容比对捡到并落盘
        var card = _allCards.FirstOrDefault(c => c.Id == toolId);
        if (card is not null) card.LastUsed = DateTime.Now;
    }

    /// <summary>打开一个工具页。<paramref name="markUsed"/>=false 用于按历史回放（不刷新“最近使用”）。</summary>
    private void OpenTool(ITool tool, bool markUsed = true)
    {
        CloseCurrentTool();
        if (markUsed) MarkToolUsed(tool.Id);

        _pageKind = ShellPageKind.Tool;
        _currentTool = tool;
        _currentToolNode = _catalogRoot.FindByPath(tool.CategoryPath) ?? _catalogRoot;
        _currentNode = _currentToolNode;

        _syncingNav = true;
        SelectedNavItem = FindNavItemForTool(tool);
        _syncingNav = false;

        // 之前被“后台保活”的正是这个工具的视图 → 原样挂回去：播放不断，列表 / 设置状态都还在
        // （判据用**视图自己 DataContext 的 ToolId**，不依赖 _keptAliveTool 的工具查找结果）
        FrameworkElement? reused = null;
        if (_keptAliveView is { } kept
            && kept.DataContext is ToolViewModelBase keptVm
            && string.Equals(keptVm.ToolId, tool.Id, StringComparison.OrdinalIgnoreCase))
        {
            reused = kept;
            ClearKeptAlive(stopPlayback: false);   // 马上复用它：**不能**停声
        }
        else
        {
            // 普通工具：从「离开时留下的视图缓存」里原样拿回来（ViewModel / 打开的文件 / 阅读位置都还在）
            reused = TryTakeCachedToolView(tool.Id);
        }

        CurrentView = reused ?? tool.CreateView();
        (reused?.DataContext as ToolViewModelBase)?.NotifyOpened();   // 恢复后台自动保存

        UpdateBreadcrumbs();
        RefreshHeader();
        RecordHistory(ShellLocation.ForTool(tool));
        CurrentTitle = tool.Name;
        UpdateMiniPanel();
    }
}
