# 验证纪律：自检只做「够用」的那部分

> 入口是根 [AGENTS.md](../../AGENTS.md)；本页只管「这轮改动该跑哪些自检」。踩坑细节看 [pitfalls.md](pitfalls.md)。
> 一句话：**用脚本按影响面选组，别每轮全量**；全量是四个明确触发点才配用的「重武器」。

## 总则：映射覆盖 ≠ 断言覆盖

`check.ps1` 只负责「选出该跑哪些组 + 跑 + 汇总」。跑绿只证明**被选中的组里现有断言全部通过**，
不证明「改动的文件被验证了」。以下三类必须额外人工冒烟，`--all` 也替代不了：

1. **没有自检组的项目**：`Tools.Sample`（框架模板）；
2. **有组但无断言的文件**：`App.xaml` / `App.xaml.cs` / `MainWindow.*` / `Converters/**`、
   `Core/Controls/**`、`Core/Services/FFmpeg*`、`ToolDiscovery`、`GomokuViewModel` 等；
3. **自检会 fail-open 跳过的用例**：如 `map-downloader` 假镜像端口被占时整段记 PASS（日志里写「跳过」）。
   绿之前先扫一眼日志里的「跳过」行（`check.ps1` 对网络类组会主动提示）。

## 为什么要这样

- 改文档、改文案、只动一个功能时，全量的**边际收益接近 0**，成本却是分钟级等待 + 几千行输出；
- 真正需要全量的是**跨层改动 / 交付前 / bug 复发区**——这些地方出错代价远高于自检成本；
- **编译是便宜的全局信号**：`build.ps1` 一次编译整个解决方案（含自检工程），跨项目契约被破坏会先在编译暴露。
  所以先 build、再按组跑，别拿自检替代编译；
- 把验证做成「有纪律地调用外部确定性工具」而不是「手艺人反复试错」：脚本负责选组 + 跑 + 汇总，
  AI 只负责看退出码和 FAIL 行。跑过就算数，不手工「再点一遍确认」。

## 四级验证（能低不高，默认 L2）

| 级别 | 什么时候 | 跑什么 | 说明 |
| --- | --- | --- | --- |
| **L0** | 只动 `*.md`、`docs/`、`LICENSE`、IDE 元文件、`scripts/**`（开发脚本） | 不 build、不自检 | 纯文档 / 纯元数据 |
| **L1** | 只动**观感或无断言**文件：工具 XAML、`Converters/**`、`Assets/**`、`MainWindow.*`、`App.xaml.cs`、构建/发布脚本、测试素材 | `build.ps1` + 截图冒烟（或对应 e2e 脚本） | 编译过 + 截图/人工确认；**不跑自检组** |
| **L2** | 单功能内部改动，或一个只被 1~2 组断言的文件（如 `MiniPlayerPanel` / `ShellConfig` / `ShellCategories`） | build + 对应 1~2 组 | **大多数改动都在这级** |
| **L3** | 一次动 3~7 组：多个功能模块 / 改自检断言 / 主题 / 共享壳层资源 | build + **映射组并集** | `check.ps1` 自动取并集 |
| **L4** | 一次动 ≥8 组（脚本自动升级）· 改 `Core/` 公共轮子 · 改自检接线（`Program.cs` / `SelfCheckScratch.cs` / 自检 csproj） · 改主工程 `YuLiangTookit.csproj` · 发布前 · 映射不到 / bug 复发且影响面不清 | build + `--all`（+ 必要的人工清单/截图） | **全量是例外，不是日常** |

> ⚠ 例外：`Views/Themes/**` 与 `App.xaml` **不能**按「XAML 改动」走 L1 —— `theme` 组就是为它们存在的，
> 且 `App.xaml` 全局样式无断言，改完必须截「主页 + 至少一个工具页 + 六套主题（含深 / 浅色）」。
> 同理，跑 `shell` 组 ≠ 验过 `MainWindow` / `Converters` / `MainViewModel`（shell 组不断言它们）→ 按 L1 加截图。

## 一条命令：`scripts\check.ps1`

默认模式**不做全量**：读 `git status`（含未跟踪文件）→ 每个改动文件映射到组 → build 一次 → 只跑这些组。

