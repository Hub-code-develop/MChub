using MChub.Core.App.Events;
using MChub.Core.Classes;
using MChub.Core.Const;
using MChub.Core.Minecraft;
using MChub.Core.Minecraft.Classes;
using MChub.Core.Services;

namespace MChub.Core.Minecraft.Services;

public static class MinecraftLaunchOptionsFactory
{
    public static MinecraftLaunchOptions Create(MinecraftInstance instance, Action<MinecraftLogSession>? openLog = null)
    {
        var javaConfig = instance.JavaConfig;
        var global = Data.ConfigEntry;

        // HMCL-style resolution: per-instance value wins, global is the fallback.
        // Nullable overrides mean "not customized by this instance" -> follow global.
        // String fields fall back when blank. No master gate: what the user sets takes effect.
        static string? Pick(string? instanceValue, string? globalValue) =>
            string.IsNullOrWhiteSpace(instanceValue) ? globalValue : instanceValue;

        var visibility = javaConfig?.OverrideMChubVisibleMode
                         ?? (instance.Config.MChubVisibleMode != MChubVisibleMode.NoOperation
                             ? instance.Config.MChubVisibleMode
                             : global.MChubVisibleMode);

        return new MinecraftLaunchOptions
        {
            Account = global.UsingMinecraftMinecraftAccount,
            BedrockAccount = global.UsingBedrockAccount,
            EnableBedrockAccountInjection = global.EnableBedrockAccountInjection,
            EnableGameOverlay = javaConfig?.OverrideGameOverlay ?? global.EnableGameOverlay,
            IsFullscreen = javaConfig?.OverrideFullscreen ?? global.EnableFullscreen,
            ShowGameOverlay = UiEvents.ShowGameOverlay,
            JavaRuntimes = global.JavaRuntimes,
            JavaVersionDefaults = global.JavaVersionDefaultPaths,
            WindowWidth = javaConfig?.MinecraftWindowWidth ?? global.MinecraftWindowWidth,
            WindowHeight = javaConfig?.MinecraftWindowHeight ?? global.MinecraftWindowHeight,
            MaxMemory = javaConfig?.EnableOverrideMaxMemory == true && javaConfig.MinecraftMaxMemory > 0
                ? javaConfig.MinecraftMaxMemory
                : global.MinecraftMaxMemory,
            AutoSetJavaHighPerformanceGpu = javaConfig?.OverrideHighPerformanceGpu ?? global.AutoSetJavaHighPerformanceGpu,
            AutoOptimizeMemoryBeforeGameLaunch = javaConfig?.OverrideOptimizeMemory ?? global.AutoOptimizeMemoryBeforeGameLaunch,
            SetChineseLanguageOnLaunch = javaConfig?.OverrideSetChineseLanguage ?? global.AutoSetChineseLanguage,
            WindowTitle = Pick(javaConfig?.OverrideMinecraftWindowTitle, global.OverrideMinecraftWindowTitle),
            JvmArguments = Pick(javaConfig?.JvmArgs, global.JvmArgs),
            BeforeLaunchCommand = Pick(javaConfig?.BeforeLaunchCommand, global.BeforeLaunchCommand),
            AfterLaunchCommand = Pick(javaConfig?.AfterLaunchCommand, global.AfterLaunchCommand),
            WrapperCommand = Pick(javaConfig?.PackagedCommand, global.PackagedCommand),
            GameStarted = () => MChubVisibilityService.OnGameStarted(visibility),
            GameExited = MChubVisibilityService.OnGameExited,
            AccountRefreshed = UpdateMicrosoftAccount,
            BedrockAccountRefreshed = UpdateBedrockAccount,
            OpenLog = openLog,
            InstallMissingJava = (version, progress, token) =>
                JavaAutoInstallCoordinator.EnsureAsync(version, progress, token),
            ResourceSourceRoots = ResolveResourceSourceRoots(instance)
        };
    }

    private static IReadOnlyList<string> ResolveResourceSourceRoots(MinecraftInstance instance)
    {
        var currentFolder = instance.FolderPath;
        try
        {
            return Data.ConfigEntry.MinecraftFolders
                .Where(folder => !string.Equals(folder.FolderPath, currentFolder, StringComparison.OrdinalIgnoreCase))
                .SelectMany(MinecraftResourceRoots.Resolve)
                .Where(path => Directory.Exists(path))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return [];
        }
    }

    private static void UpdateMicrosoftAccount(MinecraftAccount original, MinecraftAccount refreshed)
    {
        var accounts = Data.ConfigEntry.MinecraftAccounts;
        var index = accounts.IndexOf(original);
        if (index >= 0)
            accounts[index] = refreshed;
        Data.ConfigEntry.UsingMinecraftMinecraftAccount = refreshed;
    }

    private static void UpdateBedrockAccount(BedrockAccount original, BedrockAccount refreshed)
    {
        var accounts = Data.ConfigEntry.BedrockAccounts;
        var index = accounts.IndexOf(original);
        if (index >= 0) accounts[index] = refreshed;
        Data.ConfigEntry.UsingBedrockAccount = refreshed;
    }
}
