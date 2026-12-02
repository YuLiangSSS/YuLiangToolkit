# 架构地图（重构后）

> 本文件只讲“东西放在哪、边界怎么划”。具体实现看源码 XML 注释，踩坑看 [pitfalls.md](pitfalls.md)。

## 1. 分层

| 层 | 位置 | 职责 | 禁止 |
| --- | --- | --- | --- |
| 核心库 | `src/YuLiangToolkit.Core/` | 工具契约、MVVM 基类、配置/存储、维护、OOXML、FFmpeg、粒子、TCP 房间、路径安全 | 不引用任何 `Tools.*` 或主程序类型 |
| 功能库 | `src/YuLiangToolkit.Tools.*/` | 每个工具一个程序集：`XxxTool.cs` 入口 + `Views/` + `ViewModels/` + 业务逻辑 | 不互相引用；只依赖 Core |
| 外壳 | 根目录 `App.xaml.cs`、`MainWindow.xaml.cs`、`ViewModels/`、`Views/`、`Models/` | 启动、导航、主题、标签页、设置页、工具宿主 | 不把具体工具的业务类型写进外壳（`MiniPlayerPanel` 这类历史例外应逐步接口化） |
| 自检 | `tests/YuLiangToolkit.FrameworkSelfCheck/` | 纯逻辑 + 真实链路断言，按分组运行 | 不碰仓库根 `Data/`、`Config/` |

## 2. 外壳的两个“大类型”怎么拆

### MainViewModel（partial）

| 文件 | 职责 |
| --- | --- |
| `MainViewModel.cs` | 字段 / 集合 / 命令声明 / 构造与目录树装配 / 主页设置与维护 / 粒子颜色等跨区状态 |
| `MainViewModel.Effects.cs` | 自动效果、点击效果、参数滑块 |
| `MainViewModel.Theme.cs` | 界面风格、深浅模式、配色、主题模糊度、右键菜单与云朵选项 |
| `MainViewModel.Background.cs` | 背景图选择 / 解码 / 历史记录 |
| `MainViewModel.Cursor.cs` | 应用内光标样式、自定义光标图片与历史 |
| `MainViewModel.Navigation.cs` | 主页 / 类别 / 工具 / 设置页导航、历史、标签页、面包屑、卡片刷新 |
| `MainViewModel.ToolHosting.cs` | 工具视图缓存、后台保活、关闭确认、配置导入后的刷新 |

拆分原则：**只移动代码，不改字段与调用关系**。跨区共享状态（`_shell`、`_catalogRoot`、`_activeTab`、`_toolViewCache` 等）仍留在主文件；partial 文件只放该职责的方法/属性。

### MainWindow（partial）

| 文件 | 职责 |
| --- | --- |
| `MainWindow.xaml.cs` | 字段、构造、任务栏同步、Win32 窗口过程、缩放/最大化区域 |
| `MainWindow.TitleBar.cs` | 自定义标题栏拖拽、双击最大化、迷你日历浮窗 |
| `MainWindow.Layout.cs` | 关闭到托盘、左右栏布局、快捷栏拖拽排序 |
| `MainWindow.Input.cs` | 标签页快捷键、鼠标手势、历史右键菜单、命中测试 |
| `MainWindow.Fullscreen.cs` | `IFullscreenHost`：进入/退出全屏、任务栏隐藏/恢复 |
| `MainWindow.Capture.cs` | 调试截图 `CaptureTo` |

### App（partial）

| 文件 | 职责 |
| --- | --- |
| `App.xaml.cs` | 字段、通知历史、退出入口与退出确认 |
| `App.Startup.cs` | `OnStartup` 完整启动流程、启动后任务、渲染 GPU 解析、上一进程等待 |
| `App.Debug.cs` | 截图页面滚动调试、第二实例处理、启动参数规范化 |
| `App.Tray.cs` | 托盘图标创建 |

### 工具内的大型 partial 类

这几类按“一个职责一个 partial 文件”拆过，主文件只保留字段、构造、跨区共享状态：