```powershell
.\scripts\check.ps1              # 日常唯一需要的命令：自动选组 + build + 定向自检
.\scripts\check.ps1 -DryRun      # 只看这次会跑什么，不动手（改前规划 / 解释给用户）
.\scripts\check.ps1 -List        # 看 70 个组 + 完整「路径 → 组」映射表
.\scripts\check.ps1 -SelfTest    # 单独校验映射/接线/工程/文档是否漂移（退出码 2 = 漂移）
.\scripts\check.ps1 -Files a.cs,b.md   # 假装这些文件改了（提交后复查 / 指定影响面）
.\scripts\check.ps1 -Groups theme      # 强制指定组（少数场景；优先让脚本自动选）
.\scripts\check.ps1 -SkipBuild         # 已经 build 过、想省一次编译
.\scripts\check.ps1 -All               # 全量（只允许下面「四个例外」）
.\scripts\check.ps1 -FullAt 10         # 调整「多少组自动升级全量」的阈值（默认 8）
```

行为约定：

- **每次运行都会先跑一遍 SelfTest**（毫秒级，纯静态解析）；映射/接线/文档漂移会直接退出码 2，不会“带病选组”；
- **选组**：多文件取并集；映射不到 → 自动升级 `--all`（打印原因）；选到 ≥8 组 → 直接 `--all`；
- **输出**：只回显 `FAIL` 行、PASS/FAIL 计数、以及网络类组的「跳过」提示；完整输出在
  `.artifacts/selfcheck-last.log`（UTF-8）。失败时用**文件读取工具**看日志，别用 PowerShell 读中文日志（会乱码）；
- **YLT_HOME 隔离**：脚本强制把自检数据根指到 `.artifacts/selfcheck-home-*`，**不会碰你真实的 Data/Config**；
- **退出码**：`0` = 本轮所选组全过；`1` = 编译或自检失败；`2` = 映射漂移 / 参数错误。

截图冒烟（L1 界面改动；无头、不抢焦点）：

```powershell
$env:YLT_SHOT_TOOL="<工具Id>"; $env:YLT_SHOT="shots/check.png"
Start-Process .\bin\Debug\net9.0-windows10.0.19041.0\YuLiangTookit.exe -Wait
Remove-Item Env:YLT_SHOT_TOOL, Env:YLT_SHOT
```

其余 `YLT_*` 调试开关在源码里 grep；截图放 `shots/`（不入库）。
工具 Id ≠ 自检组 id：`osu-mania` 对应 3 个工具（`osu-key-converter` 等）、`osu-mania-editor` 对应工具 `osu-mania-editor`、
`board-games`/`board-net`/`board-room` 对应 `gomoku`/`xiangqi`、`spug` 对应工具 `spug-captcha`。

## 自检的已知盲区（重要）

- **自检程序末尾是 `TerminateProcess` 强制带退出码终止，不是 `return`**：全量跑时多个分组会在各自的
  STA 线程上创建 WPF 位图 / 视觉对象，进程收尾阶段 WPF 合成线程会空转，`return` / `Environment.Exit`
  都会卡在 CLR/WPF 清理里 →「自检全 PASS 但进程十几分钟不退出」，`check.ps1` 永远等不到退出码。
  这是刻意写的（见 `Program.cs` 末尾注释），别改回 `return`；排错时设 `YLT_SELFCHECK_TRACE=1` 看卡在哪个分组。

- **`--all` ≠ 全覆盖**：见「总则」三类；全绿只说明现有断言都过了；
- **fail-open**：网络/端口类断言在环境不满足时会「跳过并记 PASS」，日志里写「跳过」。
  `check.ps1` 只对网络类组（`map-downloader` / `flash-downloader` / `chat-room` / `board-net` / `board-room` / `kps`）
  提示，其他组请自己扫日志；
- **内联固定成本**：`Program.cs` 里 `core` / `shell` / `batch-rename` 的大量内联断言，无论选了什么组，
  代码体都会执行（只有 `Check` 记录被跳过），所以「只跑一组」仍有固定耗时；`batch-rename` 的 E2E 尤其慢；
- **并发**：同一个工作区**不要并发跑 `check.ps1`**（共享 `bin/obj`，会互相锁/串扰）；团队多 agent 时串行。

## 路径 → 自检组映射（source of truth 是 `scripts/check.ps1`）

