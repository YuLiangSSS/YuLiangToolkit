using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace YuLiangToolkit.Core.Input;

public sealed partial class GlobalShortcutEngine
{
    // ================================================================== 消息窗

    private Dispatcher? ResolveDispatcher()
    {
        var app = Application.Current;
        if (app is not null) return app.Dispatcher;
        lock (_gate) return _source?.Dispatcher;
    }

    private void RunOnUi(Action action)
    {
        var dispatcher = ResolveDispatcher();
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
            return;
        }

        if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished) return;
        try { dispatcher.Invoke(action); } catch { /* 退出流程忽略 */ }
    }

    private HwndSource EnsureWindow()
    {
        if (_source is not null) return _source;

        // 隐藏的顶层窗口：只收 WM_HOTKEY，不抢焦点、不进任务栏
        var source = new HwndSource(new HwndSourceParameters("YuLiangToolkitShortcutWindow")
        {
            WindowStyle = WsPopup,
            ExtendedWindowStyle = WsExToolWindow,
            Width = 0,
            Height = 0,
            PositionX = -32000,
            PositionY = -32000,
        });

        _hook = WndProc;
        source.AddHook(_hook);
        _source = source;
        return source;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WmHotkey) return IntPtr.Zero;

        handled = true;

        ShortcutBinding? binding;
        lock (_gate) _registerHotKeyBindings.TryGetValue(wParam.ToInt32(), out binding);
        if (binding is not null) InvokeHandler(binding);

        return IntPtr.Zero;
    }

    /// <summary>给注册表也算一下「这条组合会不会被别的绑定抢」（纯文本层面的辅助，不做系统探测）。</summary>
    public bool HasHookBinding(int id)
    {
        lock (_gate) return _hookBindings.Any(b => b.Id == id);
    }
    /// <summary>当前有几条绑定走的是键盘钩子（界面提示管理员窗口限制用）。</summary>
    public int HookBindingCount
    {
        get { lock (_gate) return _hookBindings.Count; }
    }

    // ================================================================== 释放

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        try { UnregisterAll(); } catch { /* 退出流程忽略 */ }

        try
        {
            if (_keyboardHook != IntPtr.Zero) UnhookWindowsHookEx(_keyboardHook);
        }
        catch { /* 忽略 */ }
        _keyboardHook = IntPtr.Zero;
        _keyboardProc = null;

        HwndSource? source;
        HwndSourceHook? hook;
        lock (_gate)
        {
            source = _source;
            hook = _hook;
            _source = null;
            _hook = null;
            _registerHotKeyBindings.Clear();
            _hookBindings.Clear();
        }

        if (source is null) return;
        try { if (hook is not null) source.RemoveHook(hook); } catch { /* 忽略 */ }
        try { source.Dispose(); } catch { /* 忽略 */ }
    }
}
