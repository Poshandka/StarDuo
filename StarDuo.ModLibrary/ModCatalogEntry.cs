namespace StarDuo.ModLibrary;

public enum ModListFilter { All, Selected, Disabled, Issues, Updates }

public sealed record ModCatalogEntry(ModState State, string Name, ModRuntimeView Runtime,
    string DependencyNames, string DependencyReport, string DependencyWarning)
{
    public ModPackage Package => State.Package;
    public string Title => Package.TitleWithNexusId(Name);
    public string? AvailableVersion { get; init; }
    public string VersionLabel => AvailableVersion is null ? Package.Version : $"{Package.Version} → {AvailableVersion}";
    public bool Selected => Package.Enabled && !Package.PendingDelete;
    public bool NeedsAttention => Selected && (Runtime.IsError || DependencyWarning.Length > 0);

    public bool Matches(ModListFilter filter, string[] words)
    {
        if (filter == ModListFilter.Selected && !Selected || filter == ModListFilter.Disabled && Selected
            || filter == ModListFilter.Issues && !NeedsAttention
            || filter == ModListFilter.Updates && AvailableVersion is null) return false;
        if (words.Length == 0) return true;
        string title = Title;
        return words.All(word => title.Contains(word, StringComparison.OrdinalIgnoreCase)
            || Package.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
            || Package.UniqueID.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    private static string DisplayName(ModPackage package) => package.UniqueID.ToUpperInvariant() switch
    {
        "PATHOSCHILD.CHESTSANYWHERE" => "随处开箱",
        "PATHOSCHILD.CONTENTPATCHER" => "Content Patcher",
        "ANNOSZ.UIINFOSUITE2" => "UI Info Suite 2",
        "POLTERGEISTER.SEASONALCUTECHARACTERS" => "季节服装",
        "DAISYNIKO.EARTHYRECOLOUR" => "大地色重绘",
        "NYAPU.PORTRAITS" => "村民头像",
        _ => package.Name
    };

    public static ModCatalogEntry[] Build(IReadOnlyList<ModState> states, ModLaunchRecord? launch)
    {
        var installed = states.ToDictionary(s => s.Package.UniqueID, s => s.Package, StringComparer.OrdinalIgnoreCase);
        var observed = new Dictionary<string, ModLoadResult>(StringComparer.OrdinalIgnoreCase);
        if (launch is not null)
            foreach (var result in launch.Mods) observed.TryAdd(result.UniqueID, result);
        var selectedAtLaunch = new HashSet<string>(launch?.SelectedIDs ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        ModPackage? Installed(string id) => installed.GetValueOrDefault(id);
        ModLoadResult? Observed(string id) => observed.GetValueOrDefault(id);
        return states.Select(state =>
        {
            var package = state.Package;
            var dependencies = InspectDependencies(package, Installed, Observed, selectedAtLaunch.Contains);
            var runtime = ModDiagnosticView.Describe(package, launch, Observed, selectedAtLaunch.Contains);
            string WithChecks(string message) => state.PackageWarning.Length == 0 ? message
                : message.Length == 0 ? state.PackageWarning : message + "\n" + state.PackageWarning;
            // Previous launch reports are useful only for that exact installed release.
            string? update = null;
            if (!package.PendingDelete && package.ReplacedKeys is null &&
                Observed(package.UniqueID) is { AvailableVersion: { Length: > 0 and <= 48 } suggested } seen &&
                Release(package.Version) is { } installedVersion && installedVersion == Release(seen.Version) &&
                Release(suggested) > installedVersion)
                update = suggested;
            return new ModCatalogEntry(state, DisplayName(package), runtime,
                dependencies.Names, WithChecks(dependencies.Report), WithChecks(dependencies.Warning)) { AvailableVersion = update };
        }).OrderByDescending(entry => entry.Selected) // Both management views follow the next-launch checkboxes.
          .ThenBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
          .ThenBy(entry => entry.Package.UniqueID, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static Version? Release(string value)
    {
        if (value.Length == 0 || value.Any(c => c != '.' && (c < '0' || c > '9'))) return null;
        return Version.TryParse(value.Contains('.') ? value : value + ".0", out var v)
            ? new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision)) : null;
    }

    internal static (string Names, string Report, string Warning) InspectDependencies(ModPackage package,
        Func<string, ModPackage?> installed, Func<string, ModLoadResult?> observed, Func<string, bool> selectedAtLaunch)
    {
        var names = new List<string>();
        var report = new List<string>();
        var warnings = new List<string>();
        if (ModCompanion.For(package) is { } companion)
        {
            var pack = installed(companion.Id);
            string note = pack switch
            {
                null => "请导入作者发行包中的配套内容",
                { PendingDelete: true } => "待删除",
                _ when !companion.Matches(pack) => "组合未验证，建议核对作者配套版本 " + companion.Version,
                { Enabled: false } => "已停用，请一并启用",
                _ => ""
            };
            names.Add(companion.Id);
            report.Add("配套内容 " + companion.Id + "：" + (note.Length > 0 ? note : "已启用 " + pack!.Version));
            if (note.Length > 0) warnings.Add(companion.Id + "（" + note + "）");
        }
        if (ExpansionSet.For(package) is { } set)
        {
            foreach (var part in set)
            {
                if (part.Matches(package) || ModDiagnosticView.RequiredIDs(package).Contains(part.Id, StringComparer.OrdinalIgnoreCase))
                    continue;
                var other = installed(part.Id);
                var note = other == null ? "缺少配套组件，请导入同一完整发行包"
                    : other.PendingDelete ? "待删除"
                    : !ExpansionSet.Paired(set, package, part, other) ? "配套版本或前置不符，请核对完整包"
                    : !other.Enabled ? "已停用，重新勾选扩展可一起启用" : "";
                if (note.Length == 0) continue;
                names.Add(part.Id);
                report.Add("配套组件 " + part.Id + "：" + note);
                warnings.Add(part.Id + "（" + note + "）");
            }
        }
        foreach (string id in ModDiagnosticView.RequiredIDs(package))
        {
            var dependency = installed(id);
            string name = dependency is null ? id : DisplayName(dependency);
            names.Add(name);
            string? problem = null;
            string status;
            if (dependency is { PendingDelete: true }) status = problem = "待删除";
            else if (dependency is { Enabled: false }) status = problem = "已停用";
            else if (dependency is not null) status = "已安装 " + dependency.Version;
            else if (!selectedAtLaunch(id) && observed(id) is { } external) status = "启动时发现 " + external.Version;
            else status = problem = "未安装";
            // A parent may have two constraints. Only compare plain releases;
            // prerelease/unofficial ordering belongs to SMAPI.
            string? minimum = null;
            Version? need = null;
            void Require(string? value)
            {
                if (string.IsNullOrWhiteSpace(value)) return;
                minimum ??= value;
                if (Release(value) is { } v && (need is null || v > need)) (minimum, need) = (value, v);
            }
            foreach (var spec in package.Dependencies)
                if (spec.IsRequired && spec.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase)) Require(spec.MinimumVersion);
            if (id.Equals(package.ContentPackFor, StringComparison.OrdinalIgnoreCase)) Require(package.ContentPackMinimumVersion);
            if (problem is null && need is not null && dependency is not null && Release(dependency.Version) is { } have && have < need)
                status = problem = "版本过低，已安装 " + dependency.Version + "，至少需要 " + minimum;
            report.Add(id + (minimum is null ? "" : " ≥ " + minimum) + "：" + status);
            if (problem is not null) warnings.Add(name + "（" + problem + "）");
        }
        return (string.Join("、", names), string.Join("\n", report),
            warnings.Count == 0 ? "" : "所需依赖：" + string.Join("、", warnings));
    }
}
