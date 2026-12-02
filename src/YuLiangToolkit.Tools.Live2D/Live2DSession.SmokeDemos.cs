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
    private void TryBeginActionDemo()
    {
        if (_actionDemoApplied) return;
        var runtime = _runtime;
        if (runtime?.IsLoaded != true) return;

        var gesture = Environment.GetEnvironmentVariable("YLT_LIVE2D_GESTURE_DEMO")?.Trim();
        var performance = Environment.GetEnvironmentVariable("YLT_LIVE2D_PERFORMANCE_DEMO")?.Trim();
        var dance = Environment.GetEnvironmentVariable("YLT_LIVE2D_DANCE_DEMO")?.Trim();
        if (string.IsNullOrEmpty(gesture) && string.IsNullOrEmpty(performance) && string.IsNullOrEmpty(dance)) return;

        _actionDemoApplied = true;
        try
        {
            if (!string.IsNullOrEmpty(gesture))
            {
                runtime.PlayGesture(gesture);
                _viewModel?.Log("截图模式：播放手势 " + gesture);
                _viewModel?.SetStatus("截图模式：手势 " + gesture);
            }
            if (!string.IsNullOrEmpty(performance))
            {
                runtime.PlayPerformance(performance);
                _viewModel?.Log("截图模式：播放表演 " + performance);
                _viewModel?.SetStatus("截图模式：表演 " + performance);
            }
            if (!string.IsNullOrEmpty(dance))
            {
                runtime.StartDance(dance, Math.Clamp(_viewModel?.DanceSpeed ?? 1.0, 0.5, 2.0));
                _viewModel?.Log("截图模式：开始跳舞 " + dance);
                _viewModel?.SetStatus("截图模式：跳舞 " + dance);
            }
        }
        catch (Exception ex)
        {
            _viewModel?.Log("截图模式动作演示失败：" + ex.Message);
        }
    }

    /// <summary>调试钩子：<c>YLT_LIVE2D_SPEECH_SELFTEST=1</c>（+ <c>_EXIT=1</c>）合成并播放固定台词，
    /// 采样 IsSpeaking / MouthOpen 写 <c>Data\live2d\speech-selftest.log</c>（只写数字，不保存音频）。</summary>
    private void TryBeginSpeechSelfTest()
    {
        if (_speechSelfTestStarted) return;
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_SPEECH_SELFTEST") is not ("1" or "on" or "true")) return;
        if (_viewModel is null || !IsPageOrPetVisible) return;
        _speechSelfTestStarted = true;
        _ = RunSpeechSelfTestAsync();
    }

    private async Task RunSpeechSelfTestAsync()
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;

        var lines = new List<string>();
        void Line(string text)
        {
            lines.Add(text);
            viewModel.Log("[语音自测] " + text);
        }

        var exitAfter = Environment.GetEnvironmentVariable("YLT_LIVE2D_SPEECH_SELFTEST_EXIT") is "1" or "on" or "true";
        var tts = EnsureSpeech();
        if (tts is null)
        {
            Line("FAIL 语音初始化失败：" + viewModel.SpeechVoiceError);
        }
        else
        {
            ApplySpeechSettings();
            var onlineCount = TtsService.GetVoices().Count(v => v.Id.StartsWith("edge:", StringComparison.Ordinal));
            var localCount = TtsService.GetVoices().Count(v => v.Id.StartsWith("win:", StringComparison.Ordinal));
            Line($"OK 语音服务已初始化：VoiceId={(string.IsNullOrWhiteSpace(tts.VoiceId) ? "（自动：晓伊 · 少女音）" : tts.VoiceId)}，" +
                 $"Rate={tts.Rate:0.00} Pitch={tts.PitchPercent:0} Volume={tts.Volume:0.00}；可用语音 在线 {onlineCount} + 本地 {localCount}");

            var callbackAtMs = -1L;
            var playWatch = Stopwatch.StartNew();
            var spoken = await tts.SpeakAsync("你好呀，我是大肥鱼，今天也要开心喔。",
                () => callbackAtMs = playWatch.ElapsedMilliseconds);
            if (!spoken)
            {
                Line("FAIL 说话失败：" + (tts.LastError ?? "未知原因"));
            }
            else
            {
                Line($"OK 引擎={tts.LastEngine}；播放开始回调={callbackAtMs}ms（生产路径在同一回调里显示气泡 + 开始口型，三者同步）");
                Line("OK SpeakAsync 返回成功，开始采样 6 秒（只写数字，不保存音频）");
                var speakingSamples = 0;
                var total = 0;
                var maxMouth = 0.0;
                var sumMouth = 0.0;
                var mouthSamples = 0;
                var firstSpeakAt = -1.0;
                var lastSpeakAt = -1.0;
                var watch = Stopwatch.StartNew();
                while (watch.ElapsedMilliseconds < 6000)
                {
                    await Task.Delay(100);
                    total++;
                    var speaking = IsSpeaking;
                    var mouth = SpeechMouthOpen;
                    if (speaking)
                    {
                        speakingSamples++;
                        if (firstSpeakAt < 0) firstSpeakAt = watch.Elapsed.TotalSeconds;
                        lastSpeakAt = watch.Elapsed.TotalSeconds;
                    }
                    if (mouth > 0.0001)
                    {
                        mouthSamples++;
                        sumMouth += mouth;
                        if (mouth > maxMouth) maxMouth = mouth;
                    }
                    if (!speaking && watch.ElapsedMilliseconds > 1200 && firstSpeakAt >= 0) break;
                }

                Line($"OK 采样 {total} 次：IsSpeaking 占比 {speakingSamples * 100.0 / Math.Max(1, total):0.0}% " +
                     $"(首次 {firstSpeakAt:0.0}s，最后 {lastSpeakAt:0.0}s)");
                Line($"OK 嘴型：非零比例 {mouthSamples * 100.0 / Math.Max(1, total):0.0}%，" +
                     $"平均 {(mouthSamples > 0 ? sumMouth / mouthSamples : 0):0.000}，最大 {maxMouth:0.000}");
                Line($"OK 说话文本={tts.LastSpokenText}");
                Line($"OK LastError={(string.IsNullOrWhiteSpace(tts.LastError) ? "无" : tts.LastError)}");
                Line("OK 隐私：默认微软 Edge 在线神经网络语音（只发送要说的文本，不上传桌面/音频、不录音、不保存音频）；" +
                     "离线可在语音列表选「本地」语音");
            }
        }

        var report = string.Join(Environment.NewLine, lines) + Environment.NewLine;
        try { viewModel.Storage.WriteText("speech-selftest.log", report); }
        catch (Exception ex) { viewModel.Log("语音自测日志写入失败：" + ex.Message); }
        RaiseSpeechStateChanged();

        if (exitAfter)
        {
            await Task.Delay(400);
            Application.Current?.Shutdown();
        }
    }

    /// <summary>调试钩子：<c>YLT_LIVE2D_BUBBLE_SHOT=&lt;png&gt;</c> 截「桌宠 + 头顶气泡」合成图
    /// （离屏合成两张位图，不抓桌面，避免截到用户其它窗口）。</summary>
    private void TryBeginBubbleShot()
    {
        if (_bubbleShotApplied) return;
        var path = Environment.GetEnvironmentVariable("YLT_LIVE2D_BUBBLE_SHOT")?.Trim();
        if (string.IsNullOrEmpty(path)) return;
        if (_viewModel is null || _runtime?.IsLoaded != true) return;

        _bubbleShotApplied = true;
        _bubbleShotPath = path;
        _ = RunBubbleShotAsync(path);
    }

    private async Task RunBubbleShotAsync(string path)
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;

        try
        {
            ShowPet();
            await Task.Delay(500);
            SpeakText("你好呀～今天也要开心喔！");

            // 在线语音要先合成（约 1~3 秒），等「真正开始播放」后再截，保证气泡已经显示出来
            var waitSpeech = Stopwatch.StartNew();
            while (waitSpeech.ElapsedMilliseconds < 12_000 && !IsSpeaking)
            {
                await Task.Delay(100);
            }
            await Task.Delay(900);

            var pet = _pet;
            var bubble = _bubble;
            if (pet is null) { viewModel.Log("气泡截图：桌宠没打开"); return; }

            var petBitmap = pet.RenderWindowBitmap();
            var bubbleBitmap = bubble?.RenderBubbleBitmap();

            var bubbleWidth = bubbleBitmap?.PixelWidth ?? 0;
            var bubbleHeight = bubbleBitmap?.PixelHeight ?? 0;
            var width = Math.Max(petBitmap.PixelWidth, bubbleWidth);
            var height = petBitmap.PixelHeight + bubbleHeight + 8;

            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1E, 0x1F, 0x24)),
                    null, new Rect(0, 0, width, height));
                if (bubbleBitmap is not null)
                {
                    dc.DrawImage(bubbleBitmap,
                        new Rect((width - bubbleWidth) / 2.0, 0, bubbleWidth, bubbleHeight));
                }
                dc.DrawImage(petBitmap,
                    new Rect((width - petBitmap.PixelWidth) / 2.0, bubbleHeight + 8, petBitmap.PixelWidth, petBitmap.PixelHeight));
            }

            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(width, height, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(visual);

            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            await using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            viewModel.Log($"气泡截图已保存：{path}（气泡 {bubbleWidth}×{bubbleHeight}，桌宠 {petBitmap.PixelWidth}×{petBitmap.PixelHeight}）");
        }
        catch (Exception ex)
        {
            viewModel.Log("气泡截图失败：" + ex.Message);
        }
        finally
        {
            await Task.Delay(200);
            Application.Current?.Shutdown();
        }
    }

    // ===================== 开发调试：动捕链路自测 =====================

    /// <summary>
    /// 开发调试（<c>YLT_LIVE2D_MOCAP_SELFTEST=1</c>）：页面打开后自动挑内置摄像头开动捕、跑 6 秒，
    /// 把「枚举 / 启动 / FPS / 帧尺寸 / 处理耗时 / 有脸次数 / 预览次数 / 停止」逐项写成
    /// <c>Data\live2d\mocap-selftest.log</c>（只写数字和设备名，<b>不写摄像头画面</b>）。
    /// 加 <c>YLT_LIVE2D_MOCAP_SELFTEST_EXIT=1</c> 时写完后退出程序（自动验收用）。
    /// </summary>
    private void TryBeginMocapSelfTest()
    {
        if (_mocapSelfTestStarted) return;
        if (Environment.GetEnvironmentVariable("YLT_LIVE2D_MOCAP_SELFTEST") is not ("1" or "on" or "true")) return;
        if (_viewModel is null || !IsPageOrPetVisible) return;
        _mocapSelfTestStarted = true;
        _ = RunMocapSelfTestAsync();
    }

    private async Task RunMocapSelfTestAsync()
    {
        var viewModel = _viewModel;
        if (viewModel is null) return;

        var lines = new List<string>();
        void Line(string text)
        {
            lines.Add(text);
            viewModel.Log("[动捕自测] " + text);
        }

        var exitAfter = Environment.GetEnvironmentVariable("YLT_LIVE2D_MOCAP_SELFTEST_EXIT") is "1" or "on" or "true";
        var cfg = viewModel.Cfg;
        var originalEnabled = cfg.MocapEnabled;

        try
        {
            // ① 枚举摄像头
            var cameras = await MocapCameraSource.EnumerateCamerasAsync();
            Line(cameras.Count > 0
                ? $"OK 枚举摄像头：{cameras.Count} 个（{string.Join("、", cameras.Select(camera => camera.Name))}）"
                : "FAIL 枚举摄像头：0 个（检查设备管理器 / Windows 隐私设置是否允许桌面应用访问摄像头）");
            if (cameras.Count == 0) return;

            // ② 挑摄像头：优先内置 "HD User Facing"，尽量避开 DroidCam / 虚拟摄像头
            var chosen = Live2DViewModel.PickPreferredCamera(cameras) ?? cameras[0];
            cfg.MocapCameraId = chosen.Id;
            cfg.MocapCameraName = chosen.Name;
            cfg.MocapEnabled = true;
            cfg.MocapShowPreview = true;
            viewModel.RefreshAllBindings();
            _ = viewModel.EnsureCamerasLoadedAsync(force: true);
            ApplyRuntimeSettings();
            ApplyMocapSettings();

            // ③ 等启动（最多 12 秒；失败时 MocapStartError 有原因）
            var wait = Stopwatch.StartNew();
            while (wait.ElapsedMilliseconds < 12_000 && !IsMocapRunning && string.IsNullOrEmpty(MocapStartError))
            {
                await Task.Delay(100);
            }

            var source = _mocap;
            if (source is null || !source.IsRunning)
            {
                Line($"FAIL StartAsync：未运行（{MocapStartError}{(string.IsNullOrEmpty(MocapStartError) ? "超时" : "")}）");
                return;
            }

            Line($"OK StartAsync：{chosen.Name}；LastError={(source.LastError ?? "无")}");

            // ④ 采样 6 秒（只统计数字，不保存画面）。
            // 放在后台线程上用 Thread.Sleep 计时（不用 Task.Delay：UI/线程池忙时定时器续体会被拖延，
            // 之前实测 6 秒只跑出 7 次采样；独占线程的 Sleep 不受影响，能稳定 200ms 一次）。
            var sample = await Task.Run(() =>
            {
                var total = 0;
                var latestCount = 0;
                var faceCount = 0;
                var previewCount = 0;
                long previewB = 0, previewG = 0, previewR = 0;
                var previewColorSamples = 0;
                double maxFpsLocal = 0, maxProcessLocal = 0, maxDetectLocal = 0;
                var frameSizeLocal = (0, 0);
                var sampled = Stopwatch.StartNew();
                while (sampled.ElapsedMilliseconds < 6_000)
                {
                    Thread.Sleep(200);
                    total++;

                    var latest = source.Latest;
                    if (latest is not null) latestCount++;
                    if (latest?.HasFace == true) faceCount++;
                    var preview = source.LatestPreview;
                    if (preview is not null)
                    {
                        previewCount++;
                        // 颜色自检：稀疏采样算 RGB 均值（只算数字，不保存画面）。
                        // 修复后三通道应接近（灰调画面）；若把 YUV 当 BGRA 读会 G 明显偏高、B/R 偏低（历史「绿油油」bug）。
                        for (var i = 0; i + 3 < preview.Bgra.Length; i += 4 * 37)
                        {
                            previewB += preview.Bgra[i];
                            previewG += preview.Bgra[i + 1];
                            previewR += preview.Bgra[i + 2];
                            previewColorSamples++;
                        }
                    }

                    maxFpsLocal = Math.Max(maxFpsLocal, source.MeasuredFps);
                    var size = source.FrameSize;
                    if (size.Item1 > 0) frameSizeLocal = size;
                    maxProcessLocal = Math.Max(maxProcessLocal, source.LastProcessMilliseconds);
                    maxDetectLocal = Math.Max(maxDetectLocal, source.LastDetectMilliseconds);
                }

                return (total, latestCount, faceCount, previewCount,
                    maxFpsLocal, maxProcessLocal, maxDetectLocal, frameSizeLocal,
                    previewB, previewG, previewR, previewColorSamples);
            });

            var (total, latestCount, faceCount, previewCount, maxFps, maxProcessMs, maxDetectMs, frameSize,
                previewB, previewG, previewR, previewColorSamples) = sample;

            Line($"OK 6 秒采样 {total} 次：MeasuredFps 最大 {maxFps:0.0}；FrameSize {frameSize.Item1}×{frameSize.Item2}；" +
                 $"单帧处理耗时最大 {maxProcessMs:0.0} ms（其中人脸检测 {maxDetectMs:0.0} ms）");
            Line((latestCount > 0 ? "OK" : "FAIL") + $" Latest 非 null：{latestCount}/{total} 次");
            Line($"OK 人脸采样：{faceCount}/{total} 次（房间没人时 0 也正常，这条只验证检测管线在跑）");
            Line((previewCount > 0 ? "OK" : "FAIL") +
                 $" LatestPreview 非 null：{previewCount}/{total} 次（已启用预览，应该有）");
            if (previewColorSamples > 0)
            {
                var meanB = previewB / (double)previewColorSamples;
                var meanG = previewG / (double)previewColorSamples;
                var meanR = previewR / (double)previewColorSamples;
                // 灰调画面三通道应接近；早先「把 YUV 当 BGRA 读」的 bug 会让 G 远高于 B/R（画面发绿）。
                var colorBalanced = Math.Abs(meanG - (meanB + meanR) / 2) < 45;
                Line($"{(colorBalanced ? "OK" : "WARN")} 预览颜色：平均 B={meanB:0.0} G={meanG:0.0} R={meanR:0.0}（三通道接近 = 颜色正常；G 明显偏高 = 发绿错色）");
            }

            // ⑤ 停止
            var stopWatch = Stopwatch.StartNew();
            await source.StopAsync();
            stopWatch.Stop();
            Line((!source.IsRunning ? "OK" : "FAIL") +
                 $" StopAsync：耗时 {stopWatch.ElapsedMilliseconds} ms，IsRunning={source.IsRunning}");
        }
        catch (Exception ex)
        {
            Line("EXCEPTION " + ex.GetType().Name + "：" + ex.Message);
        }
        finally
        {
            // 恢复用户原来的配置（隐私：自测完不留下开着的摄像头）
            cfg.MocapEnabled = originalEnabled;
            ApplyRuntimeSettings();
            ApplyMocapSettings();
            viewModel.RefreshAllBindings();

            var report = string.Join(Environment.NewLine, lines) + Environment.NewLine;
            try { viewModel.Storage.WriteText("mocap-selftest.log", report); }
            catch (Exception ex) { viewModel.Log("动捕自测日志写入失败：" + ex.Message); }

            if (exitAfter)
            {
                await Task.Delay(400);
                Application.Current?.Shutdown();
            }
        }
    }

    // ===================== 桌宠窗口 =====================

    /// <summary>
    /// 桌宠还在的话，让它按最新配置重新注册快捷键（主页设置 → 快捷键汇总改完键后调）。
    /// <para>桌宠没开就什么都不做：配置已经写好了，下次开桌宠会读。</para>
    /// </summary>
}