| 改动路径 | 自检组 | 级别 |
| --- | --- | --- |
| `docs/**`、任意 `*.md`、`Data/README.md`、`Config/README.md`、`LICENSE`、IDE 元文件、`scripts/**` | 无 | L0 |
| `build.ps1`、`publish.ps1`、`Directory.Build.*`、`*.sln`、`global.json`、`Assets/**`、`testdata/**` | 无 | L1 |
| `src/**/Views/*.xaml`（工具 XAML，仅样式/布局） | 无（build + 该工具截图） | L1 |
| `Converters/**`（无断言） | 无（build + 截图） | L1 |
| `Views/MiniPlayerPanel.*` | `shell` + `media-player` | L2 |
| `Models/ShellConfig.cs` | `shell` + `theme` | L2 |
| `Models/ShellCategories.cs` | `shell` + `board-games` | L2 |
| `Views/Themes/**`（含 `ThemeManager.cs`） | `theme`（XAML 也不能跳过） | L2 |
| `Views/**`（除上面）、`ViewModels/**`、`Models/**`（除上面）、`SingleInstance.cs` | `shell` | L2 |
| `App.xaml` | `theme` + `shell` + **必须截图（六套主题 / 深浅色 / 配色）** | L3 |
| `App.xaml.cs`、`MainWindow.*` | `shell` + 截图（无直接断言） | L2 |
| `src/YuLiangToolkit.Core/**` | **ALL**（跨层公共轮子） | L4 |
| `src/YuLiangToolkit.Tools.BatchRename/**` | `batch-rename` | L2 |
| `src/YuLiangToolkit.Tools.FlashDownloader/**` | `flash-downloader` | L2 |
| `src/YuLiangToolkit.Tools.ChatRoom/**` | `chat-room` | L2 |
| `src/YuLiangToolkit.Tools.MapDownloader/**` | `map-downloader` | L2 |
| `src/YuLiangToolkit.Tools.MediaPlayer/**` | `media-player` | L2 |
| `src/YuLiangToolkit.Tools.OsuMania/**` | `osu-mania`（含星数）+ `osu-mania-editor`（同一个工程里还有谱面编辑器） | L3 |
| `src/YuLiangToolkit.Tools.BoardGames/**` | `board-games` + `board-net` + `board-room` + `board-new-games` + `ai-games` + `go` + `ludo` + `checkers` + `checkers-net` | L3 |
| `src/YuLiangToolkit.Tools.Games/**`（AI） | `tetris` + `game-2048` + `ai-games` + `snake` | L3 |
| `src/YuLiangToolkit.Tools.PictureViewer/**` | `picture-viewer` | L2 |
| `src/YuLiangToolkit.Tools.PdfReader/**` | `pdf-reader` | L2 |
| `src/YuLiangToolkit.Tools.Kps/**` | `kps` | L2 |
| `src/YuLiangToolkit.Tools.SpugCaptcha/**` | `spug` | L2 |
| `src/YuLiangToolkit.Tools.Live2D/**` | `live2d` | L2 |
| `src/YuLiangToolkit.Tools.Browser/**` | `browser` | L2 |
| `src/YuLiangToolkit.Tools.TextEditor/**` | `text-editor` | L2 |
| `src/YuLiangToolkit.Tools.AudioTools/**` | `audio-tools` | L2 |
| `src/YuLiangToolkit.Tools.VideoToGif/**` | `video-to-gif` | L2 |
| `src/YuLiangToolkit.Tools.WordViewer/**` | `word-viewer` | L2 |
| `src/YuLiangToolkit.Tools.ExcelViewer/**` | `excel-viewer` | L2 |
| `src/YuLiangToolkit.Tools.PptViewer/**` | `ppt-viewer` | L2 |
| `src/YuLiangToolkit.Tools.ContextMenu/**` | `context-menu` | L2 |
| `src/YuLiangToolkit.Tools.Archive/**` | `archive` | L2 |
| `src/YuLiangToolkit.Tools.OpenWith/**` | `open-with` | L2 |
| `src/YuLiangToolkit.Tools.ScreenRecorder/**` | `screen-recorder` | L2 |
| `src/YuLiangToolkit.Tools.Screenshot/**` | `screenshot` | L2 |
| `src/YuLiangToolkit.Tools.ScreenPen/**` | `screen-pen` | L2 |
| `src/YuLiangToolkit.Tools.Compressor/**` | `compressor` | L2 |
| `src/YuLiangToolkit.Tools.MediaEditor/**` | `media-editor` | L2 |
| `src/YuLiangToolkit.Tools.SoftwareUpdater/**` | `software-updater` | L2 |
| `src/YuLiangToolkit.Tools.Calculator/**` | `calculator`（表达式引擎在 `Core/Expressions/`，改那边走 ALL） | L2 |
| `src/YuLiangToolkit.Tools.RandomNumber/**` | `random-number`（精确数轮子在 `Core/Numbers/`，改那边走 ALL） | L2 |
| `src/YuLiangToolkit.Tools.NumberConverter/**` | `number-converter`（数值解析复用 `Core/Numbers/ExactDecimal`，改那边走 ALL） | L2 |
| `src/YuLiangToolkit.Tools.FunctionPlot/**` | `function-plot` | L2 |
| `src/YuLiangToolkit.Tools.Mail/**` | `mail` | L2 |
| `src/YuLiangToolkit.Tools.MailSender/**` | `mail-sender` | L2 |
| `src/YuLiangToolkit.Tools.Launcher/**` | `launcher` | L2 |
| `src/YuLiangToolkit.Tools.TaskManager/**` | `task-manager` | L2 |
| `src/YuLiangToolkit.Tools.StartupManager/**` | `startup-manager`（复用任务管理器的 StartupManager 底层） | L2 |
| `src/YuLiangToolkit.Tools.AppManager/**` | `app-manager` | L2 |
| `src/YuLiangToolkit.Tools.AppDataCleaner/**` | `appdata-cleaner`（扫描 / 规则 / AI 分析 / 回收站删除） | L2 |
| `src/YuLiangToolkit.Tools.DiskAnalyzer/**` | `disk-analyzer`（扫描引擎 / 重复文件 / 文件操作 / CSV 导出） | L2 |
| `src/YuLiangToolkit.Tools.Games/Game2048/**` | `game-2048`（「游戏」类别：2048） | L2 |
| `src/YuLiangToolkit.Tools.Games/Tetris/**` | `tetris` + `ai-games`（「游戏」类别：俄罗斯方块） | L3 |
| `src/YuLiangToolkit.Tools.Games/Snake/**` | `snake`（「游戏」类别：贪吃蛇） | L2 |
| `src/YuLiangToolkit.Tools.Games/**`（共享文件） | `tetris` + `snake` + `game-2048` + `ai-games` | L3 |
| `src/YuLiangToolkit.Tools.Vsrg/**` | `vsrg`（「游戏」类别：VSRG 音游 —— osu!mania 解析 / .osz 导入 / 判定引擎） | L2 |
| `src/YuLiangToolkit.Tools.MemeBoard/**` | `meme-board` | L2 |
| `src/YuLiangToolkit.Tools.WorldClock/**` | `world-clock`（时区换算在工具工程里，不改 Core） | L2 |
| `src/YuLiangToolkit.Tools.Stopwatch/**` | `stopwatch`（计时状态机 / 格式化 / 配置） | L2 |
| `src/YuLiangToolkit.Core/Input/**` | `hotkeys`（快捷键引擎 / 注册表 / provider 适配器） | L3 |
| `src/YuLiangToolkit.Core/Notifications/**` | `hotkeys`（通知中心 / 通道 / 设置块） | L3 |
| `src/YuLiangToolkit.Core/Controls/HotkeyBox.cs` | `hotkeys`（改键控件） | L3 |
| `src/YuLiangToolkit.Core/Media/SoundPlayer.cs` | `stopwatch`（提示音播放） | L3 |
| `src/YuLiangToolkit.Tools.Calendar/**` | `calendar`（月视图格子 / 跳月 / 键盘） | L2 |
| `src/YuLiangToolkit.Tools.NotificationLog/**` | `notification-log`（历史存储 / 筛选 / 配置） | L2 |
| `src/YuLiangToolkit.Core/Shell/ClockBarSource.cs` | `calendar`（标题栏时区来源与格式化） | L3 |
| `src/YuLiangToolkit.Tools.Countdown/**` | `countdown`（倒计时状态机 / 解析 / 格式化） | L2 |
| `src/YuLiangToolkit.Tools.Alarm/**` | `alarm`（重复天 / 下次响铃 / 贪睡） | L2 |
| `src/YuLiangToolkit.Tools.TextConverter/**` | `text-converter`（各类转换 / 快捷键模型） | L2 |
| `src/YuLiangToolkit.Tools.Diary/**` | `diary`（每篇一个 JSON / 富文本⇄HTML / 搜索与排序 / 配置） | L2 |
| `src/YuLiangToolkit.Tools.Weather/**` | `weather`（Open-Meteo 拉取 / 地理编码 / 缓存兜底 / 展示模型） | L2 |
|  | （各类转换 / 快捷键模型） | L2 |
| `src/YuLiangToolkit.Tools.ScreenSticker/**` | `screen-sticker` | L2 |
| `tests/.../SoftwareUpdaterChecks.cs` | `software-updater`（winget 表格解析 / 包 Id 白名单 / 命令拼装 / 批量勾选规则） | L3 |
| `tests/.../CalculatorChecks.cs` | `calculator`（表达式解析与求值 / 优先级 / 省略乘号 / 阶乘 / 角度制 / 格式化 / 输入构造 / 历史） | L3 |
| `tests/.../KinCalculatorChecks.cs` | `calculator`（辈分计算：关系链规范化 / 南北称谓 / 长幼 / 反向称谓 / 兜底 / 配置；由 `CalculatorChecks.Run` 调用） | L3 |
| `tests/.../RandomNumberChecks.cs` | `random-number`（步长网格 / 上限对齐 / 无偏抽样 / 去重排序 / 精确数轮子 / 配置） | L3 |
| `tests/.../NumberConverterChecks.cs` | `number-converter`（中文大小写 / 人民币金额 / 英文念法·序数·年份·支票 / 罗马·进制·千分位·科学计数 / 反向解析 / 配置） | L3 |
| `tests/.../FunctionPlotChecks.cs` | `function-plot`（视口换算 / 以光标缩放 / 平移 / 好看刻度 / 自动 Y 范围 / 采样集成 / 配置） | L3 |
| `tests/.../MailChecks.cs` | `mail`（服务商预设 / 地址打码 / HTML→纯文本 / 附件名清洗 / DPAPI 授权码 / 配置往返） | L3 |
| `tests/.../MailSenderChecks.cs` | `mail-sender`（富文本⇄HTML / 地址拆分与上限 / 附件 base64 体积与危险后缀 / 请求组装与请求头（UA）/ 错误翻译 / DPAPI Key / 配置往返 / 投递状态解析） | L3 |
| `tests/.../LauncherChecks.cs` | `launcher`（导入校验 / 默认显示名 / 路径去重 / 图标缓存路径 / 失效判定 / 清空无效项 / 联动启动 / 配置往返） | L3 |
| `tests/.../MemeBoardChecks.cs` | `meme-board`（会话名匹配 / 目标窗口解析 / 延迟随机与夹取 / 图片扩展名 / 配置往返） | L3 |
| `tests/.../TaskManagerChecks.cs` | `task-manager`（数字格式化 / 结束任务三级方案 / 保护名单 / 进程行 / 真实只读采样） | L3 |
| `tests/.../StartupManagerChecks.cs` | `startup-manager`（工具元数据 / 启动项显示 / 只读扫描） | L3 |
| `tests/.../AppManagerChecks.cs` | `app-manager`（注册表过滤与去重 / 安装日期 / 大小与盘符 / 卸载命令行拆分 / 排序 / 配置；真实扫描只读，不启动任何卸载程序） | L3 |
| `tests/.../AppDataCleanerChecks.cs` | `appdata-cleaner`（规则分类 / 应用名匹配 / AI 提示词与 JSON 解析 / 分析记录保留 / 配置往返） | L3 |
| `tests/.../DiskAnalyzerChecks.cs` | `disk-analyzer`（临时目录真实扫描聚合 / 类型统计 / 临时与最旧文件 / 重复文件三级漏斗 / 饼图与树图纯布局 / CSV 导出与 BOM / 删除保护） | L3 |
| `tests/.../AiCoreChecks.cs` | `ai-core`（全局 AI 配置 / 工具开关 / OpenAI 兼容请求体与响应解析 / DPAPI / 联网搜索解析 / Provider 扩展点） | L3 |
| `tests/.../TetrisChecks.cs` | `tetris`（7 种方块 × 4 朝向 / SRS 墙踢 / 碰撞边界 / 7-bag / 消行计分升级 / 暂存 / 幽灵 / 配置） | L3 |
| `tests/.../Game2048Checks.cs` | `game-2048`（四方向移动 / 单步与连锁合并 / 计分 / 六种道具 / 回退 / 配置） | L3 |
| `tests/.../VsrgChecks.cs` | `vsrg`（.osu 只读解析 / .osz 导入与路径穿越 / Mapset 扫描 / 判定档与准确率 / 面条头尾判定 / 键位 / 配置） | L3 |
| `tests/.../BoardGamesNewGameChecks.cs` | `board-new-games`（斗地主牌型 / 比大小 / 发牌 / 叫牌 / 结算 / 快照；军棋布阵 / 走法 / 裁判 / 暗棋 / 胜负） | L3 |
| `tests/.../AiAndFourJunqiChecks.cs` | `ai-games`（五子棋 / 象棋 / 斗地主 / 军棋 / 俄罗斯方块 AI + 四档难度 + 四国军棋规则） | L3 |
| `tests/.../GoChecks.cs` | `go`（落子 / 提子 / 禁自杀 / 打劫 / 停一手 / 数子 / 悔棋认输 / 快照 / AI） | L3 |
| `tests/.../SnakeChecks.cs` | `snake`（引擎 / 两种玩法 / 边缘 / 碰撞 / 重生 / 评分权重 / 九档 AI） | L3 |
| `tests/.../LudoChecks.cs` | `ludo`（棋盘 / 起飞 / 精确到终点 / 踩子 / 飞行线踢子 / 回合 / 胜负） | L3 |
| `tests/.../CheckersChecks.cs` | `checkers`（几何 / 座位规则 / 跳 / 胜负 / 让棋 / AI） | L3 |
| `tests/.../CheckersNetChecks.cs` | `checkers-net`（127.0.0.1 回环：选座 / 走棋 / 广播 / 退座） | L3 |
| `tests/.../WorldClockChecks.cs` | `world-clock`（时区解析 / 夏令时 / 时间日期格式 / 跨日与时差文案 / 时段 / 城市库搜索 / 重排下标 / 配置往返） | L3 |
| `tests/.../HotkeyChecks.cs` | `hotkeys`（按键集合解析与往返 / 合并 / 合法性 / 通道选择 / 分组树 / 冲突 / 启停 / 拆分合并 / 通知设置与兜底） | L3 |
| `tests/.../StopwatchChecks.cs` | `stopwatch`（计时状态机 / 时长格式边界 / 快捷键定义与启停 / 声音选项 / 配置往返） | L3 |
| `tests/.../CalendarChecks.cs` | `calendar`（42 格排布 / 闰年 / 跨年 / 跳月 / 键盘移动 / 星期名 / 配置） | L3 |
| `tests/.../NotificationLogChecks.cs` | `notification-log`（入库 / 删除 / 清空 / 上限裁剪 / 来源归纳 / 时间显示 / 持久化往返） | L3 |
| `tests/.../CountdownChecks.cs` | `countdown`（状态机 / 时长解析 / 格式化 / 快捷键 / 配置） | L3 |
| `tests/.../AlarmChecks.cs` | `alarm`（重复天 / 下次响铃时刻 / 贪睡 / 条目规范化 / 配置） | L3 |
| `tests/.../TextConverterChecks.cs` | `text-converter`（每种转换效果 / 可逆性 / 编码往返 / 快捷键模型 / 配置） | L3 |
| `tests/.../DiaryChecks.cs` | `diary`（每篇 JSON 往返 / 字数与摘要 / 富文本⇄HTML / 搜索排序 / 配置） | L3 |
| `tests/.../WeatherChecks.cs` | `weather`（WMO 代码表 / 风向方位 / 单位换算 / 接口 URL / 假 handler 请求层 / 逐小时切片 / 展示模型 / 缓存与配置往返） | L3 |
|  | （每种转换效果 / 可逆性 / 编码往返 / 快捷键模型 / 配置） | L3 |
| `tests/.../ScreenStickerChecks.cs` | `screen-sticker`（贴纸几何 / 层级顺序 / 最近使用 / 配置默认值） | L3 |
| `tests/.../ScreenRecorderChecks.cs` | `screen-recorder`（区域换算 / FFmpeg 参数 / 文件名 / 配置默认值） | L3 |
| `tests/.../ScreenshotChecks.cs` | `screenshot`（选区换算 / 输出文件名 / 标注命中 / 渲染器 / 快捷键与配置） | L3 |
| `tests/.../MediaEditorChecks.cs` | `media-editor`（ffprobe 解析 / 片段数学 / 裁剪拼接滤镜 / GIF 参数） | L3 |
| `src/YuLiangToolkit.Tools.Sample/**` | **无专属组** → build + 人工冒烟 | L1 |
| `tests/.../XxxChecks.cs` | 该模块对应的组（`ScrollChainingChecks.cs` → `core`；`PdfTextChecks.cs` → `pdf-reader`…） | L3 |
| `tests/.../GpuRenderChecks.cs` | `shell`（渲染 GPU / Windows 图形首选项字符串 / 配置兼容 / 显卡文案 / 重启参数） | L3 |
| `tests/.../Live2DChecks.cs` | `live2d` | L3 |
| `tests/.../BrowserChecks.cs` | `browser` | L3 |
| `tests/.../TextEditorChecks.cs` | `text-editor` | L3 |
| `tests/.../AudioToolsChecks.cs` | `audio-tools`（分段合成纯逻辑） | L3 |
| `tests/.../VideoToGifChecks.cs` | `video-to-gif`（时间解析 / 参数归一化 / 调色板参数） | L3 |
| `tests/.../WordViewerChecks.cs` | `word-viewer`（docx 解析纯逻辑） | L3 |
| `tests/.../ExcelViewerChecks.cs` | `excel-viewer`（xlsx 解析纯逻辑） | L3 |
| `tests/.../PptViewerChecks.cs` | `ppt-viewer`（pptx 解析 / 查找 / 缩放纯逻辑） | L3 |
| `tests/.../PptAssociationChecks.cs` | `ppt-viewer`（文件关联纯逻辑；只读，不写注册表） | L3 |
| `tests/.../MaintenanceChecks.cs` | `maintenance`（缓存清理 / 重建配置） | L3 |
| `tests/.../ContextMenuChecks.cs` | `context-menu`（内存假注册表断言） | L3 |
| `tests/.../ArchiveChecks.cs` | `archive`（格式识别 / 解压 / 创建 / 密码 / 路径穿越） | L3 |
| `tests/.../OpenWithChecks.cs` | `open-with`（模式 / 命令行解析 / 扩展名分流；只读，不写注册表） | L3 |
| `tests/.../Program.cs`、`SelfCheckScratch.cs`、自检 csproj | **ALL**（接线/公共脚手架） | L4 |
| `YuLiangTookit.csproj`（⚠ 少一个 `l`） | **ALL** + 人工清单（引用数 / `DefaultItemExcludes` / 无 `CopyToOutputDirectory` / 启动截图） | L4 |
| 其他任何路径（含新工具目录、新顶层目录） | **ALL**（映射不到） | L4 |

