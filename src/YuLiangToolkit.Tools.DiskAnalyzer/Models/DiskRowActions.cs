using System.Windows;
using YuLiangToolkit.Core.Mvvm;
using YuLiangToolkit.Tools.DiskAnalyzer.Services;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Models;

/// <summary>
/// 结果列表 / 树里的一行（右键菜单、工具条按钮统一按这个接口取信息）。
/// 两个实现：<see cref="DiskEntry"/>（树 / 子项）与 <see cref="DiskFileEntry"/>（文件清单）。
/// </summary>
public interface IDiskRow
{
    /// <summary>完整路径。</summary>
    string FullPath { get; }

    /// <summary>显示名。</summary>
    string Name { get; }

    /// <summary>字节数。</summary>
    long SizeBytes { get; }

    /// <summary>大小文案。</summary>
    string SizeText { get; }

    /// <summary>是不是文件夹。</summary>
    bool IsDirectory { get; }
}

/// <summary>
/// 右键菜单 / 行按钮的动作集合。
///
/// <para><b>为什么命令放在这里而不是 ViewModel 上</b>：WPF 的 <see cref="ContextMenu"/> 不在可视树里，
/// 但会继承它挂靠那一行的 DataContext。把命令挂在行对象能拿到的共享实例上，
/// 菜单项就只用写 <c>Command="{Binding Actions.DeleteCommand}"</c> + <c>CommandParameter="{Binding}"</c>，
/// 不用每个模板都去 PlacementTarget 里翻 ViewModel。</para>
/// </summary>
public sealed class DiskRowActions
{
    private static readonly Lazy<DiskRowActions> LazyInstance = new(() => new DiskRowActions(), true);

    /// <summary>进程级共享实例（行对象通过 <c>Actions</c> 属性暴露它）。</summary>
    public static DiskRowActions Instance => LazyInstance.Value;

    private DiskRowActions()
    {
        OpenCommand = new RelayCommand(parameter => OpenRow(parameter, reveal: false));
        RevealCommand = new RelayCommand(parameter => OpenRow(parameter, reveal: true));
        CopyPathCommand = new RelayCommand(parameter => CopyRow(parameter, RowCopyKind.Path));
        CopyNameCommand = new RelayCommand(parameter => CopyRow(parameter, RowCopyKind.Name));
        CopySizeCommand = new RelayCommand(parameter => CopyRow(parameter, RowCopyKind.Size));
        ComputeHashCommand = new AsyncRelayCommand(parameter => ComputeHashAsync(parameter));
        DeleteCommand = new AsyncRelayCommand(parameter => DeleteRowAsync(parameter, permanently: false));
        DeletePermanentlyCommand = new AsyncRelayCommand(parameter => DeleteRowAsync(parameter, permanently: true));
        PropertiesCommand = new RelayCommand(parameter => ShowProperties(parameter));
    }

    /// <summary>状态提示（由 ViewModel 接到自己的状态栏 / 日志）。</summary>
    public event Action<string>? Status;

    /// <summary>删除成功（参数是被删的行），ViewModel 用来把大小从父节点里减掉。</summary>
    public event Action<IDiskRow>? Deleted;

    /// <summary>是否走「永久删除」（由配置决定，ViewModel 在构造时同步进来）。</summary>
    public bool DeletePermanentlyByDefault { get; set; }

    /// <summary>删除前是否二次确认。</summary>
    public bool ConfirmBeforeDelete { get; set; } = true;

    /// <summary>打开（文件 → 关联程序，文件夹 → 资源管理器）。</summary>
    public RelayCommand OpenCommand { get; }

    /// <summary>在资源管理器里定位。</summary>
    public RelayCommand RevealCommand { get; }

    /// <summary>复制完整路径。</summary>
    public RelayCommand CopyPathCommand { get; }

    /// <summary>复制文件名。</summary>
    public RelayCommand CopyNameCommand { get; }

    /// <summary>复制大小文案。</summary>
    public RelayCommand CopySizeCommand { get; }

    /// <summary>计算 SHA-256 并复制到剪贴板。</summary>
    public AsyncRelayCommand ComputeHashCommand { get; }

