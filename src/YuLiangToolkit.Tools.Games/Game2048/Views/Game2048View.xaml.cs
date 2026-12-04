using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using YuLiangToolkit.Tools.Games.Game2048.ViewModels;

namespace YuLiangToolkit.Tools.Games.Game2048.Views;

/// <summary>
/// 2048 页面的代码后置：只做界面层的事（业务在 <see cref="Game2048ViewModel"/> 和引擎里）：
/// 整页收键盘、把棋盘点击转给 VM、页面加载后抢焦点。
/// </summary>
public partial class Game2048View : UserControl
{
    private Game2048ViewModel? _viewModel;

    /// <summary>创建页面。</summary>
    public Game2048View()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        Loaded += OnLoaded;
        BoardArea.CellClicked += OnBoardCellClicked;
    }

    private Game2048ViewModel? ViewModel => _viewModel ?? DataContext as Game2048ViewModel;

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => _viewModel = e.NewValue as Game2048ViewModel;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _viewModel = DataContext as Game2048ViewModel;
        Focusable = true;
        Keyboard.Focus(this);
    }

    private void OnBoardCellClicked(int index)
    {
        ViewModel?.CellClicked(index);
        Keyboard.Focus(this);
    }

    /// <summary>
    /// 键盘：方向键 / WASD 移动，1–6 选道具，Ctrl+Z 回退，N / R 新局，Esc 取消道具。
    /// <para>在 Preview 阶段拦截，避免方向键被外层 ScrollViewer 拿去滚动。</para>
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is not { } vm) return;

        if (e.Key == Key.Z && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            vm.UndoItemCommand.Execute(null);
            e.Handled = true;
            return;
        }

        switch (e.Key)
        {
            case Key.Left:
            case Key.A:
                vm.Move(Game2048Direction.Left);
                break;
            case Key.Up:
            case Key.W:
                vm.Move(Game2048Direction.Up);
                break;
            case Key.Right:
            case Key.D:
                vm.Move(Game2048Direction.Right);
                break;
            case Key.Down:
            case Key.S:
                vm.Move(Game2048Direction.Down);
                break;
            case Key.D1:
            case Key.NumPad1:
                vm.SelectItemByIndex(0);
                break;
            case Key.D2:
            case Key.NumPad2:
                vm.SelectItemByIndex(1);
                break;
            case Key.D3:
            case Key.NumPad3:
                vm.SelectItemByIndex(2);
                break;
            case Key.D4:
            case Key.NumPad4:
                vm.SelectItemByIndex(3);
                break;
            case Key.D5:
            case Key.NumPad5:
                vm.SelectItemByIndex(4);
                break;
            case Key.D6:
            case Key.NumPad6:
                vm.SelectItemByIndex(5);
                break;
            case Key.Escape:
                vm.CancelItem();
                break;
            case Key.N:
            case Key.R:
                vm.NewGame();
                break;
            default:
                return;
        }

        e.Handled = true;
    }
}