- `Live2DSession`：`Care` / `DebugDemos` / `ModelLifecycle` / `Rendering` / `Motion` / `Demos` / `Actions` / `Speech` / `AiChat` / `Interaction` / `SmokeDemos` / `PetWindow`。
- `Live2DViewModel`：`ModulePresets`（面部锁定/预设）/ `MusicPanel` / `BodyModules` / `ChatAndAiSettings` / `Persona` / `AiCommands` / `CareConfig` / `CareActions`（主文件保留模型信息与绑定字段，`ExpressionPresetItem` 为独立类型文件）。
- `BoardGameRoomViewModelBase`：`Room` / `Host` / `Lifecycle` / `Session` / `State` / `GameFlow` / `Ui`。
- `PdfReaderView`：`Fullscreen` / `Layout` / `Interaction` / `Chrome`。
- `GlobalShortcutEngine`：`Hooks` / `Window` / `Native`。

这些拆分同样只移动代码；新增功能放对应 partial 文件，不要重新堆回主文件。

## 3. 类型约定

- **工具入口**：`XxxTool : ITool`，只放元数据 + `CreateView()`；不要在这里写业务。
- **工具 ViewModel**：继承 `ToolViewModelBase`（`Storage` / `ConfigStore` / `Ui` / `Log` / `NotifyClosed` 已备好）。
- **配置**：继承 `ToolConfig` 的强类型类优先；零散开关用 `DynamicToolConfig`。带 setter 的计算属性必须 `[JsonIgnore]`。
- **页面位置**：`ShellLocation` 是导航历史的唯一值对象；外壳导航相关的纯类型（`NavItem` / `ShellPageKind` / `HistoryMenuEntry`）放在 `Models/ShellNavigation.cs`，不塞在 ViewModel 文件里。`ShellLocationKind` 与 `ShellPageKind` 目前一一对应（后者是 shell VM 的当前页状态，前者是历史记录类型）。
- **路径安全**：所有“外部输入 + 本地根目录”的相对路径必须走 `Core/Storage/SafePath`，不要自己写 `StartsWith`。
- **表达式引擎**：`Core/Expressions/` 的 `MathExpression`（double）与 `ExactMathExpression`（任意精度）共用词法扫描器 `ExpressionScanner`（跳空白 / 读标识符 / 整词匹配 / 省略乘号判断）；语法与求值语义各自实现，`StartsPrimary` 是两引擎有意不同的扩展点。
- **工具发现**：`ToolDiscovery` 扫描程序目录与 `plugins/`，实现 `ITool` + 公共无参构造函数即可；新增工具项目后主工程按 `src\YuLiangToolkit.Tools.*\YuLiangToolkit.Tools.*.csproj` 约定自动引用（见主 csproj）。

## 4. 新增一个工具的最小步骤

1. 复制 `src/YuLiangToolkit.Tools.Sample/` 并改名；
2. 改 `XxxTool` 的 `Id / Name / Description / EmojiIcon / CategoryPath / Tags / Order`；
3. ViewModel 继承 `ToolViewModelBase`，配置继承 `ToolConfig`；
4. 把项目加进 `YuLiangToolkit.sln`（主工程已按目录约定自动引用）；
5. 写 `tests/YuLiangToolkit.FrameworkSelfCheck/XxxChecks.cs` 并在 `Program.cs` 注册分组；
6. 跑 `.\scripts\check.ps1 -Groups <组名>`，界面改动再截图冒烟。

## 5. 重构纪律

- 先搬代码、后改逻辑；一次只做一种变化（移动 / 重命名 / 抽方法分开提交）。
- 安全边界（路径、注册表、进程启动、反序列化）优先复用 Core 的单一实现，不复制。
- 拆大类用 `partial` 时，共享字段留在主文件，partial 文件按“一个职责一个文件”命名。
- 任何行为改动都要有自检断言；纯结构改动至少保证全量 build + 相关自检组通过。
