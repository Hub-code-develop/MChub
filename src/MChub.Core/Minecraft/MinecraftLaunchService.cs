using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Controls.Notifications;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Iridium.Download;
using Iridium.Models.Authentication;
using Iridium.Models.Download;
using Iridium.Java;
using Iridium.Models.Launch;
using Iridium.Models.Minecraft;
using Iridium.Models.Java;
using Iridium.Launch;
using Iridium.Minecraft;
using Iridium.Interfaces;
using MChub.Bedrock.Standard.Interface;
using MChub.Bedrock.Standard.Manifest;
using MChub.Core.Const;
using MChub.Core.Helpers;
using MChub.Core.Minecraft.Classes;
using MChub.Core.Minecraft.Graphics;
using MChub.Core.Minecraft.Instance.Java;
using MChub.Core.Minecraft.Services;
using MChub.Core.Module.Multiplayer;
using MChub.Core.Services;
using MChub.Core.Services.SystemResources;
using MChub.Localization;
using Tio.Avalonia.Standard.Modules.DiskIO;
using Tio.Avalonia.Standard.Modules.Tasks;
using Tio.Avalonia.Standard.Tab.Gateway;
using TioUi.Common.Classes;
using LoaderType = Iridium.Enums.LoaderType;
using MinecraftProcess = Iridium.Launch.MinecraftProcess;

namespace MChub.Core.Minecraft;

public static class MinecraftLaunchService
{
    public static Func<BedrockInstanceConfig, IBedrockLaunch>? DefaultBedrockLauncherFactory { get; set; }

    public static Action? OpenJavaDownloadPage { get; set; }

    public static Task LaunchAsync(MinecraftInstance instance, TopLevel? topLevel, MinecraftLaunchOptions options,
        RecentPlayTarget? target = null)
    {
        topLevel?.Notice(string.Format(CommonLanguageManager.Instance.launch_starting.CurrentValue(), instance.InstanceName));
        var launchCompleted = false;
        Process? process = null;
        var logSession = new MinecraftLogSession(instance);
        var processExit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ManagedTask? task = null;
        ManagedTask? verifyAccount = null;
        ManagedTask? selectJava = null;
        ManagedTask? buildArguments = null;
        ManagedTask? completeResources = null;
        ManagedTask? startGame = null;
        task = TaskManager.Instance.CreateTask(new TaskOptions
        {
            Name = string.Format(CommonLanguageManager.Instance.launch_taskName.CurrentValue(), GetEditionName(instance), instance.InstanceName),
            Description = CommonLanguageManager.Instance.launch_rootStarting.CurrentValue(),
            Progress = 0,
            Actions =
            [
                new TaskActionDefinition
                {
                    Name = CommonLanguageManager.Instance.launch_cancelLaunch.CurrentValue(),
                    Description = CommonLanguageManager.Instance.launch_cancelLaunchDescription.CurrentValue(),
                    IconKey = "Cancel",
                    ExecuteAsync = (managedTask, _) =>
                    {
                        managedTask.RequestCancellation();
                        return Task.CompletedTask;
                    },
                    CanExecute = managedTask => managedTask.CanBeCancelled,
                    IsVisible = managedTask => !launchCompleted && !managedTask.IsTerminal
                },
                new TaskActionDefinition
                {
                    Name = CommonLanguageManager.Instance.launch_killProcess.CurrentValue(),
                    Description = CommonLanguageManager.Instance.launch_killProcessDescription.CurrentValue(),
                    ExecuteAsync = (_, _) =>
                    {
                        if (process == null)
                            throw new InvalidOperationException(CommonLanguageManager.Instance.launch_processUnavailable.CurrentValue());
                        if (!process.HasExited)
                            process.Kill(true);
                        return Task.CompletedTask;
                    },
                    IsVisible = managedTask => launchCompleted && !managedTask.IsTerminal &&
                                               process != null && IsProcessRunning(process)
                },
                new TaskActionDefinition
                {
                    Name = CommonLanguageManager.Instance.launch_viewLog.CurrentValue(),
                    Description = CommonLanguageManager.Instance.launch_viewLogDescription.CurrentValue(),
                    ExecuteAsync = (_, _) =>
                    {
                        options.OpenLog?.Invoke(logSession!);
                        return Task.CompletedTask;
                    },
                    IsVisible = _ => options.OpenLog != null
                }
            ]
        }, async context =>
        {
            try
            {
                context.SetDescription(CommonLanguageManager.Instance.launch_rootStarting.CurrentValue());
                await RunWorkflowAsync(instance, topLevel, options, target, task!, verifyAccount, selectJava,
                    buildArguments, completeResources, startGame, logSession, processExit,
                    launchedProcess =>
                    {
                        process = launchedProcess;
                        launchCompleted = true;
                        Dispatcher.UIThread.Post(() =>
                        {
                            if (task!.IsTerminal || task.IsCancellationRequested)
                                return;

                            context.SetDescription(CommonLanguageManager.Instance.launch_rootCompleted.CurrentValue());
                            task.RefreshActions();
                        });
                    });
                await processExit.Task;
            }
            catch (OperationCanceledException) when (task!.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Logger.Error(string.Format(LogLanguageManager.Instance.launch_workflowFaulted.CurrentValue(), instance.InstanceName), exception);
                throw;
            }
        });
        if (instance.Type == MinecraftInstanceType.Java)
        {
            verifyAccount = task.CreateChild(new TaskOptions
            {
                Name = CommonLanguageManager.Instance.launch_verifyAccount.CurrentValue(), Description = CommonLanguageManager.Instance.launch_verifyAccountWaiting.CurrentValue(), Progress = 0
            });
            selectJava = task.CreateChild(new TaskOptions
            {
                Name = CommonLanguageManager.Instance.launch_selectJava.CurrentValue(), Description = CommonLanguageManager.Instance.launch_selectJavaWaiting.CurrentValue(), Progress = 0
            });
            buildArguments = task.CreateChild(new TaskOptions
            {
                Name = CommonLanguageManager.Instance.launch_buildArguments.CurrentValue(), Description = CommonLanguageManager.Instance.launch_buildArgumentsWaiting.CurrentValue(), Progress = 0
            });
            completeResources = task.CreateChild(new TaskOptions
            {
                Name = CommonLanguageManager.Instance.launch_completeResources.CurrentValue(), Description = CommonLanguageManager.Instance.launch_completeResourcesWaiting.CurrentValue(), Progress = 0
            });
        }

        startGame = task.CreateChild(new TaskOptions
        {
            Name = instance.Type == MinecraftInstanceType.Bedrock ? CommonLanguageManager.Instance.launch_startBedrock.CurrentValue() : CommonLanguageManager.Instance.launch_startMinecraft.CurrentValue(),
            Description = instance.Type == MinecraftInstanceType.Bedrock ? CommonLanguageManager.Instance.launch_startGameWaiting.CurrentValue() : CommonLanguageManager.Instance.launch_completeResourcesWaiting.CurrentValue(),
            Progress = 0
        });
        task.Start();
        return task.Completion;
    }

