#requires -Version 5.1
<#
YuLiangToolkit verification trigger. See docs/dev/verification.md.

Default mode is intentionally narrow: look at the working tree, map every changed
path to the self-check group(s) it can affect, build once, then run only those
groups. Full `--all` is reserved for cross-layer / global changes and releases.

  .\scripts\check.ps1                  auto: git status -> affected groups -> build -> run
  .\scripts\check.ps1 -DryRun          print the selection and the command, run nothing
  .\scripts\check.ps1 -List            print self-check groups and the path -> group map
  .\scripts\check.ps1 -SelfTest        validate the mapping / wiring / docs (also runs on every call)
  .\scripts\check.ps1 -All             full self-check (release / cross-layer only)
  .\scripts\check.ps1 -Files a.cs,b.md pretend these paths changed (planning / after commit)
  .\scripts\check.ps1 -Groups core,theme   force groups (rare override)
  .\scripts\check.ps1 -SkipBuild       do not call build.ps1 (dotnet run will build)
  .\scripts\check.ps1 -FullAt 8        group-count threshold that escalates to --all

Exit codes: 0 = selected groups pass; 1 = build or self-check failed; 2 = mapping drift / bad args.
Output is ASCII-only on purpose: only FAIL lines and skip notices are echoed; the full
UTF-8 log is at .artifacts/selfcheck-last.log (read it with the file reader, not PowerShell).