注意反直觉点：

1. **BoardGames 一个项目对应 3 个组**（规则 / TCP 协议 / 房间 VM 同工程）；脚本刻意保持整工程 3 组（安全优先）。
   改纯 XAML 会命中 L1 的 `src/**/Views/*.xaml` 规则只 build+截图；改代码则 3 组都跑；
2. **Sample 没有自检组**——改它只 build + 人工冒烟（示例页截图）；音频工具已有 `audio-tools` 组（分段合成纯逻辑），但真实 FFmpeg 合成仍要人工冒烟，
   不要把「没跑自检」误当成「不用验」；
3. **组 id ≠ 项目名 ≠ 工具 Id**：`SpugCaptcha` → 组 `spug`；`OsuMania` → 组 `osu-mania` / `osu-mania-editor`；`BoardGames` → 三个 `board-*` 组；
   `ContextMenu` → 组 `context-menu`，工具 Id 是 `context-menu-manager`。

## 验证预算（硬性，防「验证通胀」）

1. **每轮 1 次 build + 1 轮所选组**；同一组不重复跑（跑过 = 有结论）。
2. **全量每轮最多 1 次**，且只允许下面的四个例外；「顺手全量保险一下」不算例外。
3. 偶发时序/网络失败（`board-room`、`board-net`、`chat-room`、`flash-downloader`、`map-downloader`、`kps`）
   允许**原样重跑一次**；第二次还挂就是真失败，别继续重试，去修。**日志里的「跳过」行 ≠ 通过行**。
