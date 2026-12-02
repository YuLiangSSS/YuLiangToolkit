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
    // ---------- 应用内光标（v0.91.0） ----------

    private ImageSource? _customCursorImageSource;

    /// <summary>应用内光标是否启用（绑给 InAppCursorOverlay.IsActive）。</summary>
    public bool UseInAppCursor
    {
        get => _shell.UseInAppCursor;
        set
        {
            if (_shell.UseInAppCursor == value) return;
            _shell.UseInAppCursor = value;
            OnPropertyChanged();
        }
    }

    /// <summary>自定义光标图片（null = 没有 / 文件丢了；此时回退到主题内置箭头）。</summary>
    public ImageSource? CustomCursorImageSource => _customCursorImageSource;

    public bool HasCustomCursorImage => _customCursorImageSource is not null;

    /// <summary>配置里是不是记着一份光标图（文件丢了也算 true，让「清除」仍然可点）。</summary>
    public bool HasCustomCursorImageSetting => !string.IsNullOrWhiteSpace(_shell.CustomCursorImage);

    /// <summary>光标样式下拉框的选项。</summary>
    public IReadOnlyList<CursorStyleDefinition> CursorStyleOptions => InAppCursorStyle.Definitions;

    /// <summary>当前选中的光标样式 Id（auto / default / liquid / ... / custom）。</summary>
    public string SelectedCursorStyleId
    {
        get => InAppCursorStyle.Normalize(_shell.CursorStyle);
        set
        {
            var normalized = InAppCursorStyle.Normalize(value);
            if (string.Equals(SelectedCursorStyleId, normalized, StringComparison.Ordinal)) return;
            _shell.CursorStyle = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(InAppCursorKind));
            OnPropertyChanged(nameof(CursorStyleDescription));
        }
    }

    /// <summary>当前光标样式的一句话说明（设置页下拉框下方）。</summary>
    public string CursorStyleDescription
        => InAppCursorStyle.Definitions.FirstOrDefault(d => d.Id == SelectedCursorStyleId)?.Description ?? "";

    /// <summary>光标深浅下拉框的选项（v0.98.0）。</summary>
    public IReadOnlyList<CursorToneDefinition> CursorToneOptions => InAppCursorStyle.ToneDefinitions;

    /// <summary>
    /// 当前选中的光标深浅 Id（<c>auto</c> / <c>light</c> / <c>dark</c>，v0.98.0）：
    /// 读写 <see cref="ShellConfig.CursorTone"/>；auto 跟外观模式，light / dark 强制指定。
    /// </summary>
    public string SelectedCursorToneId
    {
        get => InAppCursorStyle.NormalizeTone(_shell.CursorTone);
        set
        {
            var normalized = InAppCursorStyle.NormalizeTone(value);
            if (string.Equals(SelectedCursorToneId, normalized, StringComparison.Ordinal)) return;
            _shell.CursorTone = normalized;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CursorToneDescription));
            OnPropertyChanged(nameof(InAppCursorToneIsDark));
        }
    }

    /// <summary>当前光标深浅的一句话说明（设置页下拉框下方）。</summary>
    public string CursorToneDescription
        => InAppCursorStyle.ToneDefinitions.FirstOrDefault(d => d.Id == SelectedCursorToneId)?.Description ?? "";

    /// <summary>内置箭头是否用深色系（绑给 <c>InAppCursorOverlay.UseDarkTone</c>；跟着界面深浅或用户强制）。</summary>
    public bool InAppCursorToneIsDark
        => InAppCursorStyle.UseDarkTone(_shell.CursorTone, IsLightMode);

    /// <summary>实际画哪套光标：auto 跟主题；custom 没图片时回退主题样式。</summary>
    public InAppCursorKind InAppCursorKind
        => InAppCursorStyle.Resolve(_shell.CursorStyle, UiTheme, HasCustomCursorImage);

    /// <summary>设置页里自定义光标的状态文字。</summary>
    public string CursorImageInfoText
    {
        get
        {
            if (HasCustomCursorImage)
            {
                var size = ShellCursorImage.SizeText(_shell.CustomCursorImage);
                return string.IsNullOrEmpty(size)
                    ? _shell.CustomCursorImage!
                    : $"{_shell.CustomCursorImage}（{size}）";
            }

            return string.IsNullOrWhiteSpace(_shell.CustomCursorImage)
                ? "还没有上传自定义光标图。"
                : "光标图文件不见了（可能被手动删了），请重新选择。";
        }
    }

    public RelayCommand ChooseCursorImageCommand { get; }
    public RelayCommand ClearCursorImageCommand { get; }

    private void ChooseCursorImage()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Title = "选择自定义光标图片",
            Filter = "图片文件|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.tif;*.tiff|所有文件|*.*",
            CheckFileExists = true,
            Multiselect = false,
            InitialDirectory = ShellCursorImage.Resolve(_shell.CustomCursorImage) is { } current
                ? Path.GetDirectoryName(current)!
                : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };

        if (dialog.ShowDialog() != true) return;
        try
        {
            var fileName = ShellCursorImage.Save(dialog.FileName);
            _shell.CustomCursorImage = fileName;
            _shell.CursorStyle = InAppCursorStyle.Custom;
            _shell.UseInAppCursor = true;
            RememberCursorHistory(fileName);
            ReloadCustomCursorImage();
            OnPropertyChanged(nameof(SelectedCursorStyleId));
            OnPropertyChanged(nameof(CursorStyleDescription));
            OnPropertyChanged(nameof(UseInAppCursor));
            OnPropertyChanged(nameof(InAppCursorKind));
        }
        catch (Exception ex)
        {
            MessageBox.Show($"光标图片设置失败：{ex.Message}", "应用内光标",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void ClearCursorImage()
    {
        if (string.IsNullOrWhiteSpace(_shell.CustomCursorImage) && _customCursorImageSource is null) return;
        _shell.CustomCursorImage = null;
        _shell.CursorStyle = InAppCursorStyle.Auto;
        ReloadCustomCursorImage();
        OnPropertyChanged(nameof(SelectedCursorStyleId));
        OnPropertyChanged(nameof(CursorStyleDescription));
        OnPropertyChanged(nameof(InAppCursorKind));
    }

    private void ReloadCustomCursorImage()
    {
        var path = ShellCursorImage.Resolve(_shell.CustomCursorImage);
        _customCursorImageSource = path is null ? null : LoadImageBitmap(path, 512);
        OnPropertyChanged(nameof(CustomCursorImageSource));
        OnPropertyChanged(nameof(HasCustomCursorImage));
        OnPropertyChanged(nameof(HasCustomCursorImageSetting));
        OnPropertyChanged(nameof(CursorImageInfoText));
        OnPropertyChanged(nameof(InAppCursorKind));
        RebuildCursorHistory();
    }
}
