using System.Reflection;
using StardewModdingAPI;
using StardewModdingAPI.Events;

namespace StarDuo.CaskStart;

// An optional SMAPI add-on. Does not replace either pack or edit its config.
public sealed class ModEntry : Mod
{
    public override void Entry(IModHelper helper)
    {
        helper.Events.GameLoop.GameLaunched += AfterFrameworkSetup;
    }

    [EventPriority(EventPriority.Low)]
    private void AfterFrameworkSetup(object? sender, GameLaunchedEventArgs e)
    {
        Helper.Events.GameLoop.GameLaunched -= AfterFrameworkSetup;
        bool Is(string id, string version) =>
            Helper.ModRegistry.Get(id)?.Manifest.Version.ToString() == version;
        if (!Is("DIGUS.CustomCaskMod", "1.6.3") || !Is("Digus.AdvancedCasksMod", "2.0.1")
            || !Is("Digus.AdvancedCasksForCustomCaskMod", "2.0.1"))
        {
            Monitor.Log("当前酒桶版本组合未验证，保留原有加载顺序。", LogLevel.Warn);
            return;
        }

        // On a fast resume the initial Data/Machines request can precede
        // tick 120 AND SaveLoaded. Ask CCM to load the real content packs
        // once after its normal GameLaunched handler has created DataLoader.
        // Let CCM itself build its rules, invalidate the cache and handle all
        // later reloads. Inserting empty MachineData would misroute its rules.
        var assembly = AppDomain.CurrentDomain.GetAssemblies()
            .SingleOrDefault(a => a.GetName().Name == "CustomCaskMod");
        var type = assembly?.GetType("CustomCaskMod.DataLoader");
        var load = type?.GetMethod("LoadContentPacksCommand", BindingFlags.Public | BindingFlags.Static,
            null, new[] { typeof(string), typeof(string[]) }, null);
        if (load?.ReturnType != typeof(void) ||
            type?.GetField("Helper", BindingFlags.Public | BindingFlags.Static)?.GetValue(null)
                is not IModHelper owner || !owner.ModRegistry.IsLoaded("DIGUS.CustomCaskMod"))
        {
            Monitor.Log("未找到就绪的酒桶注册入口，保留原有加载顺序。", LogLevel.Warn);
            return;
        }
        try
        {
            load.Invoke(null, new object[] { "config_reload_contentpacks_customcaskmod", Array.Empty<string>() });
            Monitor.Log("已在首次读档前调用酒桶内容包注册。", LogLevel.Trace);
        }
        catch (TargetInvocationException error)
        {
            Monitor.Log("提前加载酒桶失败，保留框架原本的重载流程。" + error.GetBaseException(), LogLevel.Error);
        }
    }
}
