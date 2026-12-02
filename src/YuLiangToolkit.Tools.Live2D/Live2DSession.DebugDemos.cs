using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CoreAi = YuLiangToolkit.Core.AI;
using YuLiangToolkit.Tools.Live2D.Ai;
using YuLiangToolkit.Tools.Live2D.Audio;
using YuLiangToolkit.Tools.Live2D.Play;
using YuLiangToolkit.Tools.Live2D.Interop;
using YuLiangToolkit.Tools.Live2D.Mocap;
using YuLiangToolkit.Tools.Live2D.Model;
using YuLiangToolkit.Tools.Live2D.Rendering;
using YuLiangToolkit.Tools.Live2D.Speech;
using YuLiangToolkit.Tools.Live2D.ViewModels;
using YuLiangToolkit.Tools.Live2D.Views;

namespace YuLiangToolkit.Tools.Live2D;

public sealed partial class Live2DSession
{
    // ---------- 截图冒烟：YLT_LIVE2D_SHOT_FEED=<png>（桌宠 + 聊天窗 + 投喂层拼成一张图） ----------

    private void TryBeginFeedShot()
    {
        if (_feedShotApplied) return;
        var path = Environment.GetEnvironmentVariable("YLT_LIVE2D_SHOT_FEED")?.Trim();
        if (string.IsNullOrEmpty(path)) return;
        if (_viewModel is null) return;
        _feedShotApplied = true;
        _ = RunFeedShotAsync(path);
    }

    private async Task RunFeedShotAsync(string path)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;
        try
        {
            ShowPet();
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 20_000 && !IsLoaded) await Task.Delay(100);
            await Task.Delay(600);
            if (!IsLoaded) { viewModel.Log("投喂截图：模型没加载出来"); return; }

            // 截图用的人造数值（只影响这次临时数据目录）
            var care = EnsureCare();
            care.SetFullness(62);
            care.SetCoins(46);

            ShowAiChatWindow();
            if (_aiChatWindow is null) { viewModel.Log("投喂截图：聊天窗没打开"); return; }
            var pet = _pet;
            if (pet is null) { viewModel.Log("投喂截图：桌宠没打开"); return; }
            await Task.Delay(600);
            UpdateAiChatWindowPosition();

            // 摆两个饭团：一个贴地、一个停在空中（都放在聊天窗左边，截图不挡聊天内容）
            var area = SystemParameters.WorkArea;
            var food = EnsureFoodWindow();
            var chatRight = _aiChatWindow.Left;
            var ballX = Math.Clamp(chatRight - 90, area.Left + 60, area.Right - 60);
            var floorPoint = new Point(ballX, area.Bottom - 50);
            food.SpawnRiceBall(RiceBallKind.Triangle, floorPoint);
            var airPoint = new Point(
                Math.Clamp(ballX - 80, area.Left + 60, area.Right - 60),
                Math.Clamp(area.Bottom - 50, area.Top + 60, area.Bottom - 10));
            food.SpawnRiceBall(RiceBallKind.Sphere, airPoint);

            // 让桌宠朝贴地的那个饭团凑过去张嘴（截图更生动）
            if (pet.GetScreenRect() is { } petRect && _runtime is { IsLoaded: true })
            {
                var nx = (floorPoint.X - (petRect.Left + (petRect.Width * 0.5))) / (petRect.Width * 0.5);
                var ny = (floorPoint.Y - (petRect.Top + (petRect.Height * 0.5))) / (petRect.Height * 0.5);
                _runtime.SetFeedFocus((float)Math.Clamp(nx, -1, 1), (float)Math.Clamp(ny, -1, 1), 0.9f, 0.55f);
            }

            await Task.Delay(700);
            UpdateAiChatWindowPosition();

            var chatRoot = _aiChatWindow.Content as FrameworkElement;
            var foodRoot = food.Content as FrameworkElement;
            if (chatRoot is null || chatRoot.ActualWidth < 2 || chatRoot.ActualHeight < 2)
            {
                viewModel.Log("投喂截图：聊天窗还没布局完");
                return;
            }

            var petBitmap = pet.RenderWindowBitmap();
            var petScreen = pet.GetScreenRect() ?? new Rect(pet.Left, pet.Top, pet.ActualWidth, pet.ActualHeight);
            var chatRect = new Rect(_aiChatWindow.Left, _aiChatWindow.Top, chatRoot.ActualWidth, chatRoot.ActualHeight);
            var union = Rect.Union(new Rect(petScreen.Left, petScreen.Top, petScreen.Width, petScreen.Height), chatRect);
            // 两个饭团在聊天窗左边：把它们的区域也算进拼图，别裁掉
            union = Rect.Union(union, new Rect(floorPoint.X - 70, floorPoint.Y - 70, 140, 140));
            union = Rect.Union(union, new Rect(airPoint.X - 70, airPoint.Y - 70, 140, 140));
            union.Inflate(24, 24);
            union.Intersect(new Rect(area.Left, area.Top, area.Width, area.Height));
            if (union.Width < 2 || union.Height < 2) { viewModel.Log("投喂截图：拼图区域太小"); return; }

