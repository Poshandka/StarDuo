namespace StarDuo.ModLibrary;

public sealed record ModRuntimeView(string Code, string Label, string Reason = "", string Details = "", bool IsError = false);

public static class ModDiagnosticView
{
    public static ModRuntimeView Describe(ModPackage package, ModLaunchRecord? launch) => Describe(package, launch,
        id => launch?.Mods.FirstOrDefault(mod => mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase)),
        id => launch?.SelectedIDs.Contains(id, StringComparer.OrdinalIgnoreCase) == true);

    internal static ModRuntimeView Describe(ModPackage package, ModLaunchRecord? launch,
        Func<string, ModLoadResult?> find, Func<string, bool> selected)
    {
        if (launch is null) return new("not-started", "尚未启动", "启动后显示 SMAPI 的实际结果");
        if (launch.SafeMode) return new("recovery", "恢复模式 · 本次未加载", "仅本次跳过用户模组，原勾选和存档保留");
        if (package.ReplacedKeys is not null)
            return new("update-pending", "新版尚未加载", "下次启动后显示新版本的实际结果");
        var result = find(package.UniqueID) ?? find("path:" + package.Key);
        if (result is null)
        {
            if (!selected(package.UniqueID))
                return new("not-selected", "本次未加载", "本次启动未选择此模组");
            return launch.ModsReady
                ? new("not-found", "未被 SMAPI 识别", "本次扫描没有找到这个 Mod，请检查文件和清单", IsError: true)
                : new("waiting", "等待 SMAPI 加载");
        }
        if (result.State == "skipped")
        {
            if (result.Version != package.Version)
                return new("update-pending", "新版尚未加载", "下次启动后显示新版本的实际结果");
            return result.Reason == "Trial" ? new("trial", "本次排查跳过", result.Details)
                : new("blocked", "启动前已跳过", result.Details, IsError: true);
        }
        string details = result.Details;
        if (result.LastError.Length > 0 && !details.Contains(result.LastError, StringComparison.Ordinal))
            details = details.Length == 0 ? result.LastError : details + "\n\n" + result.LastError;
        if (result.State == "entry-failed") return new("entry-failed", "初始化失败", "模组的启动方法抛出异常", details, true);
        if (result.State == "failed")
        {
            if (result.Reason == "MissingDependencies")
            {
                var missing = RequiredIDs(package).Where(id => find(id) is null).ToArray();
                return new("dependency-failed", missing.Length > 0 ? "缺少依赖" : "依赖不满足",
                    missing.Length > 0 ? "缺少：" + string.Join("、", missing) : "依赖版本不符、未启用或加载失败，见具体原因", details, true);
            }
            string reason = result.Reason switch
            {
                "Incompatible" when ModLibrary.BlockedTmxl(result.UniqueID, result.Version) => ModLibrary.TmxlHint,
                "Incompatible" => "游戏、SMAPI 版本或代码不兼容",
                "InvalidManifest" => "Mod 清单或入口文件无效",
                "Duplicate" => "发现重复的 Mod",
                "Obsolete" => "此模组已被标记为过时",
                "XnbMod" => "这是直接替换游戏文件的旧格式",
                "Malicious" => "SMAPI 拒绝加载此文件",
                _ => "SMAPI 未能加载此模组"
            };
            return new("load-failed", "加载失败", reason, details, true);
        }
        if (result.State == "api-failed") return new("api-failed", "已加载 · API 报错", "模组的对外接口初始化失败", details, true);
        if (result.State is "loaded" or "content-pack")
        {
            bool pack = result.State == "content-pack", error = result.LastError.Length > 0;
            return new(error ? "runtime-error" : pack ? "content-pack" : "loaded",
                (pack ? "内容包已注册" : "已加载") + (error ? " · 有报错" : ""),
                error ? "本次运行记录了错误，见具体原因" : pack ? "已交给内容框架读取，内容解析结果以框架报告为准" : "SMAPI 已完成加载和入口初始化",
                details, error);
        }
        return new(result.LastError.Length > 0 ? "observed-error" : "loading",
            result.LastError.Length > 0 ? "发现错误 · 状态待确认" : "正在加载", "", details, result.LastError.Length > 0);
    }

    public static IEnumerable<string> RequiredIDs(ModPackage package) => package.Dependencies
        .Where(dependency => dependency.IsRequired).Select(dependency => dependency.UniqueID)
        .Concat(package.ContentPackFor is { } parent ? new[] { parent } : Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase);

    public static string Dependencies(ModPackage package, IReadOnlyList<ModState> catalog, ModLaunchRecord? launch) =>
        ModCatalogEntry.InspectDependencies(package,
            id => catalog.FirstOrDefault(s => s.Package.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase))?.Package,
            id => launch?.Mods.FirstOrDefault(mod => mod.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase)),
            id => launch?.SelectedIDs.Contains(id, StringComparer.OrdinalIgnoreCase) == true).Report;
}
