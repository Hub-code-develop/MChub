using System.Runtime.CompilerServices;
using MChub.Core.Classes;
using MChub.Core.Classes.Config;
using MChub.Core.Minecraft.Classes;

namespace MChub.Views.Pages.InstancePages;

/// <summary>
/// HMCL-style tri-state option bindings for the unified instance settings page.
/// Index 0 = follow global (null override), 1 = enabled, 2 = disabled.
/// Each setter writes the nullable override on JavaInstanceConfig; the config's
/// PropertyChanged is already observed by MinecraftInstance so it saves to disk.
/// </summary>
public partial class Properties
{
    private static bool? IndexToFlag(int index) => index switch
    {
        1 => true,
        2 => false,
        _ => null
    };

    private static int FlagToIndex(bool? flag) => flag switch
    {
        true => 1,
        false => 2,
        _ => 0
    };

    private void SetOverride(Action<bool?> setter, int value, [CallerMemberName] string? propertyName = null)
    {
        setter(IndexToFlag(value));
        OnPropertyChanged(propertyName);
    }

    // ---- Chinese language ----
    public int ChineseLanguageIndex
    {
        get => FlagToIndex(JavaConfig?.OverrideSetChineseLanguage);
        set => SetOverride(v => JavaConfig!.OverrideSetChineseLanguage = v, value);
    }

    // ---- Game overlay (Windows only in UI) ----
    public int GameOverlayIndex
    {
        get => FlagToIndex(JavaConfig?.OverrideGameOverlay);
        set => SetOverride(v => JavaConfig!.OverrideGameOverlay = v, value);
    }

    // ---- Fullscreen ----
    public int FullscreenIndex
    {
        get => FlagToIndex(JavaConfig?.OverrideFullscreen);
        set
        {
            SetOverride(v => JavaConfig!.OverrideFullscreen = v, value);
            OnPropertyChanged(nameof(FullscreenActive));
        }
    }

    public bool FullscreenActive => JavaConfig?.OverrideFullscreen ?? MChub.Core.Const.Data.ConfigEntry.EnableFullscreen;

    // ---- High-performance GPU ----
    public int HighPerfGpuIndex
    {
        get => FlagToIndex(JavaConfig?.OverrideHighPerformanceGpu);
        set => SetOverride(v => JavaConfig!.OverrideHighPerformanceGpu = v, value);
    }

    // ---- Memory optimization ----
    public int OptimizeMemoryIndex
    {
        get => FlagToIndex(JavaConfig?.OverrideOptimizeMemory);
        set => SetOverride(v => JavaConfig!.OverrideOptimizeMemory = v, value);
    }

    // ---- Launcher visibility (0 = global, 1..5 = enum indices) ----
    public int LauncherVisibilityIndex
    {
        get
        {
            var value = JavaConfig?.OverrideMChubVisibleMode;
            if (value.HasValue) return (int)value.Value + 1;
            var global = MChub.Core.Const.Data.ConfigEntry.MChubVisibleMode;
            return global == MChubVisibleMode.NoOperation ? 0 : (int)global + 1;
        }
        set
        {
            if (JavaConfig == null) return;
            JavaConfig.OverrideMChubVisibleMode = value <= 0
                ? null
                : (MChubVisibleMode)(value - 1);
            OnPropertyChanged();
        }
    }

    // ---- Resolution presets ----
    public sealed record ResolutionPreset(string DisplayName, int Width, int Height)
    {
        public override string ToString() => DisplayName;
    }

    public IReadOnlyList<ResolutionPreset> ResolutionPresets { get; } = new[]
    {
        new ResolutionPreset("854 x 480", 854, 480),
        new ResolutionPreset("1280 x 720", 1280, 720),
        new ResolutionPreset("1600 x 900", 1600, 900),
        new ResolutionPreset("1920 x 1080", 1920, 1080),
        new ResolutionPreset("2560 x 1440", 2560, 1440)
    };

    public ResolutionPreset? SelectedResolution
    {
        get
        {
            if (JavaConfig == null) return null;
            return ResolutionPresets.FirstOrDefault(p =>
                p.Width == JavaConfig.MinecraftWindowWidth && p.Height == JavaConfig.MinecraftWindowHeight);
        }
        set
        {
            if (JavaConfig == null || value is null) return;
            JavaConfig.MinecraftWindowWidth = value.Width;
            JavaConfig.MinecraftWindowHeight = value.Height;
            OnPropertyChanged();
            OnPropertyChanged(nameof(FullscreenActive));
        }
    }

    private JavaInstanceConfig? JavaConfig => Instance?.JavaConfig;
}