            var width = (int)Math.Ceiling(union.Width);
            var height = (int)Math.Ceiling(union.Height);
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x1E, 0x1F, 0x24)), null, new Rect(0, 0, width, height));
                // 桌宠
                dc.DrawImage(petBitmap, new Rect(
                    petScreen.Left - union.Left, petScreen.Top - union.Top, petScreen.Width, petScreen.Height));
                // 聊天窗
                dc.DrawRectangle(new VisualBrush(chatRoot), null, new Rect(
                    chatRect.Left - union.Left, chatRect.Top - union.Top, chatRect.Width, chatRect.Height));
                // 投喂层（透明底，只有饭团 / 米粒）
                if (foodRoot is not null && foodRoot.ActualWidth > 2)
                {
                    dc.DrawRectangle(new VisualBrush(foodRoot), null, new Rect(
                        food.Left - union.Left, food.Top - union.Top, foodRoot.ActualWidth, foodRoot.ActualHeight));
                }
            }

            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            await using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }
            viewModel.Log($"投喂截图已保存：{path}（{width}×{height}）");
        }
        catch (Exception ex)
        {
            viewModel.Log("投喂截图失败：" + ex.Message);
        }
        finally
        {
            await Task.Delay(200);
            Application.Current?.Shutdown();
        }
    }

    // ---------- 语音试听对比：YLT_LIVE2D_TTS_AUDITION=<folder|1> ----------
    //
    // 用法：设 YLT_LIVE2D_TTS_AUDITION=1（或给一个文件夹）后启动程序（配合 YLT_SHOT_TOOL=live2d 打开本页），
    // 会把「4 个音色 × 6 条台词」的语气化对比 MP3 合成到 Data\live2d\voice-auditions（或指定目录），
    // 并写一个 index.md（Markdown 表格）+ audition.m3u 播放列表。
    // 加 YLT_LIVE2D_TTS_AUDITION_EXIT=1 时生成完自动退出（自动化验收用）。

    private void TryBeginTtsAudition()
    {
        if (_ttsAuditionApplied) return;
        var spec = Environment.GetEnvironmentVariable("YLT_LIVE2D_TTS_AUDITION")?.Trim();
        if (string.IsNullOrWhiteSpace(spec)) return;
        if (_viewModel is null) return;
        _ttsAuditionApplied = true;

        string folder;
        if (spec is "1" or "on" or "true")
        {
            folder = Path.Combine(AppContext.BaseDirectory, "Data", "live2d", "voice-auditions");
        }
        else
        {
            folder = Path.IsPathRooted(spec) ? spec : Path.Combine(AppContext.BaseDirectory, spec);
        }

        _ = RunTtsAuditionAsync(folder);
    }

    private async Task RunTtsAuditionAsync(string folder)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;

        var ok = 0;
        try
        {
            Directory.CreateDirectory(folder);
            var samples = SpeechToneCatalog.BuildAuditionSamples();
            var rows = new List<string>();
            var playlist = new List<string> { "#EXTM3U" };

            // 每个音色用一个独立 TtsService（走真实合成链路：分段韵律 + WAV 拼接），
            // 保存成 WAV 试听（不播放），这样听到的就是实际对话时的效果。
            var services = new Dictionary<string, TtsService>();
            try
            {
                var index = 0;
                foreach (var sample in samples)
                {
                    if (_shutdown) return;
                    index++;
                    var file = sample.Id + ".wav";
                    var path = Path.Combine(folder, file);
                    if (!services.TryGetValue(sample.VoiceShortName, out var tts))
                    {
                        tts = new TtsService { VoiceId = "edge:" + sample.VoiceShortName };
                        services[sample.VoiceShortName] = tts;
                    }

                    var utterance = await tts.SynthesizeAsync(sample.Text, sample.Tone, CancellationToken.None)
                        .ConfigureAwait(true);
                    string note;
                    if (utterance is null || utterance.WaveBytes.Length < 512)
                    {
                        note = "合成失败：" + (tts.LastError ?? "未知原因");
                    }
                    else
                    {
                        await File.WriteAllBytesAsync(path, utterance.WaveBytes);
                        ok++;
                        note = sample.IsBaseline ? "原始（无韵律调整）" : "分段韵律（实际对话效果）";
                        playlist.Add(path);
                    }

                    viewModel.Log($"[试听 {index}/{samples.Count}] {file}：{note}");
                    rows.Add("| " + file + " | " + sample.VoiceLabel + " | " + sample.Scene + " | " +
                             (sample.IsBaseline ? "（原始）" : "分段韵律") + " | " +
                             sample.Text + " | " + note + " |");
                }
            }
            finally
            {
                foreach (var tts in services.Values)
                {
                    try { tts.Dispose(); } catch { /* 忽略 */ }
                }
            }

            var markdown = "# 大肥鱼语音试听对比（A：Edge 韵律化 / 情感风格实测）\n\n"
                           + "> 同一批台词在不同音色 / 语气下的对比。直接双击 MP3 听；或双击 `audition.m3u` 整列表播放。\n"
                           + "> **重要实测结论**：Edge 的朗读接口不接受 `mstts:express-as` 情感风格（24 个风格样本全部自动回退），\n"
                           + "> 所以下面听到的是**纯韵律版**（语速 / 音调 / 音量 / 「呀！」重音 / 省略号停顿），也就是不换引擎时能达到的效果。\n"
                           + "> 想要真正的「演技」需要换 Azure 官方（同样音色、支持风格）或商用情感 TTS（路线 B/C）。\n\n"
                           + "| 文件 | 音色 | 场景 | 风格/强度 | 台词 | 结果 |\n| --- | --- | --- | --- | --- | --- |\n"
                           + string.Join("\n", rows) + "\n\n"
                           + "**重点对比**：`pinch`（呀！+ 停顿 + 后半句放轻）是否够「激烈」；`wait`（原始）vs `wait_affection`（慢一点、停顿多）差别是否明显；\n"
                           + "`hungry` / `tsundere` 是否自然；同一句换 `晓伊 / 晓晓 / 晓北 / 晓雨` 哪个更像你想要的软妹。\n";
            await File.WriteAllTextAsync(Path.Combine(folder, "index.md"), markdown);
            await File.WriteAllLinesAsync(Path.Combine(folder, "audition.m3u"), playlist);

            viewModel.Log($"语音试听生成完毕：{folder}（成功 {ok}/{samples.Count}）");
        }
        catch (Exception ex)
        {
            viewModel.Log("语音试听生成失败：" + ex.Message);
        }
        finally
        {
            if (Environment.GetEnvironmentVariable("YLT_LIVE2D_TTS_AUDITION_EXIT") is "1" or "on" or "true")
            {
                await Task.Delay(400);
                Application.Current?.Shutdown();
            }
        }
    }

    // ---------- 观察用户 / 逗你 截图验收：YLT_LIVE2D_OBSERVE_DEMO=<observe|tease> ----------
    //
    // 配合 YLT_LIVE2D_OBSERVE_SHOT=<png> 把桌宠窗口离屏渲染成 PNG（不抓桌面）后退出；
    // YLT_LIVE2D_OBSERVE_AFFECTION=<0~100> 设置演示用的好感度（默认 80，80+ 走 high 档）。
    // 例：YLT_LIVE2D_OBSERVE_DEMO=observe YLT_LIVE2D_OBSERVE_AFFECTION=92 YLT_LIVE2D_OBSERVE_SHOT=shots/observe.png

    private void TryBeginObservationDemo()
    {
        if (_observationDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_OBSERVE_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null) return;
        _observationDemoApplied = true;
        _ = RunObservationDemoAsync(raw);
    }

    private async Task RunObservationDemoAsync(string raw)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;
        try
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 20_000 && _runtime is not { IsLoaded: true }) await Task.Delay(100);
            var runtime = _runtime;
            if (runtime is not { IsLoaded: true })
            {
                viewModel.Log("观察演示：模型没加载出来");
                return;
            }

            var affectionRaw = Environment.GetEnvironmentVariable("YLT_LIVE2D_OBSERVE_AFFECTION")?.Trim();
            if (double.TryParse(affectionRaw, System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out var affection))
            {
                SetAiAffection(Math.Clamp(affection, 0, 100));
            }

            var shotPath = Environment.GetEnvironmentVariable("YLT_LIVE2D_OBSERVE_SHOT")?.Trim() ?? "";
            if (shotPath.Length > 0)
            {
                try { if (!IsPetVisible) ShowPet(); } catch { /* 忽略 */ }
                await Task.Delay(600);
                UpdateAiChatWindowPosition();
            }

            var kind = raw.Trim().ToLowerInvariant() is "tease" or "逗你" or "逗"
                ? ObservationScenarios.KindTease
                : ObservationScenarios.KindObserve;
            var faceOverride = Environment.GetEnvironmentVariable("YLT_LIVE2D_OBSERVE_FACE")?.Trim();
            TriggerObservationScenario(kind, speak: false, faceOverride);
            await Task.Delay(900);

            if (shotPath.Length > 0)
            {
                await CaptureInteractionShotAsync(shotPath, viewModel);
                viewModel.Log($"观察演示截图已保存：{shotPath}（{kind}，好感 {_aiChat?.Affection.Value ?? 50:0}）");
            }

            await Task.Delay(250);
            if (shotPath.Length > 0) Application.Current?.Shutdown();
        }
        catch (Exception ex)
        {
            viewModel.Log("观察演示失败：" + ex.Message);
        }
    }

    // ---------- 摇尾巴截图验收：YLT_LIVE2D_TAIL_WAG_DEMO=1（+ _SHOT=<png>） ----------

    private void TryBeginTailWagDemo()
    {
        if (_tailWagDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_TAIL_WAG_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null) return;
        _tailWagDemoApplied = true;
        _ = RunTailWagDemoAsync(raw);
    }

    private async Task RunTailWagDemoAsync(string raw)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;
        try
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 20_000 && _runtime is not { IsLoaded: true }) await Task.Delay(100);
            var runtime = _runtime;
            if (runtime is not { IsLoaded: true })
            {
                viewModel.Log("摇尾巴演示：模型没加载出来");
                return;
            }

            var shotPath = Environment.GetEnvironmentVariable("YLT_LIVE2D_TAIL_WAG_SHOT")?.Trim() ?? "";
            if (shotPath.Length > 0)
            {
                try { if (!IsPetVisible) ShowPet(); } catch { /* 忽略 */ }
                await Task.Delay(600);
                UpdateAiChatWindowPosition();
            }

            runtime.StartTailWag(5.0, 12.0);
            await Task.Delay(900);
            var tracePath = Environment.GetEnvironmentVariable("YLT_LIVE2D_TAIL_WAG_TRACE")?.Trim() ?? "";
            if (tracePath.Length > 0)
            {
                try
                {
                    var text = "tailVisible=" + runtime.IsTailVisible +
                               " wagging=" + runtime.IsTailWagging +
                               " tailAngles=" + runtime.TailWagDebugText;
                    await File.WriteAllTextAsync(tracePath, text);
                    viewModel.Log("摇尾巴演示 trace：" + text);
                }
                catch (Exception ex)
                {
                    viewModel.Log("摇尾巴 trace 写入失败：" + ex.Message);
                }
            }

            if (shotPath.Length > 0)
            {
                await CaptureInteractionShotAsync(shotPath, viewModel);
                viewModel.Log($"摇尾巴演示截图已保存：{shotPath}");
                await Task.Delay(250);
                Application.Current?.Shutdown();
            }
        }
        catch (Exception ex)
        {
            viewModel.Log("摇尾巴演示失败：" + ex.Message);
        }
    }

    // ---------- 戳脸彩蛋截图验收：YLT_LIVE2D_POKE_DEMO=1（+ _SHOT=<png>） ----------

    private void TryBeginPokeDemo()
    {
        if (_pokeDemoApplied) return;
        var raw = Environment.GetEnvironmentVariable("YLT_LIVE2D_POKE_DEMO")?.Trim();
        if (string.IsNullOrEmpty(raw)) return;
        if (_viewModel is null) return;
        _pokeDemoApplied = true;
        _ = RunPokeDemoAsync(raw);
    }

    private async Task RunPokeDemoAsync(string raw)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;
        try
        {
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 20_000 && _runtime is not { IsLoaded: true }) await Task.Delay(100);
            var runtime = _runtime;
            if (runtime is not { IsLoaded: true })
            {
                viewModel.Log("戳脸彩蛋演示：模型没加载出来");
                return;
            }

            var shotPath = Environment.GetEnvironmentVariable("YLT_LIVE2D_POKE_SHOT")?.Trim() ?? "";
            if (shotPath.Length > 0)
            {
                try { if (!IsPetVisible) ShowPet(); } catch { /* 忽略 */ }
                await Task.Delay(600);
                UpdateAiChatWindowPosition();
            }

            ApplyTemporaryInteractionExpression(PokeReaction.ExpressionName, 8);
            runtime.StartPokeReaction(8);
            await Task.Delay(800);
            if (shotPath.Length > 0)
            {
                await CaptureInteractionShotAsync(shotPath, viewModel);
                viewModel.Log($"戳脸彩蛋演示截图已保存：{shotPath}");
                await Task.Delay(250);
                Application.Current?.Shutdown();
            }
        }
        catch (Exception ex)
        {
            viewModel.Log("戳脸彩蛋演示失败：" + ex.Message);
        }
    }

    // ===================== 页面生命周期 =====================

    /// <summary>取（或创建）工具页 ViewModel（整个进程只建一次，页面重开复用）。</summary>
}
