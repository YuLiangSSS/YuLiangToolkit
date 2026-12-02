using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoreAi = YuLiangToolkit.Core.AI;
using YuLiangToolkit.Tools.Live2D.Ai;
using YuLiangToolkit.Tools.Live2D.Audio;
using YuLiangToolkit.Tools.Live2D.Play;
using YuLiangToolkit.Tools.Live2D.Interop;
using YuLiangToolkit.Tools.Live2D.Mocap;
using YuLiangToolkit.Tools.Live2D.Model;
using YuLiangToolkit.Tools.Live2D.Rendering;
using YuLiangToolkit.Tools.Live2D.Speech;
using YuLiangToolkit.Tools.Live2D.ViewModels;
using YuLiangToolkit.Tools.Live2D.Views;

namespace YuLiangToolkit.Tools.Live2D;

public sealed partial class Live2DSession
{
    public void RefreshPetHotkeysQuietly()
    {
        try { _pet?.ApplyHotkeys(); } catch { /* 改键流程里不能因为注册失败把界面卡住 */ }
    }

    /// <summary>显示桌宠（模型没加载就开始加载；加载完成前窗口是透明的）。</summary>
    public void ShowPet()
    {
        if (_shutdown) return;
        EnsureInitialized();
        HookWindowClose();

        var vm = EnsureViewModel();
        vm.Cfg.PetEnabled = true;
        EnsureModelLoaded();

        if (_pet is not null)
        {
            try { _pet.RefreshFromConfig(); } catch { /* 忽略 */ }
            UpdateFrameLoop();
            return;
        }

        try
        {
            var pet = new PetWindow(this);
            pet.Closed += OnPetClosed;
            _pet = pet;
            pet.Show();
            UpdateFrameLoop();            ApplyMocapSettings();   // 桌宠也算「有人看着」→ 动捕可以开始采集
            ApplyMusicSettings();   // 音乐回环同理
            StateChanged?.Invoke(this, EventArgs.Empty);
            PetVisibilityChanged?.Invoke(this, EventArgs.Empty);

            // 桌宠出来时按配置自动带出 AI 聊天窗（默认开；不想每次弹就在设置卡里关掉）
            if (vm.Cfg.AiChatAutoOpen) ShowAiChatWindow();
        }
        catch (Exception ex)
        {
            _pet = null;
            vm.Log("桌宠窗口打开失败：" + ex.Message);
        }
    }

    /// <summary>隐藏桌宠（页面也关着时帧循环随之停下，摄像头 / 音频回环也随之关闭）。</summary>
    public void HidePet()
    {
        if (_viewModel is not null) _viewModel.Cfg.PetEnabled = false;
        // 聊天窗是「贴桌宠」的：桌宠隐藏时一起收起来，避免一个无主窗口飘在桌面上
        if (IsAiChatWindowVisible) HideAiChatWindow();
        ClearFoodLayer();
        ClosePetInternal(raiseEvent: true);
        UpdateFrameLoop();
        ApplyMocapSettings();
        ApplyMusicSettings();
    }

    /// <summary>显示 / 隐藏桌宠。</summary>
    public void TogglePet()
    {
        if (_pet is not null) HidePet();
        else ShowPet();
    }

    /// <summary>桌宠居中到主屏工作区。</summary>
    public void CenterPet()
    {
        try
        {
            _pet?.CenterOnScreen();
            _viewModel?.SetStatus("桌宠已居中");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("桌宠居中失败：" + ex.Message);
        }
    }

    /// <summary>桌宠回到默认位置（主屏右下角）并恢复默认大小。</summary>
    public void ResetPetPosition()
    {
        try
        {
            _pet?.ResetPositionToDefault();
            _viewModel?.SetStatus("桌宠位置已重置");
        }
        catch (Exception ex)
        {
            _viewModel?.Log("重置桌宠位置失败：" + ex.Message);
        }
    }

    /// <summary>配置变化后让桌宠窗口重新套用外观（宽高 / 不透明度 / 置顶 / 点击穿透）。</summary>
    public void ApplyPetConfig()
    {
        try { _pet?.RefreshFromConfig(); } catch { /* 忽略 */ }
    }

    private void ClosePetInternal(bool raiseEvent)
    {
        var pet = _pet;
        if (pet is null) return;
        _pet = null;
        try { pet.Closed -= OnPetClosed; } catch { /* 忽略 */ }
        try { pet.CloseForShutdown(); } catch { /* 忽略 */ }
        try { pet.Close(); } catch { /* 忽略 */ }
        UpdateFrameLoop();
        ApplyMocapSettings();
        if (!raiseEvent) return;
        StateChanged?.Invoke(this, EventArgs.Empty);
        PetVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnPetClosed(object? sender, EventArgs e)
    {
        if (sender is not PetWindow pet || !ReferenceEquals(pet, _pet)) return;
        _pet = null;
        if (_viewModel is not null) _viewModel.Cfg.PetEnabled = false;
        SaveConfigNow();
        if (IsAiChatWindowVisible) HideAiChatWindow();
        ClearFoodLayer();
        UpdateFrameLoop();
        ApplyMocapSettings();   // 桌宠关了、页面也没开 → 关闭摄像头
        ApplyMusicSettings();   // 音频回环同理

        // 桌宠关了、页面也没开：眼神回正
        if (!_pageActive)
        {
            try { _runtime?.ClearEyeTrackingTarget(); } catch { /* 忽略 */ }
        }

        StateChanged?.Invoke(this, EventArgs.Empty);
        PetVisibilityChanged?.Invoke(this, EventArgs.Empty);
    }

    // ===================== 生命周期 / 退出 =====================

    private void EnsureInitialized()
    {
        if (_initialized) return;
        _initialized = true;
        try
        {
            if (Application.Current is { } app) app.Exit += OnApplicationExit;
        }
        catch { /* 无 Application（理论上不会发生）忽略 */ }
        HookWindowClose();
    }

    /// <summary>挂主窗口关闭事件：主窗口一关就释放桌宠，否则最后一个窗口永远不关、进程退不掉。</summary>
    private void HookWindowClose()
    {
        if (_windowCloseHooked) return;
        if (Application.Current?.MainWindow is not { } window) return;
        _windowCloseHooked = true;
        try { window.Closed += OnMainWindowClosed; } catch { /* 忽略 */ }
    }

    private void UnhookWindowClose()
    {
        if (!_windowCloseHooked) return;
        _windowCloseHooked = false;
        try
        {
            if (Application.Current?.MainWindow is { } window) window.Closed -= OnMainWindowClosed;
        }
        catch { /* 忽略 */ }
    }

    private void OnApplicationExit(object? sender, ExitEventArgs e) => Shutdown();

    private void OnMainWindowClosed(object? sender, EventArgs e) => Shutdown();

    // ===================== 日志快捷方式 =====================

    /// <summary>往工具页日志里追加一行（可能在后台线程调用）。</summary>
    public void Log(string message) => _viewModel?.Log(message);
}
