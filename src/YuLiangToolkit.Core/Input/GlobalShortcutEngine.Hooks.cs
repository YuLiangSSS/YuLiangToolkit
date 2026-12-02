using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace YuLiangToolkit.Core.Input;

public sealed partial class GlobalShortcutEngine
{
    // ================================================================== 键盘钩子（通道 B）

    /// <summary>只在真的存在「钩子通道」的绑定时才装钩子，用完立刻卸（不长期挂着拖慢系统键盘）。</summary>
    private void UpdateKeyboardHook()
    {
        var needed = _hookBindings.Count > 0;
        if (needed)
        {
            if (_keyboardHook != IntPtr.Zero) return;

            _keyboardProc ??= KeyboardHookProc;
            _keyboardHook = SetWindowsHookEx(WhKeyboardLl, _keyboardProc, GetModuleHandle(null), 0);
            if (_keyboardHook == IntPtr.Zero)
            {
                LastError = $"键盘钩子安装失败（Win32 错误 {Marshal.GetLastWin32Error()}），多键组合与分步快捷键不可用";
                _keyboardProc = null;
                return;
            }

            _sequenceTimer ??= new DispatcherTimer(DispatcherPriority.Input)
            {
                Interval = TimeSpan.FromMilliseconds(SequenceTimeout),
            };
            _sequenceTimer.Tick += (_, _) => CancelSequence();
            return;
        }

        ResetSequence();
        if (_keyboardHook == IntPtr.Zero) return;

        try { UnhookWindowsHookEx(_keyboardHook); } catch { /* 退出流程忽略 */ }
        _keyboardHook = IntPtr.Zero;
        _keyboardProc = null;
        lock (_gate)
        {
            _pressed.Clear();
            _pressedKeys.Clear();
        }
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode < 0) return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);

        try
        {
            var message = wParam.ToInt32();
            var data = Marshal.PtrToStructure<KbdLlHookStruct>(lParam);
            var key = NormalizeHookKey((int)data.vkCode);

            if (message is WmKeyDown or WmSysKeyDown)
            {
                if (HandleKeyDown(key)) return (IntPtr)1;   // 吞掉：不传给前台程序
            }
            else if (message is WmKeyUp or WmSysKeyUp)
            {
                HandleKeyUp(key);
            }
        }
        catch
        {
            // 钩子回调里抛异常会直接带崩进程：一律咽掉
        }

        return CallNextHookEx(_keyboardHook, nCode, wParam, lParam);
    }

    /// <summary>钩子给的是左右键码，这里归一成通用修饰键，和 <see cref="KeyCombo"/> 的口径一致。</summary>
    private static int NormalizeHookKey(int virtualKey)
    {
        // 小键盘键在低级钩子里带 KEY_EV_EXTENDED 区分，但这里统一按通用键处理即可
        return KeyComboNames.NormalizeModifier(virtualKey);
    }

    /// <summary>返回 true = 吞掉这次按键（不给前台程序）。</summary>
    private bool HandleKeyDown(int key)
    {
        lock (_gate)
        {
            // 按住集合是判定依据：修饰键与主键都要记（否则组合永远匹配不上）
            if (!_pressed.Add(key)) return false;   // 连发（按住不放）不重复触发

            if (!KeyComboNames.IsModifier(key)) _pressedKeys.Add(key);
        }

        // ① 正在等第二步？
        if (_pendingSequence is { Secondary: { } second } pending)
        {
            if (MatchesCurrentCombo(second))
            {
                ResetSequence();
                InvokeHandler(pending);
                return true;   // 第二步也吞掉（与第一步一致，避免前台多打一个字符）
            }

            // 按了不匹配的主键 → 本次分步作废。
            // ⚠ 这一下**也吞掉**（按需求）：既然用户已经在「等第二步」的状态里，
            // 漏给前台就会在编辑器里多打一个字符；宁可吞掉并弹一条「未被识别」的提示。
            if (!KeyComboNames.IsModifier(key))
            {
                var expected = pending.Secondary;
                var actual = KeyCombo.FromKeys(_pressed);   // _pressed 里已经包含刚按下的这个键

                ClearPendingSequence();   // 只清状态，不抛「超时作废」事件
                try { SequenceRejected?.Invoke(this, new SequenceRejectedEventArgs(actual, expected)); }
                catch { /* 提示失败不影响吞键 */ }
                return true;
            }
            return false;
        }

        // ② 先看分步的「第一步」——分步要先吃掉，否则前台会同时收到 Ctrl+K
        ShortcutBinding? sequenceMatch = null;
        lock (_gate)
        {
            sequenceMatch = _hookBindings.FirstOrDefault(b =>
                b.Kind == ShortcutKind.Sequence && MatchesCurrentCombo(b.Primary));
        }

        if (sequenceMatch is not null)
        {
            _pendingSequence = sequenceMatch;

            // 不限时模式下不启动计时器：一直等到用户按对第二步、或按了不匹配的键
            if (!IsSequenceTimeoutUnlimited)
            {
                _sequenceTimer!.Interval = TimeSpan.FromMilliseconds(SequenceTimeout);
                _sequenceTimer.Stop();
                _sequenceTimer.Start();
            }

            try { SequenceStarted?.Invoke(this, sequenceMatch.Primary); } catch { /* 通知失败不影响识别 */ }
            return true;
        }

        // ③ 再找「多主键同时按」的单步绑定
        ShortcutBinding? singleMatch = null;
        lock (_gate)
        {
            singleMatch = _hookBindings.FirstOrDefault(b =>
                b.Kind == ShortcutKind.Single && MatchesCurrentCombo(b.Primary));
        }

        if (singleMatch is not null)
        {
            InvokeHandler(singleMatch);
        }

        return false;
    }

    private void HandleKeyUp(int key)
    {
        lock (_gate)
        {
            _pressed.Remove(key);
            _pressedKeys.Remove(key);
        }
    }

    /// <summary>当前按住的键是不是刚好等于这条组合（修饰键 + 主键都必须全按下，且没有多按别的键）。</summary>
    private bool MatchesCurrentCombo(KeyCombo combo)
    {
        lock (_gate)
        {
            if (combo.IsEmpty) return false;

            var currentKeys = new HashSet<int>(_pressedKeys);

            // 主键必须完全一致（多按任何一个主键都不算命中）
            if (!currentKeys.SetEquals(combo.Keys)) return false;

            // 修饰键：按住里必须包含组合要求的全部修饰键
            foreach (var modifier in combo.Modifiers)
            {
                if (!_pressed.Contains(KeyComboNames.NormalizeModifier(modifier))) return false;
            }
            return true;
        }
    }

    /// <summary>分步超时 / 被打断：回到待命。</summary>
    private void CancelSequence()
    {
        if (_pendingSequence is not null)
        {
            _pendingSequence = null;
            try { SequenceCancelled?.Invoke(this, EventArgs.Empty); } catch { /* 忽略 */ }
        }

        try { _sequenceTimer?.Stop(); } catch { /* 忽略 */ }
    }

    /// <summary>
    /// 只清掉「正在等第二步」的状态，**不**抛 <see cref="SequenceCancelled"/>。
    /// <para>用于「按了不匹配的键」：那条路径要抛的是 <see cref="SequenceRejected"/>，
    /// 界面据此换一条「没认出来」的提示，而不是静默收起。</para>
    /// </summary>
    private void ClearPendingSequence()
    {
        _pendingSequence = null;
        try { _sequenceTimer?.Stop(); } catch { /* 忽略 */ }
    }

    private void ResetSequence()
    {
        _pendingSequence = null;
        try { _sequenceTimer?.Stop(); } catch { /* 忽略 */ }
        lock (_gate)
        {
            _pressed.Clear();
            _pressedKeys.Clear();
        }
    }

    private void InvokeHandler(ShortcutBinding binding)
    {
        try { binding.Handler(binding); }
        catch { /* 快捷键回调异常不能漏进消息循环 */ }
    }
}
