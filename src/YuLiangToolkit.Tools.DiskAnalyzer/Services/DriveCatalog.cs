using YuLiangToolkit.Tools.DiskAnalyzer.Models;

namespace YuLiangToolkit.Tools.DiskAnalyzer.Services;

/// <summary>
/// 本机卷列表（只读）：给界面的盘符下拉用。读不到某个卷（没插卡 / 没权限）就跳过，不抛异常。
/// </summary>
public static class DriveCatalog
{
    /// <summary>枚举可用卷，按盘符排序；至少返回空列表（绝不抛）。</summary>
    public static IReadOnlyList<DriveEntry> List()
    {
        var result = new List<DriveEntry>();
        DriveInfo[] drives;
        try { drives = DriveInfo.GetDrives(); }
        catch { return result; }

        foreach (var drive in drives)
        {
            try
            {
                if (!drive.IsReady) continue;

                var typeName = drive.DriveType switch
                {
                    DriveType.Fixed => "本地磁盘",
                    DriveType.Removable => "可移动磁盘",
                    DriveType.Network => "网络驱动器",
                    DriveType.CDRom => "光驱",
                    DriveType.Ram => "内存盘",
                    _ => "其它",
                };

                // 光驱一般没扫描意义，但它可能是挂载的镜像；保留但标出来即可
                var label = "";
                try { label = drive.VolumeLabel ?? ""; } catch { /* 有些卷读不到卷标 */ }

                var format = "";
                try { format = drive.DriveFormat ?? ""; } catch { /* 同上 */ }

                result.Add(new DriveEntry(
                    drive.RootDirectory.FullName,
                    label,
                    format,
                    drive.TotalSize,
                    drive.TotalFreeSpace,
                    typeName));
            }
            catch
            {
                // 单个卷读不到就跳过
            }
        }

        result.Sort(static (a, b) => string.Compare(a.Root, b.Root, StringComparison.OrdinalIgnoreCase));
        return result;
    }
}
