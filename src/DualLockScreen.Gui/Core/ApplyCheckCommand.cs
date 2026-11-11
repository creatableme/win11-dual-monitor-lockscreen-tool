using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DualLockScreen.Core;

/// <summary>
/// 无界面自检：业务回归 + 提权入口边界 + 结果丢失时的状态判定。
/// 全部写入 --config-root 指定的临时目录；生产提权入口只做"拒绝"方向的验证，
/// 每次调用前后都比对真实 VoidVolker 配置的 SHA-256，确认没有被碰到。
/// </summary>
internal static class ApplyCheckCommand
{
    private static readonly JsonSerializerOptions ReportOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static int Run(CliOptions options)
    {
        var checks = new JsonArray();
        var report = new JsonObject();

        int Finish(bool ok, string summary)
        {
            report["ok"] = ok;
            report["summary"] = summary;
            report["checks"] = checks;
            string json = report.ToJsonString(ReportOptions);
            if (!string.IsNullOrWhiteSpace(options.ResultPath))
            {
                string? dir = Path.GetDirectoryName(Path.GetFullPath(options.ResultPath));
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                File.WriteAllText(options.ResultPath, json);
            }
            Console.WriteLine();
            Console.WriteLine(json);
            return ok ? 0 : 1;
        }

        string HashOf(string path) => File.Exists(path) ? Hashing.Sha256File(path) : "(missing)";

        void Add(string name, bool pass, string detail, JsonObject? extra = null)
        {
            var item = new JsonObject
            {
                ["name"] = name,
                ["pass"] = pass,
                ["detail"] = detail,
            };
            if (extra is not null)
            {
                item["evidence"] = extra;
            }
            checks.Add(item);
        }

        if (string.IsNullOrWhiteSpace(options.ConfigRoot))
        {
            return Finish(false, "缺少 --config-root：自检会写配置，必须显式指定临时目录。");
        }
        if (string.IsNullOrWhiteSpace(options.ImagePath) || !File.Exists(options.ImagePath))
        {
            return Finish(false, "缺少 --image 或图片不存在。");
        }

        var context = new ConfigContext(options.ConfigRoot);
        var service = new ApplyService(context);
        var displays = DisplayLayout.Load();
        var (primary, secondary, secondaries) = DisplayLayout.Split(displays);

        report["image"] = Path.GetFullPath(options.ImagePath);
        report["displays"] = new JsonArray(displays.Select(d => (JsonNode)new JsonObject
        {
            ["device"] = d.DeviceName,
            ["name"] = d.FriendlyName,
            ["primary"] = d.IsPrimary,
            ["width"] = d.Width,
            ["height"] = d.Height,
        }).ToArray());

        if (secondary is null && !string.IsNullOrWhiteSpace(options.SecondarySize))
        {
            if (!TryParseSize(options.SecondarySize, out int width, out int height))
            {
                return Finish(false, "--secondary 格式应为 宽x高，例如 2560x1600。");
            }
            secondary = new DisplayInfo
            {
                DeviceName = @"\\.\DISPLAY9",
                FriendlyName = "模拟副屏",
                IsPrimary = false,
                Bounds = new Rectangle(0, 0, width, height),
                Index = 1,
            };
            secondaries = new[] { secondary };
            report["secondarySimulated"] = true;
        }

        if (secondary is null)
        {
            return Finish(false, "未检测到副屏，且未提供 --secondary 模拟尺寸。");
        }

        report["secondary"] = new JsonObject
        {
            ["device"] = secondary.DeviceName,
            ["width"] = secondary.Width,
            ["height"] = secondary.Height,
        };

        SeedStubConfigs(context);

        ApplyPlan? planA = service.BuildPlan(options.ImagePath, secondary);
        if (planA is null)
        {
            return Finish(false, "无法读取源图片。");
        }

        string imageBPath = Path.Combine(Path.GetFullPath(options.ConfigRoot), "image-b.png");
        CreateImageB(imageBPath);
        ApplyPlan? planB = service.BuildPlan(imageBPath, secondary);
        if (planB is null)
        {
            return Finish(false, "无法生成第二张测试图片。");
        }

        report["imageB"] = imageBPath;
        report["source"] = new JsonObject { ["width"] = planA.SourceWidth, ["height"] = planA.SourceHeight };
        Rectangle cover = WallpaperFit.ComputeCoverRect(planA.SourceWidth, planA.SourceHeight, secondary.Width, secondary.Height);
        report["coverRect"] = new JsonObject
        {
            ["x"] = cover.X,
            ["y"] = cover.Y,
            ["width"] = cover.Width,
            ["height"] = cover.Height,
            ["scale"] = Math.Round(Math.Max((double)secondary.Width / planA.SourceWidth, (double)secondary.Height / planA.SourceHeight), 6),
        };

        string microPath = context.MicrozelloConfigPath;
        string voidPath = context.VoidVolkerConfigPath;

        string microBefore = JsonConfigDocument.ReadRaw(microPath) ?? string.Empty;
        string voidBefore = JsonConfigDocument.ReadRaw(voidPath) ?? string.Empty;

        // 1. 取消：不写任何文件
        ApplyOutcome cancel = service.Apply(planA, _ => false);
        bool cancelUnchanged = RawEquals(microPath, microBefore) && RawEquals(voidPath, voidBefore);
        Add("取消时保留原配置", cancel.Cancelled && cancelUnchanged,
            cancelUnchanged ? "两处配置文件内容未变化" : "配置文件被改动");

        // 2. 成功：生成裁切图 + 写入两处配置
        ApplyOutcome success = service.Apply(planA, _ => true);
        bool fittedAOk = false;
        string fittedADetail = "未生成";
        if (File.Exists(planA.FittedPath))
        {
            using var fitted = WallpaperFit.LoadUnlocked(planA.FittedPath);
            fittedAOk = fitted.Width == secondary.Width && fitted.Height == secondary.Height;
            fittedADetail = $"{Path.GetFileName(planA.FittedPath)} = {fitted.Width}×{fitted.Height}";
        }
        Add("应用成功并生成副屏裁切图", success.Success && fittedAOk, fittedADetail);

        bool microWritten = MicrozelloConfig.Verify(microPath, secondary, planA.SourceImagePath, out string microDetail);
        bool voidWritten = VoidVolkerConfig.Verify(voidPath, planA.FittedPath, out string voidDetail);
        Add("Microzello 配置写入原图路径", microWritten, microDetail);
        Add("VoidVolker 配置写入裁切副本路径", voidWritten, voidDetail);

        string microAfterA = JsonConfigDocument.ReadRaw(microPath) ?? string.Empty;
        string voidAfterA = JsonConfigDocument.ReadRaw(voidPath) ?? string.Empty;
        Add("保留上游其它字段（RunAtStartup / screens）",
            microAfterA.Contains("RunAtStartup", StringComparison.Ordinal) && voidAfterA.Contains("\"screens\"", StringComparison.Ordinal),
            "Microzello 含 RunAtStartup，VoidVolker 含 screens 数组");

        string shaA = File.Exists(planA.FittedPath) ? Hashing.Sha256File(planA.FittedPath) : "(missing)";
        report["artifacts"] = new JsonObject
        {
            ["fittedA"] = planA.FittedPath,
            ["fittedB"] = planB.FittedPath,
            ["sha256FittedA"] = shaA,
        };

        // 3. 幂等：再应用同一张图。目标已是期望状态，应判成功，且不重写裁切图、不改配置。
        var voidFile = new FileInfo(voidPath);
        DateTime fittedWriteTime = File.GetLastWriteTimeUtc(planA.FittedPath);
        ApplyOutcome repeat = service.Apply(planA, _ => true);
        bool fittedUntouched = File.Exists(planA.FittedPath)
                               && string.Equals(Hashing.Sha256File(planA.FittedPath), shaA, StringComparison.OrdinalIgnoreCase)
                               && File.GetLastWriteTimeUtc(planA.FittedPath) == fittedWriteTime;
        bool configsStable = RawEquals(microPath, microAfterA) && RawEquals(voidPath, voidAfterA);
        Add("重复应用同一张图（幂等，不重写裁切图）",
            repeat.Success && fittedUntouched && configsStable,
            $"成功={(repeat.Success ? "是" : "否")}，裁切图未被重写={(fittedUntouched ? "是" : "否")}，配置未变={(configsStable ? "是" : "否")}");

        // 4. 回归：A 已成功应用后换图 B，写入被拒不得覆盖 A 的裁切图，也不得改动 A 的配置
        ApplyOutcome regression;
        bool shaUnchanged;
        bool configsUnchanged;
        bool distinctFile;
        try
        {
            voidFile.IsReadOnly = true;
            regression = service.Apply(planB, _ => true);
            shaUnchanged = File.Exists(planA.FittedPath) && string.Equals(Hashing.Sha256File(planA.FittedPath), shaA, StringComparison.OrdinalIgnoreCase);
            configsUnchanged = RawEquals(microPath, microAfterA) && RawEquals(voidPath, voidAfterA);
            distinctFile = !string.Equals(planA.FittedPath, planB.FittedPath, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            voidFile.IsReadOnly = false;
        }

        Add("换图被拒时不覆盖旧裁切图（A→B 回归）",
            !regression.Success && shaUnchanged && configsUnchanged && distinctFile,
            regression.Success
                ? "换图竟然成功了，回归前提不成立"
                : $"失败=是，A 图 SHA 不变={(shaUnchanged ? "是" : "否")}，两份原配置一致={(configsUnchanged ? "是" : "否")}，B 使用独立文件名={(distinctFile ? "是" : "否")}",
            new JsonObject
            {
                ["sha256FittedAAfter"] = File.Exists(planA.FittedPath) ? Hashing.Sha256File(planA.FittedPath) : "(missing)",
                ["sha256FittedABefore"] = shaA,
                ["configsUnchanged"] = configsUnchanged,
                ["distinctFittedNames"] = distinctFile,
                ["summary"] = regression.Summary,
            });

        // 5. 回滚失败时必须点名具体文件
        string probeFile = Path.Combine(Path.GetFullPath(options.ConfigRoot), "rollback-probe.json");
        File.WriteAllText(probeFile, "{ \"marker\": \"original\" }");
        bool reported;
        string reportDetail;
        try
        {
            File.SetAttributes(probeFile, FileAttributes.ReadOnly);
            reported = !ConfigFiles.TryRestore(probeFile, "{ \"marker\": \"restored\" }", out string error);
            reportDetail = reported ? "恢复失败并被记录：" + error : "恢复竟然成功了，无法验证该分支";
        }
        finally
        {
            File.SetAttributes(probeFile, FileAttributes.Normal);
            try
            {
                File.Delete(probeFile);
            }
            catch
            {
                // 忽略清理失败。
            }
        }
        Add("回滚失败会点名未恢复的文件", reported, reportDetail);

        // 6. 生产提权入口的边界：真实配置全程只读，前后比对 SHA-256
        string realConfig = ConfigContext.ProductionVoidVolkerConfigPath;
        string realHashBefore = HashOf(realConfig);
        string fittedRoot = ConfigContext.ProductionFittedDirectory;

        int exitConfigRoot = ElevatedConfigWriter.Run(planA.FittedPath, options.ConfigRoot);
        bool realUnchangedAfterConfigRoot = string.Equals(HashOf(realConfig), realHashBefore, StringComparison.OrdinalIgnoreCase);
        Add("提权入口拒绝测试目录（--config-root）",
            exitConfigRoot == ElevatedConfigWriter.ExitRejectedConfigRoot && realUnchangedAfterConfigRoot,
            $"退出码={exitConfigRoot}（期望 {ElevatedConfigWriter.ExitRejectedConfigRoot}），真实配置未变={(realUnchangedAfterConfigRoot ? "是" : "否")}");

        int exitOutside = ElevatedConfigWriter.Run(planA.FittedPath, null);
        bool realUnchangedAfterOutside = string.Equals(HashOf(realConfig), realHashBefore, StringComparison.OrdinalIgnoreCase);
        Add("提权入口拒绝固定输出目录以外的路径",
            exitOutside == ElevatedConfigWriter.ExitRejectedRequest && realUnchangedAfterOutside,
            $"退出码={exitOutside}（期望 {ElevatedConfigWriter.ExitRejectedRequest}），测试图位于 {Path.GetDirectoryName(planA.FittedPath)}");

        string wrongExtension = Path.Combine(fittedRoot, "not-a-crop.jpg");
        string missingPng = Path.Combine(fittedRoot, "not-exists-" + Guid.NewGuid().ToString("N") + ".png");
        string fakePng = Path.Combine(fittedRoot, "invalid-signature-" + Guid.NewGuid().ToString("N") + ".png");
        int exitExt;
        int exitMissing;
        int exitFake;
        try
        {
            // 在自家输出目录里放一个"扩展名是 png、内容不是 png"的文件，验证签名检查真的生效。
            Directory.CreateDirectory(fittedRoot);
            File.WriteAllText(fakePng, "not a png");
            exitExt = ElevatedConfigWriter.Run(wrongExtension, null);
            exitMissing = ElevatedConfigWriter.Run(missingPng, null);
            exitFake = ElevatedConfigWriter.Run(fakePng, null);
        }
        finally
        {
            try
            {
                if (File.Exists(fakePng))
                {
                    File.Delete(fakePng);
                }
            }
            catch
            {
                // 清理失败不影响结论。
            }
        }

        bool realUnchangedAfterShapes = string.Equals(HashOf(realConfig), realHashBefore, StringComparison.OrdinalIgnoreCase);
        Add("提权入口拒绝非 PNG、缺失文件与伪造 PNG",
            exitExt == ElevatedConfigWriter.ExitRejectedRequest
            && exitMissing == ElevatedConfigWriter.ExitRejectedRequest
            && exitFake == ElevatedConfigWriter.ExitRejectedRequest
            && realUnchangedAfterShapes,
            $"非 PNG={exitExt}，缺失={exitMissing}，伪造签名={exitFake}（都期望 {ElevatedConfigWriter.ExitRejectedRequest}）");

        // 7. 提权端只改两个字段，其余字段（含未知字段）原样保留
        string richConfig =
            """
            {
              "locale": "ru-RU",
              "wallpaper": "C:\\Old\\old.png",
              "wallpaperMode": "one",
              "screens": [
                { "id": "\\\\?\\DISPLAY#DEL40F6#5&2b0", "name": "DELL U2720Q", "wallpaper": "C:\\Old\\a.png" }
              ],
              "customField": { "keep": [1, 2, 3] }
            }
            """;
        string composed = VoidVolkerConfig.Compose(richConfig, @"C:\New\fitted-abc123.png");
        JsonObject originalNode = JsonConfigDocument.Parse(richConfig, "sample");
        JsonObject composedNode = JsonConfigDocument.Parse(composed, "composed");
        bool onlyTwoFieldsChanged =
            composedNode["wallpaper"]?.GetValue<string>() == @"C:\New\fitted-abc123.png"
            && composedNode["wallpaperMode"]?.GetValue<string>() == "one"
            && JsonNode.DeepEquals(composedNode["screens"], originalNode["screens"])
            && JsonNode.DeepEquals(composedNode["customField"], originalNode["customField"])
            && composedNode["locale"]?.GetValue<string>() == "ru-RU";
        Add("VoidVolker 更新只改 wallpaper 与 wallpaperMode", onlyTwoFieldsChanged,
            onlyTwoFieldsChanged ? "locale / screens / 未知字段均原样保留" : "存在其它字段被改动");

        // 8. 子进程结果丢失但配置已写入：主进程读回应识别为已生效
        string microBeforeLost = JsonConfigDocument.ReadRaw(microPath) ?? string.Empty;
        var lostButWritten = new ApplyService(context, new FakeElevationRunner(context, writeConfig: true), _ => true);
        ApplyOutcome lostWrittenOutcome = lostButWritten.Apply(planB, _ => true);
        bool voidPointsToB = VoidVolkerConfig.Verify(voidPath, planB.FittedPath, out _);
        bool microPointsToB = MicrozelloConfig.Verify(microPath, secondary, planB.SourceImagePath, out _);
        Add("子进程结果丢失但配置已写入 → 判定为已生效",
            lostWrittenOutcome.Success && voidPointsToB && microPointsToB,
            lostWrittenOutcome.Success
                ? "读回两份配置均符合预期，按成功处理并给出提醒"
                : "被误判为失败：" + lostWrittenOutcome.Summary,
            new JsonObject
            {
                ["warnings"] = new JsonArray(lostWrittenOutcome.Warnings.Select(w => (JsonNode)w).ToArray()),
                ["voidPointsToB"] = voidPointsToB,
                ["microPointsToB"] = microPointsToB,
            });

        // 9. 子进程结果丢失且配置未写入：应判定失败，并把 Microzello 回滚到本次写入前的内容
        string microBeforeLostRun = JsonConfigDocument.ReadRaw(microPath) ?? string.Empty;
        string voidBeforeLost = JsonConfigDocument.ReadRaw(voidPath) ?? string.Empty;
        var lostAndMissing = new ApplyService(context, new FakeElevationRunner(context, writeConfig: false), _ => true);
        ApplyOutcome lostMissingOutcome = lostAndMissing.Apply(planA, _ => true);
        bool rolledBackMicro = RawEquals(microPath, microBeforeLostRun);
        bool voidStillB = RawEquals(voidPath, voidBeforeLost);
        Add("子进程结果丢失且未写入 → 判定失败并回滚",
            !lostMissingOutcome.Success && !lostMissingOutcome.Cancelled && rolledBackMicro && voidStillB,
            lostMissingOutcome.Success
                ? "被误判为成功"
                : $"失败=是，Microzello 回滚={(rolledBackMicro ? "是" : "否")}，VoidVolker 保持原样={(voidStillB ? "是" : "否")}",
            new JsonObject
            {
                ["summary"] = lostMissingOutcome.Summary,
                ["notRestored"] = new JsonArray(lostMissingOutcome.NotRestored.Select(x => (JsonNode)x).ToArray()),
            });

        // 10. 拒绝授权：提示语必须跟着实际恢复结果走（成功说已恢复，失败说恢复未完成并点名）
        string microBeforeCancel = JsonConfigDocument.ReadRaw(microPath) ?? string.Empty;

        var plainCancelService = new ApplyService(context, new PlainCancelRunner(), _ => true);
        ApplyOutcome cancelClean = plainCancelService.Apply(planA, _ => true);
        bool cleanClaim = cancelClean.Cancelled
                          && cancelClean.NotRestored.Count == 0
                          && cancelClean.NeedsManualCheck.Count == 0
                          && cancelClean.Summary.Contains("已恢复到应用前", StringComparison.Ordinal);

        ApplyOutcome cancelLocked;
        bool microStillApplied;
        try
        {
            var cancelService = new ApplyService(context, new CancelAfterLockingMicroRunner(microPath), _ => true);
            cancelLocked = cancelService.Apply(planA, _ => true);
            microStillApplied = MicrozelloConfig.Verify(microPath, secondary, planA.SourceImagePath, out _);
        }
        finally
        {
            File.SetAttributes(microPath, FileAttributes.Normal);
            ConfigFiles.TryRestore(microPath, microBeforeCancel, out _);
        }

        bool namedNotRestored = cancelLocked.NotRestored.Any(p => p.Contains(microPath, StringComparison.OrdinalIgnoreCase));
        bool noFalseClaim = !cancelLocked.Summary.Contains("保持不变", StringComparison.Ordinal)
                            && cancelLocked.Summary.Contains("恢复未完成", StringComparison.Ordinal);
        Add("拒绝授权时按实际恢复结果给结论（成功/失败两条）",
            cleanClaim && cancelLocked.Cancelled && namedNotRestored && noFalseClaim && microStillApplied,
            $"恢复成功时称已恢复={(cleanClaim ? "是" : "否")}；"
            + $"恢复失败时点名未恢复={(namedNotRestored ? "是" : "否")}，不再声称保持不变={(noFalseClaim ? "是" : "否")}，"
            + $"Microzello 实际仍指向新图={(microStillApplied ? "是" : "否")}",
            new JsonObject
            {
                ["cleanSummary"] = cancelClean.Summary,
                ["cleanNotRestored"] = new JsonArray(cancelClean.NotRestored.Select(x => (JsonNode)x).ToArray()),
                ["failedSummary"] = cancelLocked.Summary,
                ["failedNotRestored"] = new JsonArray(cancelLocked.NotRestored.Select(x => (JsonNode)x).ToArray()),
            });

        // 11. 超时且未能确认结束：保留可能被引用的裁切图，标注状态待确认；子进程稍后写入后图片必须仍在
        string imageCPath = Path.Combine(Path.GetFullPath(options.ConfigRoot), "image-c.png");
        CreateTestImage(imageCPath, "IMAGE C", Color.FromArgb(24, 58, 118), Color.FromArgb(142, 92, 24));
        ApplyPlan? planC = service.BuildPlan(imageCPath, secondary);
        if (planC is null)
        {
            return Finish(false, "无法生成第三张测试图片。");
        }

        var timeoutService = new ApplyService(context, new TimeoutThenWriteRunner(context, 700), _ => true);
        ApplyOutcome timeoutOutcome = timeoutService.Apply(planC, _ => true);
        bool keptImage = File.Exists(planC.FittedPath);
        bool flaggedUnconfirmed = !timeoutOutcome.Success && !timeoutOutcome.Cancelled
                                  && timeoutOutcome.NeedsManualCheck.Any(p => p.Contains(voidPath, StringComparison.OrdinalIgnoreCase))
                                  && timeoutOutcome.Summary.Contains("待确认", StringComparison.Ordinal);

        Thread.Sleep(1500);
        bool lateWriteLanded = VoidVolkerConfig.Verify(voidPath, planC.FittedPath, out _);
        bool referencedImageExists = File.Exists(planC.FittedPath);

        Add("超时未确认结束时保留裁切图并标注状态待确认",
            keptImage && flaggedUnconfirmed && lateWriteLanded && referencedImageExists,
            $"未删图={(keptImage ? "是" : "否")}，标注待确认={(flaggedUnconfirmed ? "是" : "否")}，"
            + $"子进程迟到写入={(lateWriteLanded ? "已生效" : "未生效")}，被引用图片存在={(referencedImageExists ? "是" : "否")}",
            new JsonObject
            {
                ["summary"] = timeoutOutcome.Summary,
                ["needsManualCheck"] = new JsonArray(timeoutOutcome.NeedsManualCheck.Select(x => (JsonNode)x).ToArray()),
                ["fittedKept"] = keptImage,
                ["lateWriteLanded"] = lateWriteLanded,
                ["referencedImageExists"] = referencedImageExists,
            });

        bool allPassed = checks.All(c => (c as JsonObject)?["pass"]?.GetValue<bool>() == true);
        return Finish(allPassed, allPassed ? "全部检查通过" : "存在未通过的检查");
    }

    /// <summary>模拟提权子进程：可选择是否真的写入，并统一返回"结果丢失"。</summary>
    private sealed class FakeElevationRunner : IElevationRunner
    {
        private readonly ConfigContext _context;
        private readonly bool _writeConfig;

        public FakeElevationRunner(ConfigContext context, bool writeConfig)
        {
            _context = context;
            _writeConfig = writeConfig;
        }

        public ElevationResult Run(string wallpaperPath)
        {
            if (_writeConfig)
            {
                string raw = JsonConfigDocument.ReadRaw(_context.VoidVolkerConfigPath) ?? string.Empty;
                JsonConfigDocument.WriteAtomic(_context.VoidVolkerConfigPath, VoidVolkerConfig.Compose(raw, wallpaperPath));
            }

            return new ElevationResult(false, false, true, false, "模拟：提权子进程结果丢失");
        }
    }

    /// <summary>模拟"用户直接拒绝授权"，没有任何副作用。</summary>
    private sealed class PlainCancelRunner : IElevationRunner
    {
        public ElevationResult Run(string wallpaperPath) =>
            new(false, true, false, false, "模拟：用户拒绝了管理员授权");
    }

    /// <summary>模拟"用户拒绝授权时 Microzello 配置恰好不可写"，让回滚必然失败。</summary>
    private sealed class CancelAfterLockingMicroRunner : IElevationRunner
    {
        private readonly string _microPath;

        public CancelAfterLockingMicroRunner(string microPath) => _microPath = microPath;

        public ElevationResult Run(string wallpaperPath)
        {
            File.SetAttributes(_microPath, File.GetAttributes(_microPath) | FileAttributes.ReadOnly);
            return new ElevationResult(false, true, false, false, "模拟：用户拒绝了管理员授权");
        }
    }

    /// <summary>模拟"超时且未能终止"：立即返回状态未知，稍后才真正提交配置。</summary>
    private sealed class TimeoutThenWriteRunner : IElevationRunner
    {
        private readonly ConfigContext _context;
        private readonly int _delayMs;

        public TimeoutThenWriteRunner(ConfigContext context, int delayMs)
        {
            _context = context;
            _delayMs = delayMs;
        }

        public ElevationResult Run(string wallpaperPath)
        {
            string path = _context.VoidVolkerConfigPath;
            _ = Task.Run(async () =>
            {
                await Task.Delay(_delayMs).ConfigureAwait(false);
                string raw = JsonConfigDocument.ReadRaw(path) ?? string.Empty;
                JsonConfigDocument.WriteAtomic(path, VoidVolkerConfig.Compose(raw, wallpaperPath));
            });

            return new ElevationResult(false, false, true, true, "模拟：超时且未能确认结束");
        }
    }

    private static bool RawEquals(string path, string expected) =>
        string.Equals(JsonConfigDocument.ReadRaw(path) ?? string.Empty, expected, StringComparison.Ordinal);

    /// <summary>在临时目录生成第二张测试图（内容与示例图不同，用于验证"换图不覆盖"）。</summary>
    private static void CreateImageB(string path) =>
        CreateTestImage(path, "IMAGE B", Color.FromArgb(122, 44, 18), Color.FromArgb(16, 82, 64));

    private static void CreateTestImage(string path, string label, Color from, Color to)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var bitmap = new Bitmap(1920, 1080);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            using var brush = new LinearGradientBrush(new Rectangle(0, 0, 1920, 1080), from, to, 35f);
            graphics.FillRectangle(brush, 0, 0, 1920, 1080);
            using var font = new Font("Segoe UI", 120, FontStyle.Bold, GraphicsUnit.Pixel);
            graphics.DrawString(label, font, Brushes.WhiteSmoke, 140, 440);
        }
        bitmap.Save(path, ImageFormat.Png);
    }

    /// <summary>在临时目录里铺一份"假装已安装"的配置，验证流程而不碰系统配置。</summary>
    private static void SeedStubConfigs(ConfigContext context)
    {
        if (!File.Exists(context.MicrozelloConfigPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(context.MicrozelloConfigPath)!);
            File.WriteAllText(context.MicrozelloConfigPath,
                """
                {
                  "DefaultImagePath": "C:\\Temp\\previous-original.png",
                  "PerMonitorImages": {},
                  "RunAtStartup": true
                }
                """);
        }

        if (!File.Exists(context.VoidVolkerConfigPath))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(context.VoidVolkerConfigPath)!);
            File.WriteAllText(context.VoidVolkerConfigPath,
                """
                {
                  "wallpaper": "C:\\Temp\\previous-filled.png",
                  "wallpaperMode": "one",
                  "screens": []
                }
                """);
        }
    }

    private static bool TryParseSize(string text, out int width, out int height)
    {
        width = 0;
        height = 0;
        string[] parts = text.ToLowerInvariant().Split('x', '×', '*');
        return parts.Length == 2
               && int.TryParse(parts[0].Trim(), out width)
               && int.TryParse(parts[1].Trim(), out height)
               && width > 0
               && height > 0;
    }
}
