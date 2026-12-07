namespace StarDuo.ModLibrary;

public enum ModListFilter { All, Selected, Disabled, Issues }

public sealed record ModCatalogEntry(ModState State, string Name, ModRuntimeView Runtime,
    string DependencyNames, string DependencyReport, string DependencyWarning)
{
    public ModPackage Package => State.Package;
    public string Title => Package.TitleWithNexusId(Name);
    public bool Selected => Package.Enabled && !Package.PendingDelete;
    public bool NeedsAttention => Selected && (Runtime.IsError || DependencyWarning.Length > 0);

    public bool Matches(ModListFilter filter, string[] words)
    {
        if (filter == ModListFilter.Selected && !Selected || filter == ModListFilter.Disabled && Selected
            || filter == ModListFilter.Issues && !NeedsAttention) return false;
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
            return new ModCatalogEntry(state, DisplayName(package), runtime,
                dependencies.Names, dependencies.Report, dependencies.Warning);
        }).OrderBy(entry => entry.Name, StringComparer.CurrentCultureIgnoreCase)
          .ThenBy(entry => entry.Package.UniqueID, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    internal static (string Names, string Report, string Warning) InspectDependencies(ModPackage package,
        Func<string, ModPackage?> installed, Func<string, ModLoadResult?> observed, Func<string, bool> selectedAtLaunch)
    {
        var names = new List<string>();
        var report = new List<string>();
        var warnings = new List<string>();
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
            string? minimum = package.Dependencies.FirstOrDefault(d => d.UniqueID.Equals(id, StringComparison.OrdinalIgnoreCase))?.MinimumVersion;
            if (string.Equals(id, package.ContentPackFor, StringComparison.OrdinalIgnoreCase))
                minimum ??= package.ContentPackMinimumVersion;
            // SMAPI handles unofficial/prerelease ordering. Plain release numbers
            // can be diagnosed in the manager even before the first game launch.
            if (problem is null && minimum is not null && dependency is not null &&
                Version.TryParse(dependency.Version, out var have) && Version.TryParse(minimum, out var need) &&
                new Version(have.Major, have.Minor, Math.Max(0, have.Build), Math.Max(0, have.Revision)) <
                new Version(need.Major, need.Minor, Math.Max(0, need.Build), Math.Max(0, need.Revision)))
                status = problem = "版本过低，已安装 " + dependency.Version;
            report.Add(id + (minimum is null ? "" : " ≥ " + minimum) + "：" + status);
            if (problem is not null) warnings.Add(name + "（" + problem + "）");
        }
        return (string.Join("、", names), string.Join("\n", report),
            warnings.Count == 0 ? "" : "所需依赖：" + string.Join("、", warnings));
    }
}