4. 自检失败**只修相关组 + 重跑该组**；除非失败根因指向公共轮子，才升级 L4。
5. 交付证据 = 命令 + 退出码 + PASS/FAIL 计数（失败附 `.artifacts/selfcheck-last.log`；无组/视觉改动附截图）。
6. 纯文档 / 纯样式改动**不跑自检**；别拿自检当编译保险——编译就是 `build.ps1`。
7. 脚本不实现「同轮去重 / 自动重试」的状态缓存，这些靠人/AI 按本表执行；同一工作区串行跑。

## 全量的四个例外（写死，别扩展）

1. **发布前**。发布证据链：`build.ps1` → `check.ps1 -All` → `publish.ps1` → 发布目录启动截图 + 检查 Data/Config 在 exe 旁；
2. **改 `src/YuLiangToolkit.Core/` 公共轮子**（跨层改动，影响所有工具）；
3. **改自检接线 / 主工程清单**（`Program.cs`、`SelfCheckScratch.cs`、自检 csproj、`YuLiangTookit.csproj`），
   或**选到 ≥8 个组**（脚本自动升级；一次动多个功能由脚本判断，不靠人拍脑袋）；
4. **影响面判断不了**（新目录、映射不到、bug 复发区且无法界定波及面）。

`check.ps1` 已把这几类自动升级并打印原因；**不要自己额外加码**，也不要因为「怕」而绕过脚本手动全量。