    /// <summary>删除（按默认方式：回收站或永久）。</summary>
    public AsyncRelayCommand DeleteCommand { get; }

    /// <summary>永久删除（不可还原）。</summary>
    public AsyncRelayCommand DeletePermanentlyCommand { get; }

    /// <summary>看系统属性。</summary>
    public RelayCommand PropertiesCommand { get; }

    private enum RowCopyKind
    {
        Path,
        Name,
        Size,
    }

    private static IDiskRow? Resolve(object? parameter) => parameter as IDiskRow;

    private void OpenRow(object? parameter, bool reveal)
    {
        if (Resolve(parameter) is not { } row) return;

        var ok = reveal
            ? FileActions.RevealInExplorer(row.FullPath, out var error)
            : FileActions.Open(row.FullPath, out error);

        if (!ok) Status?.Invoke(error);
    }

    private void CopyRow(object? parameter, RowCopyKind kind)
    {
        if (Resolve(parameter) is not { } row) return;

        var text = kind switch
        {
            RowCopyKind.Name => row.Name,
            RowCopyKind.Size => row.SizeText,
            _ => row.FullPath,
        };

        var ok = FileActions.CopyText(text, out var error);
        Status?.Invoke(ok
            ? kind switch
            {
                RowCopyKind.Name => $"已复制名称：{text}",
                RowCopyKind.Size => $"已复制大小：{text}",
                _ => "已复制完整路径",
            }
            : error);
    }

    private async Task ComputeHashAsync(object? parameter)
    {
        if (Resolve(parameter) is not { } row) return;
        if (row.IsDirectory)
        {
            Status?.Invoke("文件夹不能算哈希，请对文件使用");
            return;
        }

        Status?.Invoke($"正在计算 SHA-256：{row.Name} …");
        var path = row.FullPath;
        var hash = await Task.Run(() => FileActions.ComputeSha256(path));

        if (hash is null)
        {
            Status?.Invoke("计算失败：文件可能被占用或没有读取权限");
            return;
        }

        var ok = FileActions.CopyText(hash, out _);
        Status?.Invoke(ok ? $"SHA-256 已复制到剪贴板：{hash}" : $"SHA-256：{hash}");
    }

    private async Task DeleteRowAsync(object? parameter, bool permanently)
    {
        if (Resolve(parameter) is not { } row) return;

        var usePermanent = permanently || DeletePermanentlyByDefault;
        var guard = FileRules.CheckDeletable(row.FullPath, row.IsDirectory);
        if (guard.Length > 0)
        {
            Status?.Invoke(guard);
            return;
        }

        if (ConfirmBeforeDelete)
        {
            var action = usePermanent ? "永久删除（不可还原）" : "删除到回收站";
            var message = $"{action}？{Environment.NewLine}{Environment.NewLine}"
                          + $"{row.FullPath}{Environment.NewLine}"
                          + $"大小：{row.SizeText}";
            var result = MessageBox.Show(message, usePermanent ? "永久删除确认" : "删除确认",
                MessageBoxButton.OKCancel,
                usePermanent ? MessageBoxImage.Warning : MessageBoxImage.Question);
            if (result != MessageBoxResult.OK) return;
        }

        Status?.Invoke($"正在删除：{row.Name} …");
        var path = row.FullPath;
        var isDirectory = row.IsDirectory;
        var outcome = await Task.Run(() =>
        {
            var ok = FileActions.Delete(path, isDirectory, usePermanent, out var error);
            return (Ok: ok, Error: error);
        });

        if (!outcome.Ok)
        {
            Status?.Invoke(outcome.Error.Length > 0 ? outcome.Error : "删除失败");
            return;
        }

        Status?.Invoke(usePermanent ? $"已永久删除：{row.Name}" : $"已删除到回收站：{row.Name}");
        Deleted?.Invoke(row);
    }

    private void ShowProperties(object? parameter)
    {
        if (Resolve(parameter) is not { } row) return;
        if (!FileActions.ShowProperties(row.FullPath, out var error)) Status?.Invoke(error);
    }
}
