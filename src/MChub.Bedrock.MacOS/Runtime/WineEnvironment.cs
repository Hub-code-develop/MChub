namespace MChub.Bedrock.MacOS;

/// <summary>
/// 由运行时树推导出启动 Windows GDK 版基岩版所需的 Wine 环境变量。
/// </summary>
public static class WineEnvironment
{
    /// <summary>
    /// 用 native 的 dxmt 模块覆盖 Wine 自带的 d3d11/d3d10/dxgi(D3D11 -> Metal);
    /// d3d12 走 vkd3d-proton,xgameruntime 走 WineGDK 的 XUser 实现。
    /// </summary>
    /// <remarks>
    /// 注意这里**不能**对 d3d11/d3d10core/dxgi 写 <c>=n</c>。DXMT 的这几个模块是用
    /// winebuild 链接 libwinecrt0 编出来的 builtin 风格 PE,一旦被强制成 native,
    /// Wine 的 load_dll 会直接返回 STATUS_DLL_NOT_FOUND,基岩版随后退回 OpenGL 并
    /// abort。正确做法是让它们以 builtin 身份出现在
    /// <c>wine/lib/wine/x86_64-windows</c> 里(见 assemble-runtime.sh),用默认的
    /// "builtin 优先"顺序加载。
    /// </remarks>
    private const string DllOverrides = "d3d12,d3d12core=n;xgameruntime=n,b";

    public static Dictionary<string, string> Create(McbeMacOSRuntime runtime, string prefixPath)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefixPath);

        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["WINEPREFIX"] = Path.GetFullPath(prefixPath),
            ["WINELOADER"] = runtime.WineBinary,
            ["WINESERVER"] = runtime.WineServerBinary,
            // 注意:Wine 找 native DLL 时走的是标准 Windows 搜索顺序(实例目录、
            // system32…),WINEDLLPATH 只影响 Wine 自己的 builtin 模块查找。DXMT
            // 的 PE 模块因此由 BedrockLaunch 复制到实例目录与前缀 system32,
            // 这里保留这些目录只是为了让 winebuild 的 builtin 解析不受影响。
            ["WINEDLLPATH"] = string.Join(Path.PathSeparator, new[]
            {
                runtime.WineWindowsLibraryDirectory,
                runtime.DxmtDirectory,
                runtime.Vkd3dProtonDirectory,
            }),
            ["WINEDLLOVERRIDES"] = DllOverrides,
            // MoltenVK 只在 unix 侧使用;指向 ICD 清单即可让 winevulkan 找到它。
            ["VK_ICD_FILENAMES"] = runtime.VulkanIcdManifest,
            ["VK_DRIVER_FILES"] = runtime.VulkanIcdManifest,
            // 关闭 Wine 的调试输出,避免与游戏的 stderr 混在一起。
            ["WINEDEBUG"] = "-all",
        };

        if (File.Exists(runtime.MoltenVkLibrary))
        {
            var existing = Environment.GetEnvironmentVariable("DYLD_FALLBACK_LIBRARY_PATH");
            var libraryDirectory = Path.GetDirectoryName(runtime.MoltenVkLibrary)!;
            environment["DYLD_FALLBACK_LIBRARY_PATH"] =
                string.IsNullOrEmpty(existing) ? libraryDirectory : $"{libraryDirectory}:{existing}";
        }

        return environment;
    }

    /// <summary>按 <paramref name="environment"/> 构造 <see cref="System.Diagnostics.ProcessStartInfo"/>。</summary>
    public static System.Diagnostics.ProcessStartInfo CreateStartInfo(
        McbeMacOSRuntime runtime, string prefixPath, string executable, string? arguments,
        string workingDirectory)
    {
        var startInfo = new System.Diagnostics.ProcessStartInfo
        {
            FileName = runtime.WineBinary,
            Arguments = string.IsNullOrWhiteSpace(arguments) ? $"\"{executable}\"" : $"\"{executable}\" {arguments}",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
        };

        foreach (var (key, value) in Create(runtime, prefixPath))
            startInfo.Environment[key] = value;

        return startInfo;
    }
}