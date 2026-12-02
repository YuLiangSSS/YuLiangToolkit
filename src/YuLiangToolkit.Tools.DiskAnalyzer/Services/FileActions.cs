using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.VisualBasic.FileIO;
using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Services;

/// <summary>右键菜单 / 工具条用到的文件操作（全部只读，或带安全校验的写操作）。</summary>
public static class FileActions
{
    /// <summary>用默认程序打开（文件 → 关联程序，文件夹 → 资源管理器）。</summary>
    public static bool Open(string path, out string error)
    {
        error = "";
        try
        {
            if (Directory.Exists(path) || File.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return true;
            }
            error = "目标不存在：" + path;
        }
        catch (Exception ex)
        {
            error = "打开失败：" + ex.Message;
        }
        return false;
    }

    /// <summary>在资源管理器里定位（文件用 /select 选中，文件夹直接打开）。</summary>
    public static bool RevealInExplorer(string path, out string error)
    {
        error = "";
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + path + "\"",
                    UseShellExecute = true,
                });
                return true;
            }

            if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
                return true;
            }

            error = "目标不存在：" + path;
        }
        catch (Exception ex)
        {
            error = "打开位置失败：" + ex.Message;
        }
        return false;
    }

    /// <summary>复制文本到剪贴板（剪贴板可能被别的程序占用，重试几次）。</summary>
    public static bool CopyText(string text, out string error)
    {
        error = "";
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Clipboard.SetDataObject(text, true);
                return true;
            }
            catch (Exception ex)
            {
                error = "复制失败：" + ex.Message;
                Thread.Sleep(40);
            }
        }
        return false;
    }

    /// <summary>
    /// 删除（默认送回收站，可还原）。删除前过 <see cref="FileRules.CheckDeletable"/>：
    /// 盘符根 / 系统目录 / 用户关键目录 / 本程序目录一律拒绝。
    /// </summary>
    public static bool Delete(string path, bool isDirectory, bool permanently, out string error)
    {
        error = FileRules.CheckDeletable(path, isDirectory);
        if (error.Length > 0) return false;

        var option = permanently ? RecycleOption.DeletePermanently : RecycleOption.SendToRecycleBin;
        try
        {
            if (isDirectory)
            {
                FileSystem.DeleteDirectory(path, UIOption.OnlyErrorDialogs, option, UICancelOption.DoNothing);
            }
            else
            {
                FileSystem.DeleteFile(path, UIOption.OnlyErrorDialogs, option, UICancelOption.DoNothing);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "删除失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>弹出系统的文件属性对话框（只读查看）。</summary>
    public static bool ShowProperties(string path, out string error)
    {
        error = "";
        try
        {
            if (!File.Exists(path) && !Directory.Exists(path))
            {
                error = "目标不存在：" + path;
                return false;
            }

            var info = new ShellExecuteInfo
            {
                Size = Marshal.SizeOf<ShellExecuteInfo>(),
                Mask = SeeMaskInvokeIdList,
                Verb = "properties",
                File = path,
                Flags = SeeMaskFlagNoUi,
            };
            if (!ShellExecuteExW(ref info))
            {
                error = "无法打开属性对话框";
                return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "打开属性失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>算文件 SHA-256（后台线程调用；读不到返回 null）。</summary>
    public static string? ComputeSha256(string path) => DuplicateFinder.TryComputeFullHash(path);

    /// <summary>读一个文件 / 文件夹的大小（失败返回 -1）。</summary>
    public static long SizeOf(string path, bool isDirectory)
    {
        try
        {
            if (!isDirectory) return new FileInfo(path).Length;

            long total = 0;
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = FileAttributes.ReparsePoint,
            };
            foreach (var file in Directory.EnumerateFiles(path, "*", options))
            {
                try { total += new FileInfo(file).Length; }
                catch { /* 单个文件读不到就跳过 */ }
            }
            return total;
        }
        catch
        {
            return -1;
        }
    }

    private const int SeeMaskInvokeIdList = 0x0000000C;
    private const int SeeMaskFlagNoUi = 0x00000400;

    /// <summary><c>SHELLEXECUTEINFOW</c> 的最小托管形态（只为打开「属性」对话框）。</summary>
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShellExecuteInfo
    {
        public int Size;
        public int Mask;
        public IntPtr Window;
        public string? Verb;
        public string? File;
        public string? Parameters;
        public string? Directory;
        public int Show;
        public IntPtr Instance;
        public IntPtr IdList;
        public string? Class;
        public IntPtr ClassKey;
        public int Flags;
        public IntPtr Icon;
        public IntPtr Process;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "ShellExecuteExW")]
    private static extern bool ShellExecuteExW(ref ShellExecuteInfo info);
}