    private static async Task RunWorkflowAsync(MinecraftInstance instance, TopLevel? topLevel,
        MinecraftLaunchOptions options,
        RecentPlayTarget? target, ManagedTask task,
        ManagedTask? verifyAccount, ManagedTask? selectJava, ManagedTask? buildArguments,
        ManagedTask? completeResources,
        ManagedTask startGame,
        MinecraftLogSession logSession, TaskCompletionSource processExit, Action<Process> processStarted)
    {
        try
        {
            if (instance.Type == MinecraftInstanceType.Bedrock)
            {
                startGame.Start(context => LaunchBedrockAsync(context, instance, topLevel, options, task, logSession,
                    processExit, processStarted));
                await startGame.Completion;
                ThrowIfFailed(startGame);
                return;
            }

            if (instance.Type != MinecraftInstanceType.Java || instance.MinecraftEntry == null)
                throw new InvalidOperationException(CommonLanguageManager.Instance.launch_onlyJavaSupported.CurrentValue());

            Account? account = null;
            JavaEntry? java = null;
            LaunchConfig? config = null;
            Dictionary<string, string>? placeholders = null;
            IReadOnlyDictionary<string, string>? highPerformanceGpuEnvironment = null;
            var extraGameArguments = new List<string>();

            verifyAccount!.Start(async context =>
            {
                var started = Stopwatch.GetTimestamp();
                context.SetRunning(CommonLanguageManager.Instance.launch_verifyingAccount.CurrentValue());
                account = await VerifyAccountAsync(options);
                context.ReportProgress(1);
                Logger.Info($"[MinecraftLaunch] Account verification completed in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
            });

            selectJava!.Start(async context =>
            {
                var started = Stopwatch.GetTimestamp();
                context.SetRunning(CommonLanguageManager.Instance.launch_checkingJavaRuntime.CurrentValue());
                var reconcile = await JavaRuntimeManager.ReconcileAsync(
                    Data.ConfigEntry.JavaRuntimes,
                    Data.ConfigEntry.JavaVersionDefaultPaths,
                    context.CancellationToken);
                NotifyJavaReconcile(topLevel, reconcile);
                java = await SelectJavaAsync(instance, options, context, context.CancellationToken);
                if (options.AutoSetJavaHighPerformanceGpu)
                {
                    if (OperatingSystem.IsWindows())
                    {
                        HighPerformanceGpuService.TrySetWindowsHighPerformanceGpuPreference(java.JavaPath);
                    }
                    else if (OperatingSystem.IsLinux())
                    {
                        context.SetDescription(CommonLanguageManager.Instance.launch_resolvingHighPerformanceGpu.CurrentValue());
                        highPerformanceGpuEnvironment =
                            await HighPerformanceGpuService.ResolveLinuxHighPerformanceGpuEnvironmentAsync();
                    }
                }

                context.ReportProgress(1);
                Logger.Info($"[MinecraftLaunch] Java selection completed in {Stopwatch.GetElapsedTime(started).TotalMilliseconds:F0} ms.");
            });

            completeResources!.Start(context => CompleteResourcesAsync(context, instance.Context!, options));

            await Task.WhenAll(verifyAccount.Completion, selectJava.Completion, completeResources.Completion);
            ThrowIfFailed(verifyAccount);
            ThrowIfFailed(selectJava);
            ThrowIfFailed(completeResources);

            buildArguments!.Start(context =>
            {
                context.SetRunning(CommonLanguageManager.Instance.launch_applyingGameSettings.CurrentValue());
                placeholders = LaunchCustomization.BuildPlaceholders(instance, account, java, options);
                config = CreateLaunchConfig(instance, account!, java!, options, target, placeholders, extraGameArguments);
                if (highPerformanceGpuEnvironment is { Count: > 0 } gpuEnvironment)
                {
                    var merged = new Dictionary<string, string>(gpuEnvironment);
                    if (config.EnvironmentVariables is { } environmentVariables)
                        foreach (var pair in environmentVariables)
                            merged[pair.Key] = pair.Value;
                    config.EnvironmentVariables = merged;
                }

                context.ReportProgress(1);
                return Task.CompletedTask;
            });
            await buildArguments.Completion;
            ThrowIfFailed(buildArguments);

            startGame.Start(context => StartGameStepAsync(context, instance, config!, topLevel, task, logSession!,
                options, placeholders!, extraGameArguments, processExit, processStarted));
            await startGame.Completion;
            ThrowIfFailed(startGame);
        }
        catch (OperationCanceledException) when (task.IsCancellationRequested)
        {
            Notice(topLevel, CommonLanguageManager.Instance.launch_taskCancelled.CurrentValue(), NotificationType.Information);
            throw;
        }
        catch (MissingJavaVersionException exception)
        {
            NoticeMissingJava(topLevel, exception);
            throw;
        }
        catch (Exception exception)
        {
            Notice(topLevel, string.Format(CommonLanguageManager.Instance.launch_failed.CurrentValue(), GetFailureReason(exception)), NotificationType.Error);
            throw;
        }
    }

    private static void ThrowIfFailed(ManagedTask task)
    {
        if (task.Exception != null)
        {
            if (task.Exception is MissingJavaVersionException missingJavaVersion)
                throw missingJavaVersion;
            throw new InvalidOperationException(task.Exception.Message, task.Exception);
        }
        task.CancellationToken.ThrowIfCancellationRequested();
    }

    private static async Task StartGameStepAsync(TaskExecutionContext context, MinecraftInstance instance,
        LaunchConfig config, TopLevel? topLevel, ManagedTask task, MinecraftLogSession logSession,
        MinecraftLaunchOptions options, Dictionary<string, string> placeholders,
        IReadOnlyList<string> extraGameArguments, TaskCompletionSource processExit, Action<Process> processStarted)
    {
        await RunBeforeLaunchCommandAsync(context, topLevel, options, placeholders);
        if (options.AutoOptimizeMemoryBeforeGameLaunch && OperatingSystem.IsWindows())
        {
            context.SetRunning(CommonLanguageManager.Instance.launch_optimizingMemory.CurrentValue());
            try
            {
                await MemoryOptimizationService.OptimizeAsync(context.CancellationToken);
            }
            catch (OperationCanceledException) when (context.CancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                Logger.Warning(string.Format(LogLanguageManager.Instance.launch_memoryOptimizationFailed.CurrentValue(), Environment.NewLine, exception));
                Notice(topLevel, string.Format(CommonLanguageManager.Instance.launch_memoryOptimizationIncomplete.CurrentValue(), exception.Message), NotificationType.Warning);
            }
        }

        context.SetRunning(CommonLanguageManager.Instance.launch_startingProcess.CurrentValue());
        await PrepareGraphicsBeforeLaunchAsync(instance, config, context.CancellationToken);
        await PrepareAuthlibInjectorAsync(config, options, topLevel, context.CancellationToken);
        if (options.SetChineseLanguageOnLaunch && instance.MinecraftEntry != null)
        {
            context.SetRunning(CommonLanguageManager.Instance.launch_settingGameLanguage.CurrentValue());
            var entry = instance.MinecraftEntry;
            GameOptionsService.SetChineseLanguage(IridiumEntryHelper.GetWorkingPath(instance.Context!, config.IsEnableIndependency), entry.ReleaseTime);
        }

        WriteStartupLog(logSession, instance, config, extraGameArguments);
        var mcProcess = await Task.Run(() =>
            new Iridium.Launch.Launcher(
                new MChubGameArgumentParser(new ArgumentParser(), extraGameArguments))
                .LaunchAsync(instance.Context!, config, context.CancellationToken),
            context.CancellationToken);
        if (mcProcess.Process is null)
            throw new InvalidOperationException(CommonLanguageManager.Instance.launch_noProcessInfo.CurrentValue());
        ObserveProcess(instance, topLevel, mcProcess, task, context, logSession, options, processExit);
        processStarted(mcProcess.Process);
        OnGameProcessStarted(mcProcess.Process, options, placeholders, true, instance);
        context.ReportProgress(1);
    }

    private static async Task PrepareGraphicsBeforeLaunchAsync(MinecraftInstance instance, LaunchConfig config,
        CancellationToken cancellationToken)
    {
        var entry = instance.MinecraftEntry;
        if (entry == null || instance.JavaConfig == null)
            return;

        var version = GameVersion.Parse(entry.MinecraftVersion);
        var graphics = instance.JavaConfig.GraphicsBackend;
        var effective = GraphicsEnvironmentResolver.Resolve(graphics,
            instance.JavaConfig.OpenGlRenderer, instance.JavaConfig.VulkanRenderer, version);

        if (effective.Renderer is not { MesaDriverName: { } mesaDriverName })
            return;

        var platform = Renderers.CurrentPlatform;
        if (platform.Os != OperatingSystemKind.Windows)
            return;

        var nativeDir = Path.Combine(IridiumEntryHelper.GetNativesDirectory(instance.Context!), "mesa-loader");
        Directory.CreateDirectory(nativeDir);

        var jarPath = await MesaLoaderService.EnsureMesaLoaderAsync(cancellationToken);

        var agent = GraphicsLaunchArgumentsBuilder.BuildJavaAgent(jarPath, mesaDriverName);
        config.JvmArguments = config.JvmArguments.Append("-javaagent:" + agent);
    }

    /// <summary>
    /// 第三方 Yggdrasil 账号（LittleSkin / 皮肤站 / 私服认证）启动前挂上 authlib-injector。
    /// 不注入时客户端仍向 Mojang 校验会话，表现为皮肤不显示、部分正版验证服务器拒绝登录。
    /// </summary>
    private static async Task PrepareAuthlibInjectorAsync(LaunchConfig config, MinecraftLaunchOptions options,
        TopLevel? topLevel, CancellationToken cancellationToken)
    {
        if (options.Account is not { AccountType: AccountType.Yggdrasil } account ||
            string.IsNullOrWhiteSpace(account.YggdrasilServerUrl))
            return;

        var jarPath = await AuthlibInjectorService.EnsureAsync(cancellationToken);
        if (string.IsNullOrWhiteSpace(jarPath))
        {
            Logger.Warning("[AuthlibInjector] 未取得 authlib-injector.jar，第三方皮肤与会话改写不会生效。");
            Notice(topLevel,
                CommonLanguageManager.Instance.launch_authlibInjectorUnavailable.CurrentValue(),
                NotificationType.Warning);
            return;
        }

        var argument = AuthlibInjectorService.BuildJavaAgentArgument(jarPath, account.YggdrasilServerUrl);
        config.JvmArguments = config.JvmArguments.Append(argument);
        Logger.Info($"[AuthlibInjector] 已注入：{argument}");
    }

    private static async Task RunBeforeLaunchCommandAsync(TaskExecutionContext context, TopLevel? topLevel,
        MinecraftLaunchOptions options, Dictionary<string, string> placeholders)
    {
        var command = LaunchCustomization.Apply(options.BeforeLaunchCommand, placeholders);
        if (string.IsNullOrWhiteSpace(command))
            return;

        context.SetRunning(CommonLanguageManager.Instance.launch_runningBeforeLaunchCommand.CurrentValue());
        var exitCode = await LaunchCustomization.RunShellCommandAsync(command,
            placeholders.GetValueOrDefault("{game_dir}"), context.CancellationToken);
        if (exitCode != 0)
            Notice(topLevel, string.Format(CommonLanguageManager.Instance.launch_beforeLaunchCommandExitCode.CurrentValue(), exitCode), NotificationType.Warning);
    }

    private static void OnGameProcessStarted(Process process, MinecraftLaunchOptions options,
        Dictionary<string, string> placeholders, bool overrideWindowTitle, MinecraftInstance instance)
    {
        placeholders["{process_id}"] = process.Id.ToString();

        if (OperatingSystem.IsWindows() && options.EnableGameOverlay && options.ShowGameOverlay != null)
            Dispatcher.UIThread.Post(() => options.ShowGameOverlay(process, instance));

        if (overrideWindowTitle && placeholders.GetValueOrDefault("{title}") is { Length: > 0 } title)
            LaunchCustomization.WatchWindowTitle(process, title);

        var command = LaunchCustomization.Apply(options.AfterLaunchCommand, placeholders);
        if (!string.IsNullOrWhiteSpace(command))
            LaunchCustomization.RunShellCommandDetached(command, placeholders.GetValueOrDefault("{game_dir}"));

        if (options.GameStarted != null)
            Dispatcher.UIThread.Post(options.GameStarted);
    }

    private static async Task CompleteResourcesAsync(TaskExecutionContext context, MinecraftContext mc,
        MinecraftLaunchOptions options)
    {
        var totalStarted = Stopwatch.GetTimestamp();
        context.SetRunning(CommonLanguageManager.Instance.launch_checkingResources.CurrentValue());
        var scanStarted = Stopwatch.GetTimestamp();
        var copies = await Task.Run(
            () => MinecraftResourceCompleter.BuildCopies(mc, options.ResourceSourceRoots),
            context.CancellationToken);
        Logger.Info($"[MinecraftLaunch] Resource copy scan completed in {Stopwatch.GetElapsedTime(scanStarted).TotalMilliseconds:F0} ms; {copies.Count} file(s) available from other roots.");

        if (copies.Count > 0)
            await RunStepAsync(context, CommonLanguageManager.Instance.launch_copyResourcesStep.CurrentValue(),
                CommonLanguageManager.Instance.launch_copyingResources.CurrentValue(), step =>
            {
                var reportCopyProgress = AttachCopyProgressReporter(step, copies.Count);
                return Task.Run(() => MinecraftResourceCompleter.CopyAsync(copies, reportCopyProgress,
                    step.CancellationToken), step.CancellationToken);
            });

        var downloadCount = 0;
        var downloadStarted = Stopwatch.GetTimestamp();
        await RunStepAsync(context, CommonLanguageManager.Instance.launch_downloadResourcesStep.CurrentValue(),
            CommonLanguageManager.Instance.launch_downloadingResources.CurrentValue(), async step =>
        {
            var result = await Task.Run(
                () => MinecraftResourceCompleter.DownloadAsync(mc,
                    progress => ReportDownloadProgress(step, progress), step.CancellationToken),
                step.CancellationToken);
            downloadCount = result.SuccessCount;
            if (result.FailCount > 0)
                throw new IOException(string.Format(CommonLanguageManager.Instance.launch_resourceCompletionFailed.CurrentValue(), result.FailCount));

            step.ReportProgress(1);
        });

        context.ReportProgress(1);
        context.SetDescription(CommonLanguageManager.Instance.launch_resourcesCompleted.CurrentValue());
        Logger.Info($"[MinecraftLaunch] Resource download check completed in {Stopwatch.GetElapsedTime(downloadStarted).TotalMilliseconds:F0} ms; downloaded {downloadCount} file(s). Total resource completion: {Stopwatch.GetElapsedTime(totalStarted).TotalMilliseconds:F0} ms.");
    }

    private static void ReportDownloadProgress(TaskExecutionContext context,
        ResourceDownloadProgressChangedEventArgs progress)
    {
        if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;

        Dispatcher.UIThread.Post(() =>
        {
            if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;

            context.ReportProgress(progress.Progress);
            context.SetDescription(FormatResourceProgress(progress.CompletedCount, progress.TotalCount,
                progress.Progress));
        }, DispatcherPriority.Background);
    }

    private static Action<CopyProgress> AttachCopyProgressReporter(TaskExecutionContext context, int totalCount)
        => progress =>
        {
            if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;

            var completion = progress.TotalCount > 0
                ? Math.Clamp((double)progress.CompletedCount / progress.TotalCount, 0, 1)
                : (double?)null;
            Dispatcher.UIThread.Post(() =>
            {
                if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;

                context.ReportProgress(completion);
                context.SetDescription(FormatCopyProgress(progress));
            }, DispatcherPriority.Background);
        };

    private static string FormatCopyProgress(CopyProgress progress)
    {
        var files = progress.TotalCount > 0 ? string.Format(CommonLanguageManager.Instance.launch_copyFilesCount.CurrentValue(), progress.CompletedCount, progress.TotalCount) : CommonLanguageManager.Instance.launch_copyPreparing.CurrentValue();
        var currentFile = !string.IsNullOrWhiteSpace(progress.CurrentFile)
            ? string.Format(CommonLanguageManager.Instance.launch_copyCurrentFile.CurrentValue(), Path.GetFileName(progress.CurrentFile))
            : string.Empty;
        return string.Format(CommonLanguageManager.Instance.launch_copyingResourcesFormat.CurrentValue(), files, string.Empty, currentFile);
    }

    private static async Task RunStepAsync(TaskExecutionContext context, string name, string description,
        Func<TaskExecutionContext, Task> operation)
    {
        context.CancellationToken.ThrowIfCancellationRequested();
        var step = context.CreateChild(new TaskOptions { Name = name, Description = description, Progress = 0 },
            operation);
        step.Start();
        await step.Completion;
        if (step.Exception is not null) throw new InvalidOperationException(step.Exception.Message, step.Exception);
        context.CancellationToken.ThrowIfCancellationRequested();
    }

    private static string FormatResourceProgress(int completedCount, int totalCount, double progress)
    {
        var files = totalCount > 0 ? string.Format(CommonLanguageManager.Instance.launch_copyFilesCount.CurrentValue(), completedCount, totalCount) : CommonLanguageManager.Instance.launch_downloadPreparing.CurrentValue();
        var percentage = progress > 0 ? progress.ToString("P0") : string.Empty;

        return string.Format(CommonLanguageManager.Instance.launch_completingResourcesFormat.CurrentValue(), files, percentage, string.Empty);
    }

    private static async Task<Account> VerifyAccountAsync(MinecraftLaunchOptions options)
    {
        var account = options.Account
                      ?? throw new InvalidOperationException(CommonLanguageManager.Instance.launch_selectAccountFirst.CurrentValue());
        if (string.IsNullOrWhiteSpace(account.Name))
            throw new InvalidOperationException(CommonLanguageManager.Instance.launch_accountNoPlayerName.CurrentValue());

        switch (account.AccountType)
        {
            case AccountType.Offline:
                return new OfflineAccount(account.Name,
                    account.Uuid ?? MinecraftAccount.GetMinecraftOfflineUuid(account.Name),
                    account.AccessToken ?? Guid.NewGuid().ToString("N"));
            case AccountType.Yggdrasil:
                if (!account.Uuid.HasValue || string.IsNullOrWhiteSpace(account.AccessToken) ||
                    string.IsNullOrWhiteSpace(account.ClientToken) ||
                    string.IsNullOrWhiteSpace(account.YggdrasilServerUrl))
                    throw new InvalidOperationException(CommonLanguageManager.Instance.launch_yggdrasilIncomplete.CurrentValue());
                // 外置登录 token 会过期;启动前必须刷新,否则 authlib-injector 代理到认证服务器
                // 会返回 Invalid access token,客户端拿不到合法 profile,服务器判定「非法会话」。
                var refreshedYggdrasil = await AccountRefresher.RefreshYggdrasilAccessToken(account)
                    ?? throw new InvalidOperationException(CommonLanguageManager.Instance.launch_yggdrasilRefreshFailed.CurrentValue());
                options.AccountRefreshed?.Invoke(account, refreshedYggdrasil);
                return new YggdrasilAccount(refreshedYggdrasil.Name, refreshedYggdrasil.Uuid!.Value,
                    refreshedYggdrasil.AccessToken!, refreshedYggdrasil.YggdrasilServerUrl!,
                    refreshedYggdrasil.ClientToken!) { MetaData = refreshedYggdrasil.MetaData };
            case AccountType.Microsoft:
                // 构建期未注入 MICROSOFT_CLIENT_ID 时，RefreshMicrosoft 只会静默返回 null，
                // 原先会误报「令牌刷新失败，请重新登录」；这里直接给出根因提示。
                if (!CredentialsService.HasMicrosoftClientId)
                    throw new InvalidOperationException(CommonLanguageManager.Instance.launch_microsoftNotConfigured.CurrentValue());
                var refreshed = await AccountRefresher.RefreshMicrosoft(account)
                                ?? throw new InvalidOperationException(CommonLanguageManager.Instance.launch_microsoftRefreshFailed.CurrentValue());
                options.AccountRefreshed?.Invoke(account, refreshed);
                if (!refreshed.Uuid.HasValue || string.IsNullOrWhiteSpace(refreshed.AccessToken) ||
                    string.IsNullOrWhiteSpace(refreshed.RefreshToken))
                    throw new InvalidOperationException(CommonLanguageManager.Instance.launch_microsoftMissingInfo.CurrentValue());
                return new MicrosoftAccount(refreshed.Name, refreshed.Uuid.Value, refreshed.AccessToken,
                    refreshed.RefreshToken, refreshed.LastRefreshTime ?? DateTime.Now);
            default:
                throw new InvalidOperationException(CommonLanguageManager.Instance.launch_unsupportedAccountType.CurrentValue());
        }
    }

    private static async Task<JavaEntry> SelectJavaAsync(MinecraftInstance instance, MinecraftLaunchOptions options,
        TaskExecutionContext context, CancellationToken cancellationToken)
    {
        var javaConfig = instance.JavaConfig
                         ?? throw new InvalidOperationException(CommonLanguageManager.Instance.launch_javaConfigMissing.CurrentValue());
        var preferred = javaConfig.EnableSpecificJava ? javaConfig.SpecificJavaEntry : null;
        var requiredVersion = IridiumEntryHelper.GetAppropriateJavaVersion(instance.MinecraftEntry!);

        if (preferred is not null)
        {
            var selected = await SelectViableJavaAsync(instance, preferred, [preferred], cancellationToken);
            if (selected is not null) return selected;
            throw new MissingJavaVersionException(requiredVersion);
        }

        var candidates = options.JavaRuntimes
            .Where(runtime => runtime.MajorVersion == requiredVersion)
            .ToList();
        MoveDefaultJavaFirst(candidates, options.JavaVersionDefaults, requiredVersion);

        if (candidates.Count == 0)
        {
            candidates = (await JavaRuntimeManager.ScanAsync(cancellationToken))
                .Where(runtime => runtime.MajorVersion == requiredVersion)
                .ToList();
            MoveDefaultJavaFirst(candidates, options.JavaVersionDefaults, requiredVersion);
        }

        foreach (var candidate in candidates)
        {
            if (await JavaRuntimeVerifier.IsUsableAsync(candidate.JavaPath, candidate.MajorVersion,
                    candidate.JavaVersion, cancellationToken))
                return ToJavaEntry(candidate);
        }

        // 没有可用的 Java（未安装，或仅存在预发布/EA 版本）：先尝试自动安装/弹窗请求安装，
        // 安装后再次校验；避免把“不合适的 Java”直接用于启动而导致游戏崩溃。
        if (options.InstallMissingJava is { } installMissingJava)
        {
            try
            {
                var installed = await installMissingJava(requiredVersion,
                    progress => ReportJavaInstallProgress(context, progress), cancellationToken);
                if (installed is not null &&
                    await JavaRuntimeVerifier.IsUsableAsync(installed.JavaPath, installed.MajorVersion,
                        installed.JavaVersion, cancellationToken))
                    return ToJavaEntry(installed);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                Logger.Warning($"Java 自动安装失败：{exception.Message}");
            }
        }

        throw new MissingJavaVersionException(requiredVersion);
    }

    private static void MoveDefaultJavaFirst(List<JavaRuntimeEntry> candidates,
        IReadOnlyDictionary<int, string> javaVersionDefaults, int majorVersion)
    {
        if (!javaVersionDefaults.TryGetValue(majorVersion, out var defaultPath) ||
            string.IsNullOrWhiteSpace(defaultPath))
            return;

        var match = candidates.FirstOrDefault(runtime =>
            string.Equals(runtime.JavaPath, defaultPath, StringComparison.OrdinalIgnoreCase));
        if (match is null)
            return;

        candidates.Remove(match);
        candidates.Insert(0, match);
    }

    private static async Task<JavaEntry?> SelectViableJavaAsync(MinecraftInstance instance, JavaRuntimeEntry? preferred,
        IReadOnlyList<JavaRuntimeEntry> candidates, CancellationToken cancellationToken)
    {
        if (candidates.Count == 0) return null;
        var javaEntries = candidates.Select(ToJavaEntry).ToList();
        var ordered = preferred != null
            ? javaEntries
            : OrderJavaCandidates(instance.MinecraftEntry!, javaEntries);

        foreach (var candidate in ordered)
        {
            if (!await JavaRuntimeVerifier.IsUsableAsync(candidate.JavaPath, candidate.MajorVersion,
                    candidate.Version, cancellationToken))
                continue;
            return candidate;
        }

        return null;
    }

    private static List<JavaEntry> OrderJavaCandidates(MinecraftEntry minecraft, IReadOnlyList<JavaEntry> javaEntries)
    {
        var requiredVersion = IridiumEntryHelper.GetAppropriateJavaVersion(minecraft);
        var requiresExactVersion = minecraft.Loaders.Any(loader =>
            loader.Type is LoaderType.Forge or LoaderType.NeoForge);

        var compatible = javaEntries.Where(IsCompatible).ToList();
        var incompatible = javaEntries.Where(candidate => !IsCompatible(candidate)).ToList();
        compatible.Sort((a, b) => a.MajorVersion.CompareTo(b.MajorVersion));
        return [.. compatible, .. incompatible];

        bool IsCompatible(JavaEntry candidate)
        {
            return requiredVersion is 0 or -1 || (requiresExactVersion
                ? candidate.MajorVersion == requiredVersion
                : candidate.MajorVersion >= requiredVersion);
        }
    }

    private static void ReportJavaInstallProgress(TaskExecutionContext context, JavaInstallProgress progress)
    {
        if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (context.Task.IsTerminal || context.Task.IsCancellationRequested) return;
            try
            {
                context.ReportProgress(progress.Fraction);
                context.SetDescription(progress.SpeedBytesPerSecond > 0
                    ? $"{progress.Stage}{string.Format(CommonLanguageManager.Instance.minecraft_javaInstallSpeed.CurrentValue(), SizeFormatter.FormatSize(progress.SpeedBytesPerSecond, true))}"
                    : progress.Stage);
            }
            catch (InvalidOperationException)
            {
            }
        });
    }

    private static JavaEntry ToJavaEntry(JavaRuntimeEntry java)
    {
        return new JavaEntry
        {
            JavaPath = java.JavaPath,
            JavaHome = Path.GetDirectoryName(java.JavaPath) ?? string.Empty,
            Vendor = java.JavaType,
            Version = java.JavaVersion,
            MajorVersion = java.MajorVersion,
            Is64Bit = java.Is64Bit
        };
    }

    private static LaunchConfig CreateLaunchConfig(MinecraftInstance instance, Account account, JavaEntry java,
        MinecraftLaunchOptions options, RecentPlayTarget? target, Dictionary<string, string> placeholders,
        List<string> extraGameArguments)
    {
        var config = new LaunchConfig
        {
            JvmArguments = LaunchCustomization.SplitArguments(
                LaunchCustomization.Apply(options.JvmArguments, placeholders)),
            WrapperCommand = LaunchCustomization.Apply(options.WrapperCommand, placeholders),
            Account = account,
            JavaPath = java,
            LauncherName = "MChub",
            IsEnableIndependency = instance.RequiresIndependentInstance ||
                                   instance.JavaConfig?.EnableIndependentInstance == true,
            Width = options.WindowWidth,
            Height = options.WindowHeight,
            MinMemorySize = 512,
            MaxMemorySize = instance.JavaConfig?.EnableOverrideMaxMemory == true
                ? instance.JavaConfig.MinecraftMaxMemory
                : options.MaxMemory,
            SaveName = target is { Type: RecentPlayTargetType.World } ? target.Id : null,
            ServerInfo = target is
                { Type: RecentPlayTargetType.Server, ServerPort: { } port, ServerAddress: { } address }
                ? new ServerInfo { Address = address, Port = port }
                : null
        };

        ApplyGraphicsLaunchConfiguration(instance, config, placeholders, extraGameArguments);

        config.IsFullscreen = options.IsFullscreen;
        if (options.IsFullscreen)
        {
            config.Width = 0;
            config.Height = 0;
        }

        return config;
    }

    private static void ApplyGraphicsLaunchConfiguration(MinecraftInstance instance, LaunchConfig config,
        Dictionary<string, string> placeholders, List<string> extraGameArguments)
    {
        var entry = instance.MinecraftEntry;
        if (entry == null)
            return;

        var version = GameVersion.Parse(entry.MinecraftVersion);
        var graphics = instance.JavaConfig?.GraphicsBackend ?? GraphicsApi.Default;
        var effective = GraphicsEnvironmentResolver.Resolve(graphics,
            instance.JavaConfig?.OpenGlRenderer, instance.JavaConfig?.VulkanRenderer, version);

        var nativesFolder = string.IsNullOrEmpty(config.NativesFolder)
            ? IridiumEntryHelper.GetNativesDirectory(instance.Context!)
            : config.NativesFolder;

        var launch = GraphicsLaunchArgumentsBuilder.Build(effective, graphics, version, nativesFolder,
            Renderers.CurrentPlatform);

        if (launch.EnvironmentVariables.Count > 0)
            config.EnvironmentVariables = new Dictionary<string, string>(launch.EnvironmentVariables);
        if (launch.GameArguments.Any())
            extraGameArguments.AddRange(launch.GameArguments);

        if (launch.NeedsMesaAgent)
            config.JvmArguments = config.JvmArguments.Concat(launch.JvmArguments);
    }

    private static void WriteStartupLog(MinecraftLogSession logSession, MinecraftInstance instance, LaunchConfig config,
        IReadOnlyList<string> extraGameArguments)
    {
        var jvmArguments = string.Join(" ", config.JvmArguments);
        var gameArguments = string.Join(" ", extraGameArguments);
        var none = CommonLanguageManager.Instance.common_none.CurrentValue();
        List<string> lines =
        [
            LogLanguageManager.Instance.launch_startupHeader.CurrentValue(),
            string.Format(LogLanguageManager.Instance.launch_startupMChubVersion.CurrentValue(), MinecraftCoreInitializer.AppVersion),
            string.Format(LogLanguageManager.Instance.launch_startupTime.CurrentValue(), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}"),
            string.Format(LogLanguageManager.Instance.launch_startupOs.CurrentValue(), RuntimeInformation.OSDescription, RuntimeInformation.OSArchitecture),
            string.Format(LogLanguageManager.Instance.launch_startupDotnet.CurrentValue(), RuntimeInformation.FrameworkDescription),
            string.Format(LogLanguageManager.Instance.launch_startupArchitecture.CurrentValue(), RuntimeInformation.ProcessArchitecture),
            string.Empty,
            LogLanguageManager.Instance.launch_instanceInfoHeader.CurrentValue(),
            string.Format(LogLanguageManager.Instance.launch_instanceName.CurrentValue(), instance.InstanceName),
            string.Format(LogLanguageManager.Instance.launch_gameVersion.CurrentValue(), instance.VersionId),
            string.Format(LogLanguageManager.Instance.launch_versionType.CurrentValue(), instance.VersionType),
            string.Format(LogLanguageManager.Instance.launch_loaderDescription.CurrentValue(), instance.LoaderDescription),
            string.Format(LogLanguageManager.Instance.launch_gameDirectory.CurrentValue(), instance.MinecraftPath),
            string.Format(LogLanguageManager.Instance.launch_independentVersion.CurrentValue(),
                config.IsEnableIndependency ? CommonLanguageManager.Instance.common_yes.CurrentValue() : CommonLanguageManager.Instance.common_no.CurrentValue()),
            string.Empty,
            LogLanguageManager.Instance.launch_accountInfoHeader.CurrentValue(),
            string.Format(LogLanguageManager.Instance.launch_accountType.CurrentValue(), config.Account.Type),
            string.Format(LogLanguageManager.Instance.launch_playerName.CurrentValue(), config.Account.Name),
            string.Empty,
            LogLanguageManager.Instance.launch_javaInfoHeader.CurrentValue(),
            string.Format(LogLanguageManager.Instance.launch_javaVersion.CurrentValue(), config.JavaPath.Version),
            string.Format(LogLanguageManager.Instance.launch_javaType.CurrentValue(), config.JavaPath.Vendor),
            string.Format(LogLanguageManager.Instance.launch_javaMajorVersion.CurrentValue(), config.JavaPath.MajorVersion),
            string.Format(LogLanguageManager.Instance.launch_javaArchitecture.CurrentValue(),
                config.JavaPath.Is64Bit ? CommonLanguageManager.Instance.common_64bit.CurrentValue() : CommonLanguageManager.Instance.common_32bit.CurrentValue()),
            string.Format(LogLanguageManager.Instance.launch_javaExecutable.CurrentValue(), config.JavaPath.JavaPath),
            string.Empty,
            LogLanguageManager.Instance.launch_memoryWindowHeader.CurrentValue(),
            string.Format(LogLanguageManager.Instance.launch_minMemory.CurrentValue(), config.MinMemorySize),
            string.Format(LogLanguageManager.Instance.launch_maxMemory.CurrentValue(), config.MaxMemorySize),
            string.Format(LogLanguageManager.Instance.launch_windowSize.CurrentValue(),
                config.IsFullscreen ? CommonLanguageManager.Instance.launch_fullscreen.CurrentValue() : $"{config.Width} × {config.Height}"),
            string.Format(LogLanguageManager.Instance.launch_fullscreenMode.CurrentValue(),
                config.IsFullscreen ? CommonLanguageManager.Instance.common_yes.CurrentValue() : CommonLanguageManager.Instance.common_no.CurrentValue()),
            string.Empty,
            LogLanguageManager.Instance.launch_jvmArgumentsHeader.CurrentValue(),
            string.IsNullOrEmpty(jvmArguments) ? none : jvmArguments,
            LogLanguageManager.Instance.launch_gameArgumentsHeader.CurrentValue(),
            string.IsNullOrEmpty(gameArguments) ? none : gameArguments,
            LogLanguageManager.Instance.launch_environmentVariablesHeader.CurrentValue(),
            (config.EnvironmentVariables?.Count ?? 0) > 0
                ? string.Join(" ", config.EnvironmentVariables.Select(pair => $"{pair.Key}={pair.Value}"))
                : none,
            string.IsNullOrEmpty(config.WrapperCommand)
                ? string.Empty
                : LogLanguageManager.Instance.launch_wrapperCommandHeader.CurrentValue(),
            string.IsNullOrEmpty(config.WrapperCommand) ? string.Empty : config.WrapperCommand,
            LogLanguageManager.Instance.launch_footer.CurrentValue()
        ];
        foreach (var line in lines.Where(line => line.Length > 0))
            logSession.Add(new MinecraftLogEntry(line, MinecraftLogLevel.Information));
    }

    private static void ObserveProcess(MinecraftInstance instance, TopLevel? topLevel, MinecraftProcess process,
        ManagedTask task, TaskExecutionContext context, MinecraftLogSession logSession, MinecraftLaunchOptions options,
        TaskCompletionSource processExit)
    {
        if (process.Process is not { } gameProcess)
            return;

        instance.Config.LastPlayTime = DateTime.Now;
        context.SetRunning(CommonLanguageManager.Instance.launch_watchingProcess.CurrentValue());
        instance.IncrementPlaySessions();
        instance.StartPlayTimer();
        gameProcess.OutputDataReceived += (_, data) =>
        {
            if (string.IsNullOrEmpty(data.Data))
                return;

            var entry = new MinecraftLogEntry(data.Data, GetLogLevel(data.Data));
            logSession.Add(entry);
            new RecentPlayService().RecordServerConnection(instance, data.Data);
        };
        task.AddAction(new TaskActionDefinition
        {
            Name = CommonLanguageManager.Instance.launch_copyLaunchArguments.CurrentValue(),
            Description = CommonLanguageManager.Instance.launch_copyLaunchArgumentsDescription.CurrentValue(),
            ExecuteAsync = async (_, _) =>
            {
                if (topLevel?.Clipboard == null)
                    throw new InvalidOperationException(CommonLanguageManager.Instance.launch_clipboardUnsupported.CurrentValue());
                await topLevel.Clipboard.SetTextAsync(string.Join(Environment.NewLine, process.ArgumentList));
            }
        });
        // 游戏进程的 stdout / stderr 被重定向，但其中「不符合游戏日志格式」的行——典型如 JVM
        // 未捕获异常的堆栈（Exception in thread "main" ... 及其 at 行）——不会进入 Minecraft
        // 自己的日志文件。GUI 启动路径此前没有订阅该事件，这些行被直接丢弃，于是崩溃现场
        // 只剩一句“已退出”。这里转存到启动器日志，保住现场供排查。
        process.OutputLogReceived += (_, args) => RecordUnguardedGameOutput(args.Data);

        process.Exited += (_, _) =>
        {
            instance.StopPlayTimer();
            var exitCode = TryGetProcessExitCode(process);

            // 只有正常退出才报“已退出（Success）”；异常退出交给下面的诊断给出真实原因，
            // 避免用户看到一句绿色的“已退出”却被蒙在鼓里。
            if (exitCode == 0)
                Notice(topLevel, string.Format(CommonLanguageManager.Instance.launch_processExited.CurrentValue(), instance.InstanceName), NotificationType.Success);
            else
                Logger.Warning($"游戏进程异常退出：{instance.InstanceName}，退出码 {exitCode}");

            if (options.GameExited != null)
                Dispatcher.UIThread.Post(options.GameExited);
            processExit.TrySetResult();

            // 异常退出（退出码非 0）时自动诊断：命中已知原因就明确告诉用户。
            if (exitCode != 0)
                _ = DiagnoseAbnormalExitAsync(instance, topLevel, exitCode);
        };

        if (!IsProcessRunning(process))
        {
            instance.StopPlayTimer();
            processExit.TrySetResult();
        }
    }

    /// <summary>读取游戏进程退出码；进程信息已不可用时按 0 处理（不误报）。</summary>
    private static int TryGetProcessExitCode(MinecraftProcess process)
    {
        try
        {
            return process.Process?.ExitCode ?? 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
    }

    /// <summary>
    /// 把游戏进程输出里「不会写进 Minecraft 日志文件」的关键行转存到启动器日志。
    /// 只挑异常与堆栈特征行，避免与游戏自身已落盘的日志重复。
    /// </summary>
    private static void RecordUnguardedGameOutput(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;

        var text = line.Trim();
        if (!IsCrashRelevantLine(text)) return;

        Logger.Warning($"[游戏输出] {text}");
    }

    /// <summary>判断一行游戏输出是否属于崩溃现场（异常 / 堆栈 / JVM 致命错误）。</summary>
    private static bool IsCrashRelevantLine(string line)
    {
        if (line.StartsWith("at ", StringComparison.Ordinal) ||
            line.StartsWith("Caused by:", StringComparison.Ordinal) ||
            line.StartsWith("... ", StringComparison.Ordinal))
            return true;

        return line.Contains("Exception in thread", StringComparison.Ordinal) ||
               line.Contains("java.lang.", StringComparison.Ordinal) ||
               line.Contains("A fatal error has been detected", StringComparison.Ordinal) ||
               line.Contains("SIGSEGV", StringComparison.Ordinal);
    }

    /// <summary>
    /// 游戏进程异常退出（退出码非 0）时，抓取最近的崩溃报告（没有则退而取游戏日志尾部）做本地诊断：
    /// 命中「Java 版本不合适」「启动阶段模块冲突」等已知原因，就明确告诉用户问题所在，
    /// 而不是只提示一句“游戏已退出”。
    /// </summary>
    private static async Task DiagnoseAbnormalExitAsync(MinecraftInstance instance, TopLevel? topLevel, int exitCode)
    {
        var logText = await TryReadLatestCrashReportAsync(instance)
                      ?? await TryReadLatestGameLogTailAsync(instance);
        var requiredVersion = instance.MinecraftEntry is { } entry
            ? IridiumEntryHelper.GetAppropriateJavaVersion(entry)
            : 0;
        var result = JavaCompatibilityDiagnostics.Analyse(logText, requiredVersion);

        if (result is not null)
            Notice(topLevel, $"{result.Title}：{result.Detail}", NotificationType.Error);
        else
            Notice(topLevel,
                string.Format(CommonLanguageManager.Instance.launch_abnormalExit.CurrentValue(), exitCode),
                NotificationType.Warning);
    }

    /// <summary>
    /// 读取实例 logs 目录中最新的游戏日志尾部：启动阶段就退出的崩溃（例如模块解析冲突）
    /// 往往不生成崩溃报告，只会把线索留在日志里。
    /// </summary>
    private static async Task<string?> TryReadLatestGameLogTailAsync(MinecraftInstance instance)
    {
        try
        {
            var folder = instance.GetSpecialFolder(MinecraftSpecialFolder.LogsFolder);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return null;

            var newest = new DirectoryInfo(folder).EnumerateFiles("*.log")
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault();

            // 只认最近 10 分钟内写过的日志，避免把上一次的崩溃当成这次的原因。
            if (newest is null || newest.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-10))
                return null;

            await using var stream = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int tailBytes = 64 * 1024;
            var start = Math.Max(0, stream.Length - tailBytes);
            stream.Seek(start, SeekOrigin.Begin);

            using var reader = new StreamReader(stream);
            var text = await reader.ReadToEndAsync();
            return text.Length > 0 ? text : null;
        }
        catch (Exception exception)
        {
            Logger.Warning($"读取游戏日志失败：{exception.Message}");
            return null;
        }
    }

    /// <summary>读取实例崩溃报告目录中“最近一次启动前后”产生的最新报告文本；无则返回 null。</summary>
    private static async Task<string?> TryReadLatestCrashReportAsync(MinecraftInstance instance)
    {
        try
        {
            var folder = instance.GetSpecialFolder(MinecraftSpecialFolder.CrashReportsFolder);
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                return null;

            var newest = new DirectoryInfo(folder).EnumerateFiles()
                .OrderByDescending(file => file.LastWriteTimeUtc)
                .FirstOrDefault();

            // 只认最近 10 分钟内新产生的报告，避免把历史崩溃误判为本次原因。
            if (newest is null || newest.LastWriteTimeUtc < DateTime.UtcNow.AddMinutes(-10))
                return null;

            return await ReadCrashFileAsync(newest.FullName);
        }
        catch (Exception exception)
        {
            Logger.Warning($"读取崩溃报告失败：{exception.Message}");
            return null;
        }
    }

    private static async Task<string> ReadCrashFileAsync(string path)
    {
        if (!path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase))
            return await File.ReadAllTextAsync(path);

        await using var file = File.OpenRead(path);
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip);
        return await reader.ReadToEndAsync();
    }

    private static bool IsProcessRunning(MinecraftProcess process)
    {
        try
        {
            return process.Process is { HasExited: false };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static bool IsProcessRunning(Process process)
    {
        try
        {
            return process is { HasExited: false };
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private static async Task LaunchBedrockAsync(TaskExecutionContext context, MinecraftInstance instance,
        TopLevel? topLevel, MinecraftLaunchOptions options, ManagedTask task,
        MinecraftLogSession logSession, TaskCompletionSource processExit, Action<Process> processStarted)
    {
        if (instance.BedrockConfig == null)
            throw new InvalidOperationException(CommonLanguageManager.Instance.launch_bedrockConfigMissing.CurrentValue());

        var placeholders = LaunchCustomization.BuildPlaceholders(instance, null, null, options);
        BedrockAuthentication? authentication = null;
        if (options.EnableBedrockAccountInjection && options.BedrockAccount is { } bedrockAccount)
        {
            context.SetRunning(CommonLanguageManager.Instance.launch_refreshingBedrockAccount.CurrentValue());
            // 基岩版支持「游戏启动后自行登录」：账户注入是可选增强。
            // 令牌过期或刷新失败时不阻断启动，降级为不注入，让游戏内 Microsoft 登录接管。
            try
            {
                var refreshedAccount = await new BedrockAuthenticationService().RefreshAsync(bedrockAccount,
                    context.CancellationToken);
                refreshedAccount.LastLoginTime = DateTime.Now;
                options.BedrockAccountRefreshed?.Invoke(bedrockAccount, refreshedAccount);
                placeholders["{player_name}"] = refreshedAccount.Gamertag;
                placeholders["{player_uuid}"] = refreshedAccount.Xuid;
                placeholders["{account_type}"] = "bedrock";
                authentication = new BedrockAuthentication(refreshedAccount.Gamertag, refreshedAccount.Xuid,
                    refreshedAccount.AccessToken, refreshedAccount.RefreshToken, refreshedAccount.ExpiresAt);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                Logger.Warning($"[MinecraftLaunch] Bedrock account refresh failed, falling back to in-game sign-in: {exception.Message}");
                authentication = null;
            }
        }

        await RunBeforeLaunchCommandAsync(context, topLevel, options, placeholders);
        context.SetRunning(CommonLanguageManager.Instance.launch_startingBedrockGame.CurrentValue());

        var factory = options.BedrockLauncherFactory ?? DefaultBedrockLauncherFactory
            ?? throw new PlatformNotSupportedException(CommonLanguageManager.Instance.launch_bedrockPlatformUnsupported.CurrentValue());

        var launcher = factory(instance.BedrockConfig);
        launcher.Authentication = authentication;
        launcher.LogReceived = (message, level) =>
        {
            var text = $"[MChub/Bedrock] {message}";
            var minecraftLevel = level switch
            {
                BedrockLogLevel.Debug => MinecraftLogLevel.Debug,
                BedrockLogLevel.Warning => MinecraftLogLevel.Warning,
                BedrockLogLevel.Error => MinecraftLogLevel.Error,
                _ => MinecraftLogLevel.Information
            };
            logSession.Add(new MinecraftLogEntry(text, minecraftLevel));
            switch (level)
            {
                case BedrockLogLevel.Debug: Logger.Debug(text); break;
                case BedrockLogLevel.Warning: Logger.Warning(text); break;
                case BedrockLogLevel.Error: Logger.Error(text); break;
                default: Logger.Info(text); break;
            }
        };
        launcher.UpdateProgress = (text, progress) =>
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (context.Task.IsTerminal)
                    return;

                context.SetRunning(text);
                context.ReportProgress(progress / 100.0);
            });
        };
        var processReported = 0;

        void ReportProcess(Process launchedProcess)
        {
            if (Interlocked.Exchange(ref processReported, 1) == 0)
                processStarted(launchedProcess);
        }

        launcher.ProcessStarted = ReportProcess;

        await launcher.Launch(context.CancellationToken);

        var process = launcher.GetProcess()
                      ?? throw new InvalidOperationException(CommonLanguageManager.Instance.launch_bedrockNoProcessInfo.CurrentValue());

        ObserveBedrockProcess(instance, topLevel, process, task, context, options, processExit);
        ReportProcess(process);
        OnGameProcessStarted(process, options, placeholders, false, instance);
        context.ReportProgress(1);
    }

    private static void ObserveBedrockProcess(MinecraftInstance instance, TopLevel? topLevel, Process process,
        ManagedTask task, TaskExecutionContext context, MinecraftLaunchOptions options,
        TaskCompletionSource processExit)
    {
        instance.Config.LastPlayTime = DateTime.Now;
        context.SetRunning(CommonLanguageManager.Instance.launch_watchingProcess.CurrentValue());
        instance.IncrementPlaySessions();
        instance.StartPlayTimer();

        process.Exited += (_, _) =>
        {
            instance.StopPlayTimer();
            Notice(topLevel, string.Format(CommonLanguageManager.Instance.launch_processExited.CurrentValue(), instance.InstanceName), NotificationType.Success);
            if (options.GameExited != null)
                Dispatcher.UIThread.Post(options.GameExited);
            processExit.TrySetResult();
        };
        process.EnableRaisingEvents = true;

        if (!IsProcessRunning(process))
        {
            instance.StopPlayTimer();
            processExit.TrySetResult();
        }
    }

    private static MinecraftLogLevel GetLogLevel(string line)
    {
        if (line.Contains("/FATAL]", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("/ERROR]", StringComparison.OrdinalIgnoreCase))
            return MinecraftLogLevel.Error;
        if (line.Contains("/WARN]", StringComparison.OrdinalIgnoreCase))
            return MinecraftLogLevel.Warning;
        if (line.Contains("/DEBUG]", StringComparison.OrdinalIgnoreCase))
            return MinecraftLogLevel.Debug;
        if (line.Contains("/TRACE]", StringComparison.OrdinalIgnoreCase))
            return MinecraftLogLevel.Trace;
        if (line.Contains("/INFO]", StringComparison.OrdinalIgnoreCase))
            return MinecraftLogLevel.Information;
        return MinecraftLogLevel.Other;
    }

    private static string GetEditionName(MinecraftInstance instance)
    {
        return instance.Type switch
        {
            MinecraftInstanceType.Java => CommonLanguageManager.Instance.launch_javaEdition.CurrentValue(),
            MinecraftInstanceType.Bedrock => CommonLanguageManager.Instance.launch_bedrockEdition.CurrentValue(),
            _ => "Minecraft"
        };
    }

    private static void Notice(TopLevel? topLevel, string message, NotificationType type)
    {
        if (topLevel == null)
            return;
        Dispatcher.UIThread.Post(() => topLevel.Notice(message, type));
    }

    private static void NoticeMissingJava(TopLevel? topLevel, MissingJavaVersionException exception)
    {
        if (topLevel == null)
            return;

        Dispatcher.UIThread.Post(() => topLevel.Notice(new NotificationOptions
        {
            Content = exception.Message,
            Type = NotificationType.Error,
            Expiration = TimeSpan.FromSeconds(10),
            OperateButtons =
            [
                new OperateButtonEntry(CommonLanguageManager.Instance.launch_downloadJava.CurrentValue(), _ =>
                {
                    OpenJavaDownloadPage?.Invoke();
                }, true)
            ]
        }));
    }

    private static void NotifyJavaReconcile(TopLevel? topLevel, JavaReconcileResult result)
    {
        foreach (var message in JavaRuntimeManager.BuildMessages(result))
            Notice(topLevel, message.Text, message.IsError ? NotificationType.Error : NotificationType.Information);
    }

    private static string GetFailureReason(Exception exception)
    {
        return exception switch
        {
            FileNotFoundException => CommonLanguageManager.Instance.launch_failureMissingFiles.CurrentValue(),
            UnauthorizedAccessException => CommonLanguageManager.Instance.launch_failureNoPermission.CurrentValue(),
            _ => exception.Message
        };
    }
}

public enum MinecraftLogLevel
{
    Trace,
    Debug,
    Information,
    Warning,
    Error,
    Other
}

public sealed record MinecraftLogEntry(string Text, MinecraftLogLevel Level);

public sealed class MinecraftLogSession
{
    private const int MaximumBufferedLogLines = 10_000;
    private readonly Queue<MinecraftLogEntry> _entries = new();
    private readonly object _syncRoot = new();

    public MinecraftLogSession(MinecraftInstance instance)
    {
        Instance = instance;
    }

    public MinecraftInstance Instance { get; }
    public event Action<MinecraftLogEntry>? LogReceived;

    internal void Add(MinecraftLogEntry entry)
    {
        lock (_syncRoot)
        {
            _entries.Enqueue(entry);
            if (_entries.Count > MaximumBufferedLogLines)
                _entries.Dequeue();
        }

        LogReceived?.Invoke(entry);
    }

    public IReadOnlyList<MinecraftLogEntry> GetEntries()
    {
        lock (_syncRoot)
        {
            return _entries.ToArray();
        }
    }
}

public sealed class MinecraftLaunchOptions
{
    public MinecraftAccount? Account { get; init; }
    public BedrockAccount? BedrockAccount { get; init; }
    public bool EnableBedrockAccountInjection { get; init; }
    public bool EnableGameOverlay { get; init; }
    public Action<Process, MinecraftInstance>? ShowGameOverlay { get; init; }
    public IReadOnlyList<JavaRuntimeEntry> JavaRuntimes { get; init; } = [];
    public IReadOnlyDictionary<int, string> JavaVersionDefaults { get; init; } = new Dictionary<int, string>();
    public int WindowWidth { get; init; }
    public int WindowHeight { get; init; }
    public bool IsFullscreen { get; init; }
    public int MaxMemory { get; init; }
    public bool AutoSetJavaHighPerformanceGpu { get; init; }
    public bool AutoOptimizeMemoryBeforeGameLaunch { get; init; }
    public bool SetChineseLanguageOnLaunch { get; init; }
    public string? WindowTitle { get; init; }
    public string? JvmArguments { get; init; }
    public string? BeforeLaunchCommand { get; init; }
    public string? AfterLaunchCommand { get; init; }
    public string? WrapperCommand { get; init; }
    public Action? GameStarted { get; init; }
    public Action? GameExited { get; init; }
    public Action<MinecraftAccount, MinecraftAccount>? AccountRefreshed { get; init; }
    public Action<BedrockAccount, BedrockAccount>? BedrockAccountRefreshed { get; init; }
    public Action<MinecraftLogSession>? OpenLog { get; init; }

    public Func<int, JavaInstallProgressHandler, CancellationToken, Task<JavaRuntimeEntry?>>? InstallMissingJava
    {
        get;
        init;
    }

    public Func<BedrockInstanceConfig, IBedrockLaunch>? BedrockLauncherFactory { get; init; }
    public IReadOnlyList<string> ResourceSourceRoots { get; init; } = [];
}

public sealed class MChubGameArgumentParser : IArgumentParser
{
    private readonly IArgumentParser _inner;
    private readonly IReadOnlyList<string> _extraGameArguments;

    public MChubGameArgumentParser(IArgumentParser inner, IReadOnlyList<string> extraGameArguments)
    {
        _inner = inner;
        _extraGameArguments = extraGameArguments;
    }

    public LaunchArguments Build(MinecraftContext context, LaunchConfig config)
    {
        var arguments = _inner.Build(context, config);
        if (_extraGameArguments.Count == 0)
            return arguments;

        return arguments with { GameArguments = [.. arguments.GameArguments, .. _extraGameArguments] };
    }
}
