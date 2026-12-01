using System.IO;
using Microsoft.VisualBasic.FileIO;
using YuLiangToolkit.Tools.AppDataCleaner.Models;

namespace YuLiangToolkit.Tools.AppDataCleaner.Services;

/// <summary>
/// 删除 AppData 内的文件 / 文件夹（默认送进回收站，可还原）。
/// 删除前做三重检查：必须在 AppData 根目录内、不能是根目录本身、不能是系统保护项。
/// </summary>
public static class AppDataDeleter
{
    /// <summary>
    /// 删除到回收站。成功返回 true；失败返回 false 并给出中文原因。
    /// </summary>
    public static bool DeleteToRecycleBin(string path, bool isDirectory, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "路径为空";
            return false;
        }

        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex)
        {
            error = "路径不合法：" + ex.Message;
            return false;
        }

        if (!AppDataRules.IsInsideAppData(full))
        {
            error = "拒绝删除：目标不在 AppData 目录内";
            return false;
        }

        var name = Path.GetFileName(full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        if (AppDataRules.IsProtectedName(name))
        {
            error = "拒绝删除：这是系统 / 平台保护目录";
            return false;
        }

        try
        {
            if (isDirectory)
            {
                FileSystem.DeleteDirectory(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin,
                    UICancelOption.DoNothing);
            }
            else
            {
                FileSystem.DeleteFile(full, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin,
                    UICancelOption.DoNothing);
            }
            return true;
        }
        catch (Exception ex)
        {
            error = "删除失败：" + ex.Message;
            return false;
        }
    }

    /// <summary>在资源管理器里打开某个文件 / 文件夹所在位置（只读操作）。</summary>
    public static bool OpenInExplorer(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = "/select,\"" + path + "\"",
                    UseShellExecute = true,
                });
                return true;
            }

            if (Directory.Exists(path))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = path,
                    UseShellExecute = true,
                });
                return true;
            }
        }
        catch
        {
            // 忽略
        }
        return false;
    }
}