## 防漂移（新增工具 / 自检组 / 接线时）

`check.ps1` 每次运行（含 `-DryRun`）都会自动跑 SelfTest，检查：

- `Program.cs` 的组 id 是否重复；所有 `RunGroupModule` / `RunGroup` / `EnterGroup` 接线 id 是否都在组清单里；
- 每个组是否至少被接线一次；每个 `*Checks.cs` 是否既在映射表里、又真的被 `Program.cs` 调用（防「写了断言永远不跑」）；
- 跨组共享文件映射是否符合期望（`MiniPlayerPanel`→`shell`+`media-player`、`ShellConfig`→`shell`+`theme`、
  `ShellCategories`→`shell`+`board-games`、`App.xaml`→`theme`+`shell` 等）；
- 每个 `Tools.*` 工程是否同时被主 csproj、`YuLiangToolkit.sln`、自检 csproj（Sample 白名单）引用；
- 无组项目是否仍显式标为 build-only；`docs/dev/verification.md` 是否提到全部 70 个组 id。

新增功能 / 组的步骤：

1. 建 `src\YuLiangToolkit.Tools.X\` 工程 + `ITool` 实现（可复制 `Tools.Sample`）；
2. 在自检 `Program.cs` 的 `selfCheckGroups` 加组、并写 `RunGroupModule`/`EnterGroup` 接线（新 `*Checks.cs` 必须被调用）；
3. 在 `scripts/check.ps1` 映射表加一条 `New-Rule`（没有专属组就显式映射 L1 build-only，别让它落到 ALL）；
4. 同步主 csproj 的 `ProjectReference`、`YuLiangToolkit.sln`、自检 csproj 引用（有组才加自检引用）；
5. 跑 `.\scripts\check.ps1 -SelfTest`（应退出 0）；
6. 更新 `docs/tools/<工具>.md`、README 工具表、本页映射表；截图冒烟用**工具 Id**（不是组 id）。

## 反例（这些行为在浪费 token / 时间）

- 每轮 `--all`，或「改前先全量跑一遍垫底」；
- build 已过、自检已过还手点界面「再确认一次」；
- 同一组跑三遍等它自己通过；
- 为了保险把纯文档改动也跑全量；
- 不看 `.artifacts/selfcheck-last.log` 就整组重跑；
- 把「自检全绿」当成发布依据——发布前还要 `publish.ps1` + 发布目录启动 + 截图冒烟；
- 只看 PASS/FAIL 计数，不看「跳过」行（fail-open 会让绿变得比实际乐观）。