Keep this file ASCII-only so Windows PowerShell 5.1 parses it correctly.
#>
[CmdletBinding()]
param(
    [string[]]$Files = @(),
    [string[]]$Groups = @(),
    [switch]$All,
    [switch]$List,
    [switch]$SelfTest,
    [switch]$DryRun,
    [switch]$SkipBuild,
    [int]$FullAt = 8
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$programPath = Join-Path $repoRoot 'tests\YuLiangToolkit.FrameworkSelfCheck\Program.cs'
$checkProject = Join-Path $repoRoot 'tests\YuLiangToolkit.FrameworkSelfCheck\YuLiangToolkit.FrameworkSelfCheck.csproj'
$checkSourceDir = Join-Path $repoRoot 'tests\YuLiangToolkit.FrameworkSelfCheck'
$srcDir = Join-Path $repoRoot 'src'
$mainProject = Join-Path $repoRoot 'YuLiangTookit.csproj'
$solutionFile = Join-Path $repoRoot 'YuLiangToolkit.sln'
$verificationDoc = Join-Path $repoRoot 'docs\dev\verification.md'
$logDir = Join-Path $repoRoot '.artifacts'
$logPath = Join-Path $logDir 'selfcheck-last.log'

$env:DOTNET_CLI_HOME = Join-Path $repoRoot '.dotnet-cli-home'
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'

# Chinese markers kept as .NET regex unicode escapes so this file stays ASCII.
$skipMarkerPattern = '\u8df3\u8fc7'   # "skip" / "skipped"

# ---------------------------------------------------------------------------
# Path -> self-check group mapping. First match wins, so specific rules go first.
#   L0 = docs/meta      : no build, no self-check
#   L1 = build only     : visual / no-assertion files, no self-check group
#   L2 = 1~2 groups     : single tool, or a file shared by two groups
#   L3 = 3~7 groups     : several modules / shared shell resources
#   L4 = full --all     : cross-layer, wiring, unknown impact, release
# ALL means "run the full suite"; it is never expanded silently for L2/L3 paths.
# NOTE: mapping coverage is not assertion coverage (see docs/dev/verification.md).
# ---------------------------------------------------------------------------
function New-Rule {
    param(
        [string]$Pattern,
        [string[]]$Groups,
        [string]$Tier,
        [string]$Note,
        [switch]$Fallback
    )
    return [pscustomobject]@{
        Pattern = $Pattern
        Groups = $Groups
        Tier = $Tier
        Note = $Note
        Fallback = [bool]$Fallback
    }
}

$mapping = @(
    # ---------- L0: docs / pure meta ----------
    (New-Rule 'docs/*'                      @() 'L0' 'docs')
    (New-Rule '*.md'                        @() 'L0' 'markdown only')
    (New-Rule 'Data/*'                      @() 'L0' 'repo Data README only')
    (New-Rule 'Config/*'                    @() 'L0' 'repo Config README only')
    (New-Rule 'LICENSE'                     @() 'L0' 'license text')
    (New-Rule 'scripts/*'                   @() 'L0' 'dev tooling: check.ps1 runs its own SelfTest')
    (New-Rule '.gitignore'                  @() 'L0' 'repo meta')
    (New-Rule '.gitattributes'              @() 'L0' 'repo meta')
    (New-Rule '.idea/*'                     @() 'L0' 'IDE meta')
    (New-Rule 'Folder.DotSettings.user'     @() 'L0' 'IDE meta')

    # ---------- L1: build only (no behavioral self-check group) ----------
    (New-Rule 'build.ps1'                   @() 'L1' 'build script: run build.ps1 to verify')
    (New-Rule 'publish.ps1'                 @() 'L1' 'publish script: also run publish before release')
    (New-Rule 'Directory.Build.*'           @() 'L1' 'global build props')
    (New-Rule '*.sln'                       @() 'L1' 'solution file')
    (New-Rule 'global.json'                 @() 'L1' 'SDK pin')
    (New-Rule 'AssemblyInfo.cs'             @() 'L1' 'assembly meta')
    (New-Rule 'Assets/*'                    @() 'L1' 'icons: build + tray/window screenshot')
    (New-Rule 'testdata/*'                  @() 'L1' 'test fixtures: build only')

    # ---------- tests: wiring changes run everything ----------
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Program.cs'          @('ALL') 'L4' 'self-check wiring')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/SelfCheckScratch.cs' @('ALL') 'L4' 'shared self-check scratch helper')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/*.csproj'            @('ALL') 'L4' 'self-check project')

    # ---------- tests: one module -> its group(s) ----------
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ThemeChecks.cs'           @('theme') 'L3' 'theme assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/HomeTagWallChecks.cs'     @('shell') 'L3' 'shell assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/NavigationChecks.cs'      @('shell') 'L3' 'shell assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ParticleChecks.cs'        @('shell') 'L3' 'shell assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ShellEffectsChecks.cs'    @('shell') 'L3' 'shell assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/GpuRenderChecks.cs'       @('shell') 'L3' 'render GPU assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ContextMenuAppearanceChecks.cs' @('shell') 'L3' 'context-menu appearance assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/StartupChecks.cs'         @('shell') 'L3' 'start-with-windows assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/BoardGamesChecks.cs'      @('board-games','board-net','board-room') 'L3' 'board rules + net + room')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ScrollChainingChecks.cs'  @('core') 'L3' 'core scroll chain')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ChatRoomChecks.cs'        @('chat-room') 'L3' 'chat-room assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CallFakes.cs'             @('chat-room') 'L3' 'chat-room call fakes')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ContextMenuChecks.cs'     @('context-menu') 'L3' 'context-menu assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ArchiveChecks.cs'         @('archive') 'L3' 'archive assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/OpenWithChecks.cs'        @('open-with') 'L3' 'open-with assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ScreenRecorderChecks.cs'  @('screen-recorder') 'L3' 'screen-recorder assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ScreenshotChecks.cs'     @('screenshot') 'L3' 'screenshot tool assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ScreenPenChecks.cs'      @('screen-pen') 'L3' 'screen pen tool assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CompressorChecks.cs'     @('compressor') 'L3' 'compressor tool assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MediaEditorChecks.cs'    @('media-editor') 'L3' 'media-editor assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/FlashDownloaderChecks.cs' @('flash-downloader') 'L3' 'flash-downloader assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MapDownloaderChecks.cs'   @('map-downloader') 'L3' 'map-downloader assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MediaPlayerChecks.cs'     @('media-player') 'L3' 'media-player assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/OsuManiaChecks.cs'        @('osu-mania') 'L3' 'osu-mania assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/OsuManiaEditorChecks.cs'  @('osu-mania-editor') 'L3' 'osu mania editor assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/StarRatingChecks.cs'      @('osu-mania') 'L3' 'osu-mania assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PdfReaderChecks.cs'       @('pdf-reader') 'L3' 'pdf-reader assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PdfTextChecks.cs'         @('pdf-reader') 'L3' 'pdf-reader assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PdfAssociationChecks.cs'  @('pdf-reader') 'L3' 'pdf-reader assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PictureViewerChecks.cs'   @('picture-viewer') 'L3' 'picture-viewer assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/KpsChecks.cs'             @('kps') 'L3' 'kps assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/KpsInputChecks.cs'        @('kps') 'L3' 'kps assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/SpugChecks.cs'            @('spug') 'L3' 'spug assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Live2DChecks.cs'         @('live2d') 'L3' 'live2d assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Live2DAiChecks.cs'       @('live2d') 'L3' 'live2d AI chat / affection assertions (called from Live2DChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Live2DCareChecks.cs'     @('live2d') 'L3' 'live2d hunger / coins / daily tasks / feeding assertions (called from Live2DChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Live2DTtsToneChecks.cs'  @('live2d') 'L3' 'live2d speech tone / segmented prosody assertions (called from Live2DChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Live2DInteractionScenarioChecks.cs' @('live2d') 'L3' 'live2d interaction scenarios / chat window / vial assertions (called from Live2DChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ScreenStickerChecks.cs'  @('screen-sticker') 'L3' 'screen-sticker assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/BrowserChecks.cs'       @('browser') 'L3' 'browser assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/TextEditorChecks.cs'    @('text-editor') 'L3' 'text-editor assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AudioToolsChecks.cs'    @('audio-tools') 'L3' 'audio-tools assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/VideoToGifChecks.cs'    @('video-to-gif') 'L3' 'video-to-gif assertions')
(New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/WordViewerChecks.cs'     @('word-viewer') 'L3' 'word-viewer assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/ExcelViewerChecks.cs'     @('excel-viewer') 'L3' 'excel-viewer assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PptViewerChecks.cs'       @('ppt-viewer') 'L3' 'ppt-viewer assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/PptAssociationChecks.cs' @('ppt-viewer') 'L3' 'ppt-viewer file association assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MaintenanceChecks.cs'     @('maintenance') 'L3' 'maintenance assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/SoftwareUpdaterChecks.cs' @('software-updater') 'L3' 'software-updater assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CalculatorChecks.cs'     @('calculator') 'L3' 'calculator + shared expression engine assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/KinCalculatorChecks.cs'  @('calculator') 'L3' 'calculator kin (kinship) mode assertions (called from CalculatorChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/DateCalculatorChecks.cs' @('calculator') 'L3' 'calculator date mode assertions (called from CalculatorChecks.Run)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/RandomNumberChecks.cs'   @('random-number') 'L3' 'random number grid / sampling / exact decimal assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/NumberConverterChecks.cs' @('number-converter') 'L3' 'number converter: chinese / money / english / roman / radix / scientific assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/FunctionPlotChecks.cs'   @('function-plot') 'L3' 'function plot viewport / ticks / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MailChecks.cs'           @('mail') 'L3' 'mail collector presets / html / dpapi / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MailSenderChecks.cs'     @('mail-sender') 'L3' 'mail sender: richtext<->html / addresses / composer / request headers / dpapi / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/LauncherChecks.cs'       @('launcher') 'L3' 'launcher import / invalid detection / icon path / linked startup / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/MemeBoardChecks.cs'      @('meme-board') 'L3' 'meme board rules / target matcher / timing / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/TaskManagerChecks.cs'    @('task-manager') 'L3' 'task manager formatting / kill plan / startup / process row assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AppManagerChecks.cs'     @('app-manager') 'L3' 'app manager include rules / date / size / command line / sort assertions (real scan is read-only)')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AppDataCleanerChecks.cs' @('appdata-cleaner') 'L3' 'appdata cleaner rules / AI parsing / analysis retention assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/DiskAnalyzerChecks.cs'    @('disk-analyzer') 'L3' 'disk analyzer scan aggregation / duplicates / pie+treemap layout / csv / delete guard assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AiCoreChecks.cs'         @('ai-core') 'L3' 'global AI config / provider / request parsing assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/TetrisChecks.cs'         @('tetris') 'L3' 'tetris pieces / SRS kicks / line clears / score / hold / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/Game2048Checks.cs'       @('game-2048') 'L3' '2048 merge rules / directions / items / undo / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/VsrgChecks.cs'           @('vsrg') 'L3' 'vsrg chart parsing / osz import / mapset scan / judgement tiers / gameplay engine assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/BoardGamesNewGameChecks.cs' @('board-new-games') 'L3' 'doudizhu patterns / junqi rules assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AiAndFourJunqiChecks.cs' @('ai-games') 'L3' 'ai difficulty / gomoku / xiangqi / doudizhu / junqi / tetris ai / four-kingdoms junqi assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/GoChecks.cs' @('go') 'L3' 'go rules / capture / suicide / ko / scoring / snapshot / ai assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/SnakeChecks.cs' @('snake') 'L3' 'snake engine / modes / edge / respawn / scoring / nine ai levels assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/LudoChecks.cs' @('ludo') 'L3' 'ludo board / takeoff / exact finish / capture / flight line / turns assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CheckersChecks.cs' @('checkers') 'L3' 'checkers geometry / seat rules / jumps / win / handicap / ai assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CheckersNetChecks.cs' @('checkers-net') 'L3' 'checkers net loopback assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/WorldClockChecks.cs' @('world-clock') 'L3' 'world clock time zone / format / reorder / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/HotkeyChecks.cs' @('hotkeys') 'L3' 'shortcut combo / registry / notification assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/StopwatchChecks.cs' @('stopwatch') 'L3' 'stopwatch session / format / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CalendarChecks.cs' @('calendar') 'L3' 'calendar month cells / keyboard / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/NotificationLogChecks.cs' @('notification-log') 'L3' 'notification history / persistence assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/DiaryChecks.cs'          @('diary') 'L3' 'diary entries / richtext<->html / search assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/WeatherChecks.cs'        @('weather') 'L3' 'weather code catalog / wind direction / urls / fake-handler request layer / slicing / displays / cache / config assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/CountdownChecks.cs' @('countdown') 'L3' 'countdown engine / parsing assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/AlarmChecks.cs' @('alarm') 'L3' 'alarm schedule / snooze assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/TextConverterChecks.cs' @('text-converter') 'L3' 'text transform / shortcut model assertions')
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/StartupManagerChecks.cs' @('startup-manager') 'L3' 'startup manager tool metadata / filter assertions')

    # ---------- tests: anything else in the self-check project is unknown wiring ----------
    (New-Rule 'tests/YuLiangToolkit.FrameworkSelfCheck/*.cs' @('ALL') 'L4' 'unmapped self-check source' -Fallback)
    (New-Rule 'tests/*'                                      @('ALL') 'L4' 'unknown test source' -Fallback)

    # ---------- src: core public wheels are cross-layer ----------
    (New-Rule 'src/YuLiangToolkit.Core/*' @('ALL') 'L4' 'cross-layer change in Core public wheels')

    # ---------- src: XAML-only tool edits -> build + screenshot, no self-check group ----------
    # (code-behind *.xaml.cs does not match this rule and falls through to its tool group)
    (New-Rule 'src/YuLiangToolkit.Tools.*/Views/*.xaml' @() 'L1' 'tool XAML only: build + screenshot smoke')
    (New-Rule 'src/*/Views/*.xaml'                      @() 'L1' 'tool XAML only: build + screenshot smoke')

    # ---------- src: one tool -> its group(s) ----------
    (New-Rule 'src/YuLiangToolkit.Tools.BatchRename/*'     @('batch-rename') 'L2' 'batch-rename')
    (New-Rule 'src/YuLiangToolkit.Tools.ContextMenu/*'    @('context-menu') 'L2' 'context menu manager')
    (New-Rule 'src/YuLiangToolkit.Tools.Archive/*'        @('archive') 'L2' 'archive tool')
    (New-Rule 'src/YuLiangToolkit.Tools.FlashDownloader/*' @('flash-downloader') 'L2' 'flash-downloader')
    (New-Rule 'src/YuLiangToolkit.Tools.ChatRoom/*'        @('chat-room') 'L2' 'chat-room')
    (New-Rule 'src/YuLiangToolkit.Tools.MapDownloader/*'   @('map-downloader') 'L2' 'map-downloader')
    (New-Rule 'src/YuLiangToolkit.Tools.MediaPlayer/*'     @('media-player') 'L2' 'media-player')
    (New-Rule 'src/YuLiangToolkit.Tools.OsuMania/*'        @('osu-mania','osu-mania-editor') 'L2' 'osu-mania (shared project: converters + chart editor)')
    (New-Rule 'src/YuLiangToolkit.Tools.BoardGames/*'      @('board-games','board-net','board-room') 'L3' 'board rules + net + room share one project (kept conservative on purpose)')
    (New-Rule 'src/YuLiangToolkit.Tools.PictureViewer/*'   @('picture-viewer') 'L2' 'picture-viewer')
    (New-Rule 'src/YuLiangToolkit.Tools.PdfReader/*'       @('pdf-reader') 'L2' 'pdf-reader')
    (New-Rule 'src/YuLiangToolkit.Tools.Kps/*'             @('kps') 'L2' 'kps')
    (New-Rule 'src/YuLiangToolkit.Tools.SpugCaptcha/*'     @('spug') 'L2' 'spug')
    (New-Rule 'src/YuLiangToolkit.Tools.Live2D/*'          @('live2d') 'L2' 'live2d')
    (New-Rule 'src/YuLiangToolkit.Tools.Browser/*'         @('browser') 'L2' 'browser')
    (New-Rule 'src/YuLiangToolkit.Tools.TextEditor/*'      @('text-editor') 'L2' 'text-editor')
    (New-Rule 'src/YuLiangToolkit.Tools.AudioTools/*'       @('audio-tools') 'L2' 'audio tools')
    (New-Rule 'src/YuLiangToolkit.Tools.VideoToGif/*'       @('video-to-gif') 'L2' 'video to gif tool')
(New-Rule 'src/YuLiangToolkit.Tools.WordViewer/*'       @('word-viewer') 'L2' 'word viewer')
    (New-Rule 'src/YuLiangToolkit.Tools.ExcelViewer/*'      @('excel-viewer') 'L2' 'excel viewer')
    (New-Rule 'src/YuLiangToolkit.Tools.PptViewer/*'        @('ppt-viewer') 'L2' 'ppt viewer')
    (New-Rule 'src/YuLiangToolkit.Tools.OpenWith/*'          @('open-with') 'L2' 'open-with tool')
    (New-Rule 'src/YuLiangToolkit.Tools.ScreenRecorder/*'    @('screen-recorder') 'L2' 'screen recorder / GIF tool')
    (New-Rule 'src/YuLiangToolkit.Tools.Screenshot/*'        @('screenshot') 'L2' 'screenshot tool (capture / annotate / pin)')
    (New-Rule 'src/YuLiangToolkit.Tools.ScreenPen/*'         @('screen-pen') 'L2' 'screen pen (desktop overlay / palette / hotkeys)')
    (New-Rule 'src/YuLiangToolkit.Tools.Compressor/*'        @('compressor') 'L2' 'compressor (image / audio / video)')
    (New-Rule 'src/YuLiangToolkit.Tools.MediaEditor/*'       @('media-editor') 'L2' 'video / GIF editor tool')
    (New-Rule 'src/YuLiangToolkit.Tools.SoftwareUpdater/*'   @('software-updater') 'L2' 'winget software updater tool')
    (New-Rule 'src/YuLiangToolkit.Tools.Calculator/*'         @('calculator') 'L2' 'calculator tool (expression engine lives in Core)')
    (New-Rule 'src/YuLiangToolkit.Tools.RandomNumber/*'       @('random-number') 'L2' 'random number tool (exact decimal wheel lives in Core)')
    (New-Rule 'src/YuLiangToolkit.Tools.NumberConverter/*'    @('number-converter') 'L2' 'number converter tool (number text / money / english / radix)')
    (New-Rule 'src/YuLiangToolkit.Tools.FunctionPlot/*'       @('function-plot') 'L2' 'function plot tool')
    (New-Rule 'src/YuLiangToolkit.Tools.ScreenSticker/*'       @('screen-sticker') 'L2' 'screen sticker tool')
    (New-Rule 'src/YuLiangToolkit.Tools.Mail/*'               @('mail') 'L2' 'mail collector tool')
    (New-Rule 'src/YuLiangToolkit.Tools.MailSender/*'         @('mail-sender') 'L2' 'mail sender tool (resend push)')
    (New-Rule 'src/YuLiangToolkit.Tools.Launcher/*'           @('launcher') 'L2' 'software launcher tool')
    (New-Rule 'src/YuLiangToolkit.Tools.MemeBoard/*'          @('meme-board') 'L2' 'meme favorite board / QQ paste tool')
    (New-Rule 'src/YuLiangToolkit.Tools.TaskManager/*'        @('task-manager') 'L2' 'task manager: process / port / gpu / performance monitor')
    (New-Rule 'src/YuLiangToolkit.Tools.StartupManager/*'     @('startup-manager') 'L2' 'startup manager: scan / enable-disable / delete startup entries')
    (New-Rule 'src/YuLiangToolkit.Tools.AppManager/*'         @('app-manager') 'L2' 'app manager: installed apps / uninstall / modify')
    (New-Rule 'src/YuLiangToolkit.Tools.AppDataCleaner/*'     @('appdata-cleaner') 'L2' 'appdata cleaner: scan / rules / AI analysis / recycle-bin delete')
    (New-Rule 'src/YuLiangToolkit.Tools.DiskAnalyzer/*'       @('disk-analyzer') 'L2' 'disk analyzer: scan engine / duplicates / file actions / exporter')
    (New-Rule 'src/YuLiangToolkit.Tools.Games/Game2048/*'    @('game-2048') 'L2' 'games: 2048 (engine / view model / renderer)')
    (New-Rule 'src/YuLiangToolkit.Tools.Games/Tetris/*'      @('tetris','ai-games') 'L3' 'games: tetris + ai-games (shared AI checks)')
    (New-Rule 'src/YuLiangToolkit.Tools.Games/Snake/*'       @('snake') 'L2' 'games: snake')
    (New-Rule 'src/YuLiangToolkit.Tools.Games/*'             @('tetris','snake','game-2048','ai-games') 'L3' 'games: shared project files')
    (New-Rule 'src/YuLiangToolkit.Tools.Vsrg/*'              @('vsrg') 'L2' 'vsrg rhythm game (osu mania parsing / osz import / gameplay engine)')
    (New-Rule 'src/YuLiangToolkit.Tools.WorldClock/*'        @('world-clock') 'L2' 'world clock tool (time zone math / catalog / reorder)')
    (New-Rule 'src/YuLiangToolkit.Tools.Stopwatch/*'         @('stopwatch') 'L2' 'stopwatch tool (session state machine / formatting / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.Calendar/*'          @('calendar') 'L2' 'calendar tool (month cells / navigation / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.NotificationLog/*'   @('notification-log') 'L2' 'notification history tool (storage / filtering / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.Countdown/*'         @('countdown') 'L2' 'countdown tool (engine / parsing / formatting / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.Alarm/*'             @('alarm') 'L2' 'alarm tool (schedule / snooze / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.TextConverter/*'     @('text-converter') 'L2' 'text converter (transformers / shortcuts / config)')
    (New-Rule 'src/YuLiangToolkit.Tools.Diary/*'            @('diary') 'L2' 'diary tool (rich/plain text entries, per-entry json)')
    (New-Rule 'src/YuLiangToolkit.Tools.Weather/*'          @('weather') 'L2' 'weather tool (open-meteo forecast / geocoding / cache fallback)')
    (New-Rule 'src/YuLiangToolkit.Core/Shell/ClockBarSource.cs' @('calendar') 'L3' 'title bar clock source (timezone + formatting)')
    # Core 的快捷键与通知是公共轮子：改它们直接跑 hotkeys 组（比 ALL 便宜，且这两处改动最容易踩回归）
    (New-Rule 'src/YuLiangToolkit.Core/Input/*'              @('hotkeys','text-converter') 'L3' 'shortcut engine / registry / adapter / key sender')
    (New-Rule 'src/YuLiangToolkit.Core/Notifications/*'      @('hotkeys','notification-log') 'L3' 'notification center / sinks / settings view / history')
    (New-Rule 'src/YuLiangToolkit.Core/Controls/HotkeyBox.cs' @('hotkeys') 'L3' 'hotkey capture control')
    (New-Rule 'src/YuLiangToolkit.Core/Media/SoundPlayer.cs' @('stopwatch') 'L3' 'sound player used by stopwatch')
    (New-Rule 'src/YuLiangToolkit.Tools.Sample/*'          @() 'L1' 'framework template, no dedicated group: build + manual smoke')
    (New-Rule 'src/*'                                      @('ALL') 'L4' 'unmapped src project' -Fallback)

    # ---------- shell (main app): cross-group files MUST come before the broad rules ----------
    (New-Rule 'App.xaml'                  @('theme','shell') 'L3' 'global styles: zero assertions -> screenshot home + one tool page + both themes')
    (New-Rule 'App.xaml.cs'               @('shell') 'L3' 'app startup: no direct assertions -> screenshot smoke too')
    (New-Rule 'MainWindow.*'              @('shell') 'L2' 'main window: no direct assertions -> screenshot smoke too')
    (New-Rule 'Views/Themes/*'            @('theme') 'L2' 'theme tokens (theme group exists for this)')
    (New-Rule 'Views/MiniPlayerPanel.*'   @('shell','media-player') 'L2' 'shared with media-player assertions')
    (New-Rule 'Views/*'                   @('shell') 'L2' 'shell views')
    (New-Rule 'ViewModels/*'              @('shell') 'L2' 'shell view models')
    (New-Rule 'Models/ShellConfig.cs'     @('shell','theme') 'L2' 'shared with theme assertions')
    (New-Rule 'Models/ShellCategories.cs' @('shell','board-games') 'L2' 'shared with board-games assertions')
    (New-Rule 'Models/*'                  @('shell') 'L2' 'shell models')
    (New-Rule 'Converters/*'              @() 'L1' 'no assertions: build + screenshot smoke')
    (New-Rule 'SingleInstance.cs'         @('shell') 'L2' 'single instance')
    (New-Rule 'FileLaunchRouter.cs'       @('shell') 'L2' 'open-with launch routing: no direct assertions -> screenshot smoke')
    (New-Rule 'YuLiangTookit.csproj'      @('ALL') 'L4' 'main project wiring: full + manual checklist (refs / DefaultItemExcludes / no CopyToOutputDirectory / screenshot)')

    # ---------- unknown impact -> full ----------
    (New-Rule '*.xaml' @('shell') 'L2' 'unmapped XAML: shell group + screenshot smoke')
    (New-Rule '*'      @('ALL') 'L4' 'unmapped path' -Fallback)
)

# ---------------------------------------------------------------------------
# Helpers
# ---------------------------------------------------------------------------
function Get-ProgramGroups {
    if (-not (Test-Path -LiteralPath $programPath)) {
        Write-Host "ERROR: cannot find $programPath"
        exit 2
    }
    $result = @()
    $text = Get-Content -LiteralPath $programPath -Raw -Encoding UTF8
    $pattern = '(?m)^\s{4}\("([a-z0-9\-]+)",\s*"([^"]*)"\),'
    foreach ($m in [regex]::Matches($text, $pattern)) {
        $result += [pscustomobject]@{ Id = $m.Groups[1].Value; Label = $m.Groups[2].Value }
    }
    return $result
}

function Test-IgnoredPath {
    param([string]$Path)
    if ($Path -match '(^|/)(bin|obj|\.artifacts|\.git|\.idea|\.vs|dist|shots|\.dotnet-cli-home)/') { return $true }
    if ($Path -match '^(FlashGameDownloader|PictureView|MapDownloader)/') { return $true }
    return $false
}

function Resolve-RepoPath {
    param([string]$Path)
    $p = $Path
    if ([System.IO.Path]::IsPathRooted($p)) {
        $rootFull = [System.IO.Path]::GetFullPath($repoRoot).TrimEnd([char[]]@('\', '/'))
        $full = [System.IO.Path]::GetFullPath($p)
        if ($full.StartsWith($rootFull, [System.StringComparison]::OrdinalIgnoreCase)) {
            $p = $full.Substring($rootFull.Length).TrimStart([char[]]@('\', '/'))
        }
        else {
            return $null
        }
    }
    $p = $p -replace '\\', '/'
    while ($p.StartsWith('./')) { $p = $p.Substring(2) }
    return $p
}

function Expand-InputPath {
    param([string]$Path)
    $p = Resolve-RepoPath $Path
    if (-not $p) { return @() }
    $abs = Join-Path $repoRoot ($p -replace '/', '\')
    if (Test-Path -LiteralPath $abs -PathType Container) {
        $items = @()
        foreach ($file in (Get-ChildItem -LiteralPath $abs -File -Recurse -Force)) {
            $rel = Resolve-RepoPath $file.FullName
            if (-not $rel) { continue }
            if (Test-IgnoredPath $rel) { continue }
            $items += $rel
        }
        return $items
    }
    return @($p)
}

function Get-ChangedFiles {
    if ($Files.Count -gt 0) {
        $list = @()
        foreach ($item in $Files) {
            foreach ($expanded in (Expand-InputPath $item)) { $list += $expanded }
        }
        return @($list | Where-Object { -not (Test-IgnoredPath $_) } | Select-Object -Unique)
    }

    $gitArgs = @('-C', $repoRoot, '-c', 'core.quotePath=false')
    # Native commands may write warnings to stderr (e.g. git core.autocrlf notices);
    # with $ErrorActionPreference = 'Stop' Windows PowerShell 5.1 turns that into a
    # terminating NativeCommandError, so relax it only around the git calls.
    $previousEap = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $tracked = & git @gitArgs diff --name-only HEAD 2>$null
        $gitExit = $LASTEXITCODE
        if ($gitExit -ne 0) {
            Write-Host 'ERROR: git diff failed; pass -Files <paths> or run this from the repo.'
            exit 2
        }
        $untracked = & git @gitArgs ls-files --others --exclude-standard 2>$null
    }
    finally {
        $ErrorActionPreference = $previousEap
    }
    $all = @()
    foreach ($item in (@($tracked) + @($untracked))) {
        if (-not $item -or $item.Trim().Length -eq 0) { continue }
        $rel = Resolve-RepoPath $item
        if (-not $rel) { continue }
        if (Test-IgnoredPath $rel) { continue }
        $all += $rel
    }
    return @($all | Select-Object -Unique)
}

function Resolve-Mapping {
    param([string]$Path)
    foreach ($rule in $mapping) {
        if ($Path -like $rule.Pattern) { return $rule }
    }
    return $null
}

function Get-Selection {
    param([string[]]$Paths, [switch]$ForceAll, [int]$EscalateAt = 8)
    $groups = @()
    $matched = @()
    $notes = @()
    $unmapped = @()
    $escalate = $false

    foreach ($path in $Paths) {
        $rule = Resolve-Mapping $path
        if (-not $rule) {
            $unmapped += $path
            continue
        }
        $matched += $rule
        if ($rule.Groups -contains 'ALL') {
            $escalate = $true
            $notes += ("{0} -> ALL ({1})" -f $path, $rule.Note)
            continue
        }
        foreach ($group in $rule.Groups) {
            if ($groups -notcontains $group) { $groups += $group }
        }
    }

    if ($ForceAll) { $escalate = $true }
    if ($unmapped.Count -gt 0) {
        $escalate = $true
        $notes += ("unmapped -> ALL: {0}" -f ($unmapped -join ', '))
    }
    if ($groups.Count -ge $EscalateAt) {
        $escalate = $true
        $notes += ("{0} groups affected (>= {1}) -> ALL is cheaper" -f $groups.Count, $EscalateAt)
    }

    $needBuild = $false
    foreach ($rule in $matched) {
        if ($rule.Tier -ne 'L0') { $needBuild = $true }
    }
    if ($escalate) { $needBuild = $true }

    return [pscustomobject]@{
        Groups = $groups
        Notes = $notes
        Unmapped = $unmapped
        Escalate = $escalate
        NeedBuild = $needBuild
    }
}

function Format-Groups {
    param($Groups, [bool]$RunAll)
    if ($RunAll) { return 'ALL' }
    if ($Groups.Count -eq 0) { return '(build only, no group)' }
    return (($Groups | Sort-Object) -join ',')
}

# ---------------------------------------------------------------------------
# Mapping / wiring / docs SelfTest (also runs automatically before every selection)
# ---------------------------------------------------------------------------
function Get-SelfTestErrors {
    $errors = @()
    $programText = Get-Content -LiteralPath $programPath -Raw -Encoding UTF8

    if ($knownIds.Count -lt 1) { $errors += 'no self-check groups parsed from Program.cs' }
    if (($knownIds | Select-Object -Unique).Count -ne $knownIds.Count) { $errors += 'duplicate self-check group ids in Program.cs' }

    # every group id used in any RunGroupModule/RunGroup/EnterGroup call must be known
    foreach ($m in [regex]::Matches($programText, '(?:RunGroupModule|RunGroup|EnterGroup)\("([a-z0-9\-]+)"')) {
        $id = $m.Groups[1].Value
        if ($knownIds -notcontains $id) { $errors += ("Program.cs wiring references unknown group id '{0}'" -f $id) }
    }
    # every group must be wired at least once
    foreach ($id in $knownIds) {
        $wired = [regex]::Matches($programText, ('(?:RunGroupModule|RunGroup|EnterGroup)\("' + [regex]::Escape($id) + '"')).Count
        if ($wired -eq 0) { $errors += ("group '{0}' is not wired into Program.cs at all" -f $id) }
    }

    # mapping ids <-> known ids
    $mappedIds = @($mapping | ForEach-Object { $_.Groups } | Where-Object { $_ -ne 'ALL' } | Select-Object -Unique)
    foreach ($id in $mappedIds) {
        if ($knownIds -notcontains $id) { $errors += ("mapping references unknown group id '{0}'" -f $id) }
    }
    foreach ($id in $knownIds) {
        $reachable = @($mapping | Where-Object { $_.Groups -contains $id }).Count
        if ($reachable -eq 0) { $errors += ("self-check group '{0}' is not reachable from any path mapping" -f $id) }
    }

    # cross-group expectations: files asserted by more than one module must map to all of them
    $expectations = @(
        @{ Path = 'Views/MiniPlayerPanel.xaml.cs';       Groups = @('shell','media-player') }
        @{ Path = 'Models/ShellConfig.cs';              Groups = @('shell','theme') }
        @{ Path = 'Models/ShellCategories.cs';          Groups = @('shell','board-games') }
        @{ Path = 'App.xaml';                           Groups = @('theme','shell') }
        @{ Path = 'Views/Themes/DefaultTheme.xaml';     Groups = @('theme') }
        @{ Path = 'Views/HomeView.xaml';                Groups = @('shell') }
        @{ Path = 'Converters/ColorToBrushConverter.cs'; Groups = @() }
        @{ Path = 'YuLiangTookit.csproj';               Groups = @('ALL') }
        @{ Path = 'tests/YuLiangToolkit.FrameworkSelfCheck/BoardGamesChecks.cs'; Groups = @('board-games','board-net','board-room') }
        @{ Path = 'src/YuLiangToolkit.Tools.AudioTools/Views/VideoToAudioView.xaml'; Groups = @() }
        @{ Path = 'src/YuLiangToolkit.Tools.BoardGames/Shared/BoardProtocol.cs'; Groups = @('board-games','board-net','board-room') }
    )
    foreach ($exp in $expectations) {
        $rule = Resolve-Mapping $exp.Path
        if (-not $rule) {
            $errors += ("expected mapping missing for '{0}'" -f $exp.Path)
            continue
        }
        $actual = @($rule.Groups | Sort-Object)
        $expected = @($exp.Groups | Sort-Object)
        if (($actual -join ',') -ne ($expected -join ',')) {
            $errors += ("'{0}' maps to [{1}] but expected [{2}]" -f $exp.Path, ($actual -join ','), ($expected -join ','))
        }
    }

    # every check module must be mapped explicitly and actually wired into Program.cs
    $moduleCount = 0
    foreach ($file in (Get-ChildItem -LiteralPath $checkSourceDir -File -Filter '*Checks.cs' -ErrorAction SilentlyContinue)) {
        $moduleCount++
        $stem = [System.IO.Path]::GetFileNameWithoutExtension($file.Name)
        $probe = ('tests/YuLiangToolkit.FrameworkSelfCheck/{0}' -f $file.Name)
        $rule = Resolve-Mapping $probe
        if (-not $rule) { $errors += ("check module '{0}' has no mapping rule" -f $file.Name) }
        elseif ($rule.Fallback) { $errors += ("check module '{0}' only hits the fallback rule; map it explicitly" -f $file.Name) }
        if (-not $programText.Contains($stem + '.')) {
            $errors += ("check module '{0}' is not called from Program.cs (assertions would never run)" -f $file.Name)
        }
    }

    # every tool project must be mapped explicitly and referenced by main csproj + solution
    $toolCount = 0
    $mainText = Get-Content -LiteralPath $mainProject -Raw -Encoding UTF8
    $slnText = Get-Content -LiteralPath $solutionFile -Raw -Encoding UTF8
    $checkText = Get-Content -LiteralPath $checkProject -Raw -Encoding UTF8
    # main csproj uses a wildcard ProjectReference so new tools do not need to edit it
    $hasWildcardToolRef = $mainText.Contains('YuLiangToolkit.Tools.*\YuLiangToolkit.Tools.*.csproj')
    $noSelfCheckTools = @('Sample')
    foreach ($dir in (Get-ChildItem -LiteralPath $srcDir -Directory -ErrorAction SilentlyContinue)) {
        if ($dir.Name -notlike 'YuLiangToolkit.Tools.*') { continue }
        $toolCount++
        $name = $dir.Name.Substring('YuLiangToolkit.Tools.'.Length)
        $token = 'Tools.' + $name
        $probe = ('src/{0}/SomeFile.cs' -f $dir.Name)
        $rule = Resolve-Mapping $probe
        if (-not $rule) { $errors += ("tool project '{0}' has no mapping rule" -f $dir.Name) }
        elseif ($rule.Fallback) { $errors += ("tool project '{0}' only hits the fallback rule; add an explicit mapping" -f $dir.Name) }
        if (-not $hasWildcardToolRef -and -not $mainText.Contains($token)) { $errors += ("tool project '{0}' is not referenced by YuLiangTookit.csproj" -f $name) }
        if (-not $slnText.Contains($token)) { $errors += ("tool project '{0}' is not in YuLiangToolkit.sln" -f $name) }
        if (($noSelfCheckTools -notcontains $name) -and (-not $checkText.Contains($token))) {
            $errors += ("tool project '{0}' has no self-check group but is not whitelisted" -f $name)
        }
    }

    # no-group projects must stay explicitly marked as manual-smoke in the mapping
    foreach ($name in $noSelfCheckTools) {
        $rule = Resolve-Mapping ('src/YuLiangToolkit.Tools.{0}/SomeFile.cs' -f $name)
        if (-not $rule -or $rule.Groups.Count -ne 0 -or $rule.Tier -ne 'L1') {
            $errors += ("tool project '{0}' must stay mapped to build-only (L1, no self-check group)" -f $name)
        }
    }

    # docs must mention every group id (keeps verification.md in sync with code)
    $docText = Get-Content -LiteralPath $verificationDoc -Raw -Encoding UTF8
    foreach ($id in $knownIds) {
        if (-not $docText.Contains('`' + $id + '`')) {
            $errors += ("docs/dev/verification.md does not mention group id '{0}'" -f $id)
        }
    }

    return [pscustomobject]@{
        Errors = $errors
        ToolCount = $toolCount
        ModuleCount = $moduleCount
    }
}

# ---------------------------------------------------------------------------
# Parse groups; -List / -SelfTest modes
# ---------------------------------------------------------------------------
$programGroups = @(Get-ProgramGroups)
$knownIds = @($programGroups | ForEach-Object { $_.Id })
$labels = @{}
foreach ($g in $programGroups) { $labels[$g.Id] = $g.Label }

if ($List) {
    Write-Host 'SELF-CHECK GROUPS (parsed from tests\YuLiangToolkit.FrameworkSelfCheck\Program.cs):'
    foreach ($g in $programGroups) {
        Write-Host (('  {0,-16} {1}' -f $g.Id, $g.Label))
    }
    Write-Host ''
    Write-Host 'PATH -> GROUP MAPPING (first match wins; L0=docs, L1=build only, L2=1~2 groups, L3=3~7, L4=full --all):'
    foreach ($rule in $mapping) {
        $groupText = if ($rule.Groups -contains 'ALL') { 'ALL' } elseif ($rule.Groups.Count -eq 0) { '(none)' } else { ($rule.Groups -join ',') }
        Write-Host (('  {0,-58} -> {1,-34} [{2}] {3}' -f $rule.Pattern, $groupText, $rule.Tier, $rule.Note))
    }
    Write-Host ''
    Write-Host 'Legend: ALL = full --all; (none) = build only, no self-check group.'
    Write-Host 'Reminder: mapping coverage is not assertion coverage; no-group files still need a manual/screenshot smoke.'
    exit 0
}

$selfTestResult = Get-SelfTestErrors
if ($SelfTest) {
    if ($selfTestResult.Errors.Count -eq 0) {
        Write-Host ("SELFTEST OK: {0} groups, {1} tool projects, {2} check modules, {3} mapping rules" -f $knownIds.Count, $selfTestResult.ToolCount, $selfTestResult.ModuleCount, $mapping.Count)
        exit 0
    }
    Write-Host 'SELFTEST DRIFT (fix scripts/check.ps1 mapping / Program.cs wiring / docs; see docs/dev/verification.md):'
    foreach ($err in $selfTestResult.Errors) { Write-Host ("  - {0}" -f $err) }
    exit 2
}
if ($selfTestResult.Errors.Count -gt 0) {
    Write-Host 'MAPPING DRIFT: scripts/check.ps1 is out of sync with Program.cs / src / docs.'
    foreach ($err in ($selfTestResult.Errors | Select-Object -First 10)) { Write-Host ("  - {0}" -f $err) }
    if ($selfTestResult.Errors.Count -gt 10) { Write-Host ("  ... and {0} more (run -SelfTest)" -f ($selfTestResult.Errors.Count - 10)) }
    exit 2
}

# ---------------------------------------------------------------------------
# Select groups
# ---------------------------------------------------------------------------
$changed = @(Get-ChangedFiles)
$selection = $null
$useAll = $false
$finalGroups = @()
$needBuild = $false

if ($All -and $Groups.Count -gt 0) {
    Write-Host 'ERROR: -All and -Groups cannot be combined.'
    exit 2
}

if ($Groups.Count -gt 0) {
    $requested = @()
    foreach ($raw in $Groups) {
        foreach ($part in ($raw -split '[,;]')) {
            $g = $part.Trim()
            if ($g.Length -eq 0) { continue }
            $canonical = @($knownIds | Where-Object { $_ -eq $g })
            if ($canonical.Count -eq 0) {
                Write-Host ("ERROR: unknown self-check group '{0}'. Known: {1}" -f $g, ($knownIds -join ', '))
                exit 2
            }
            if ($requested -notcontains $canonical[0]) { $requested += $canonical[0] }
        }
    }
    $finalGroups = @($knownIds | Where-Object { $requested -contains $_ })
    $needBuild = $true
}
elseif ($All) {
    $useAll = $true
    $needBuild = $true
}
else {
    if ($changed.Count -eq 0) {
        Write-Host '== changed: 0 file(s)'
        Write-Host '== nothing to verify (clean working tree). Use -All for a full run.'
        exit 0
    }
    $selection = Get-Selection -Paths $changed -EscalateAt $FullAt
    $useAll = $selection.Escalate
    $needBuild = $selection.NeedBuild
    if (-not $useAll) {
        $finalGroups = @($knownIds | Where-Object { $selection.Groups -contains $_ })
    }
}

# ---------------------------------------------------------------------------
# Report the selection
# ---------------------------------------------------------------------------
$tier = 'L0'
if ($needBuild) {
    if ($useAll) { $tier = 'L4' }
    elseif ($finalGroups.Count -eq 0) { $tier = 'L1' }
    elseif ($finalGroups.Count -le 2) { $tier = 'L2' }
    else { $tier = 'L3' }
}

Write-Host ("== repo: {0}" -f $repoRoot)
if ($changed.Count -gt 0) {
    Write-Host ("== changed: {0} file(s)" -f $changed.Count)
    $shown = 0
    foreach ($path in $changed) {
        if ($shown -ge 40) {
            Write-Host ("   ... and {0} more" -f ($changed.Count - 40))
            break
        }
        $rule = Resolve-Mapping $path
        $groupText = if (-not $rule) { 'UNMAPPED -> ALL' } elseif ($rule.Groups -contains 'ALL') { 'ALL' } elseif ($rule.Groups.Count -eq 0) { if ($rule.Tier -eq 'L0') { 'docs only' } else { 'build only' } } else { ($rule.Groups -join ',') }
        Write-Host ("   {0} -> {1}" -f $path, $groupText)
        $shown++
    }
}
if ($selection -and $selection.Notes.Count -gt 0) {
    foreach ($note in $selection.Notes) { Write-Host ("   ! {0}" -f $note) }
}
$buildText = if ($needBuild -and -not $SkipBuild) { 'yes' } elseif ($needBuild) { 'skipped (-SkipBuild)' } else { 'no' }
$checkText = if ($tier -eq 'L0') { 'none (docs only)' } else { Format-Groups $finalGroups $useAll }
Write-Host ("== tier: {0} | build: {1} | self-check: {2}" -f $tier, $buildText, $checkText)

$dotnetArgs = @('run', '--project', $checkProject)
if ($needBuild -and -not $SkipBuild) { $dotnetArgs += '--no-build' }
$dotnetArgs += '--'
if ($useAll) { $dotnetArgs += '--all' } else { $dotnetArgs += ($finalGroups -join ',') }
$preview = if (-not $useAll -and $finalGroups.Count -eq 0) { '(no self-check: build only)' } else { 'dotnet ' + ($dotnetArgs -join ' ') }

if ($DryRun) {
    if (-not $needBuild -and -not $useAll -and $finalGroups.Count -eq 0) {
        Write-Host '== dry run: docs-only change, no build and no self-check.'
        exit 0
    }
    if ($needBuild -and -not $SkipBuild) { Write-Host '== build: .\build.ps1' }
    Write-Host ("== command: {0}" -f $preview)
    Write-Host '== dry run: nothing executed.'
    exit 0
}

if (-not $needBuild -and -not $useAll -and $finalGroups.Count -eq 0) {
    # Docs-only change: nothing to build or run.
    Write-Host '== docs-only change: no build, no self-check.'
    exit 0
}

# ---------------------------------------------------------------------------
# Build once (cheap global compile signal), then run only the selected groups
# ---------------------------------------------------------------------------
if ($needBuild -and -not $SkipBuild) {
    Write-Host '== build: .\build.ps1'
    try {
        & (Join-Path $repoRoot 'build.ps1')
    }
    catch {
        Write-Host ("BUILD FAILED: {0}" -f $_.Exception.Message)
        exit 1
    }
    if ($LASTEXITCODE -ne 0) {
        Write-Host ("BUILD FAILED (exit {0})" -f $LASTEXITCODE)
        exit 1
    }
}

if (-not $useAll -and $finalGroups.Count -eq 0) {
    if ($needBuild -and $SkipBuild) {
        Write-Host '== build skipped (-SkipBuild); no self-check group for this change (compile NOT verified).'
    }
    else {
        Write-Host '== build OK; no self-check group for this change.'
    }
    Write-Host '== no-group/visual change: do a screenshot or manual smoke, then commit (see docs/dev/verification.md).'
    exit 0
}

Write-Host ("== self-check: {0}" -f (Format-Groups $finalGroups $useAll))

# Never let the self-check inherit a user YLT_HOME (it must not touch real Data/Config).
$previousYltHome = $env:YLT_HOME
$selfCheckHome = Join-Path $logDir ('selfcheck-home-' + (Get-Date -Format 'yyyyMMdd-HHmmss-fff'))
New-Item -ItemType Directory -Force -Path $selfCheckHome | Out-Null
$env:YLT_HOME = $selfCheckHome

# dotnet may write warnings to stderr; keep the preference relaxed while capturing.
$previousEap = $ErrorActionPreference
$ErrorActionPreference = 'Continue'
try {
    $rawOutput = @(& dotnet @dotnetArgs 2>&1)
    $exit = $LASTEXITCODE
}
finally {
    $ErrorActionPreference = $previousEap
    if ($null -eq $previousYltHome) { Remove-Item Env:YLT_HOME -ErrorAction SilentlyContinue }
    else { $env:YLT_HOME = $previousYltHome }
}

$output = @($rawOutput | ForEach-Object {
    if ($_ -is [System.Management.Automation.ErrorRecord]) { $_.ToString() }
    else { [string]$_ }
})

New-Item -ItemType Directory -Force -Path $logDir | Out-Null
$output | Set-Content -LiteralPath $logPath -Encoding UTF8

$passCount = @($output | Where-Object { $_ -match '^PASS\s*\|' }).Count
$failLines = @($output | Where-Object { $_ -match '^FAIL\s*\|' })
$failCount = $failLines.Count

if ($failCount -gt 0) {
    Write-Host ("== FAIL lines ({0}):" -f $failCount)
    $printed = 0
    foreach ($line in $failLines) {
        if ($printed -ge 25) { Write-Host '   ... (see log for the rest)'; break }
        Write-Host ("   {0}" -f $line)
        $printed++
    }
}

# Fail-open cases (a "skipped" case is reported as PASS by some modules). Surface them
# for network/SendInput groups where skipping is a known possibility.
$networkGroups = @('map-downloader','flash-downloader','chat-room','board-net','board-room','kps')
$selectedNetwork = @($networkGroups | Where-Object { $useAll -or ($finalGroups -contains $_) })
if ($selectedNetwork.Count -gt 0) {
    $skipPassLines = @($output | Where-Object { $_ -match '^PASS\s*\|' -and $_ -match $skipMarkerPattern })
    if ($skipPassLines.Count -gt 0) {
        Write-Host ("NOTE: {0} PASS line(s) mention skipped cases (skipped != failed, but review the log)." -f $skipPassLines.Count)
        $printedSkip = 0
        foreach ($line in $skipPassLines) {
            if ($printedSkip -ge 5) { break }
            Write-Host ("   {0}" -f $line)
            $printedSkip++
        }
    }
}

Write-Host ("RESULT: exit={0} pass={1} fail={2} tier={3} groups={4}" -f $exit, $passCount, $failCount, $tier, (Format-Groups $finalGroups $useAll))
if ($exit -ne 0) {
    Write-Host ("LOG: {0}" -f $logPath)
}
exit $exit
