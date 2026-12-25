using System.IO.Compression;
using System.Text.Json;
using StarDuo.ModLibrary;

internal static class Compatibility
{
    public static void Run(string root, Action<bool,string> check)
    {
        ModLibrary Open(string name) => new(Path.Combine(root, name, "Library"), Path.Combine(root, name, "Mods"));
        var library = Open("base");
        ModCatalogEntry Row(string id) => ModCatalogEntry.Build(library.GetManagementStates(), null)
            .Single(row => row.Package.UniqueID == id);
        void Add(string id, string version = "1.0.0", string? parent = null, string[]? needs = null,
            string? json = null, string? asset = null, string? minimum = null, ModDependency[]? dependencies = null)
        {
            using var bytes = new MemoryStream();
            using (var zip = new ZipArchive(bytes, ZipArchiveMode.Create, true))
            {
                void Write(string name, string text)
                {
                    using var w = new StreamWriter(zip.CreateEntry(name).Open());
                    w.Write(text);
                }
                Write("manifest.json", JsonSerializer.Serialize(new {
                    UniqueID=id, Name=id, Version=version,
                    Dependencies=dependencies ?? needs?.Select(x=>new ModDependency(x)).ToArray(),
                    ContentPackFor=parent == null ? null : new {UniqueID=parent, MinimumVersion=minimum},
                    EntryDll=parent == null ? "test.dll" : null
                }));
                if (parent == null) Write("test.dll","not loaded");
                if (json != null) Write("content.json",json);
                if (asset != null) Write(asset,"test");
            }
            bytes.Position=0;
            library.ImportZip(bytes);
        }

        const string cp="Pathoschild.ContentPatcher";
        const string sve="FlashShifter.SVECode", sveMain="FlashShifter.StardewValleyExpandedCP",
            ftm="Esca.FarmTypeManager", cc="PeacefulEnd.CustomCompanions", space="spacechase0.SpaceCore";
        Add(sve, "1.15.10");
        check(Row(sve).DependencyWarning.Contains("FlashShifter.SVE-FTM"),"SVE code missing companion diagnosis");
        Add(cp); Add(ftm);
        Add(sveMain, "1.15.10", cp, json:"{}");
        Add("FlashShifter.SVE-FTM", "1.15.10", ftm);
        library.SetSelection(false);
        library.SetEnabled(sve,true);
        check(library.GetStates().All(s => s.Package.Enabled),"SVE code activates matching CP, FTM and installed loaders");
        library.SetEnabled("FlashShifter.SVE-FTM",false);
        library.ApplyBeforeGameStart();
        check(!Row("FlashShifter.SVE-FTM").Selected,"no forced SVE reactivation on launch");
        library=Open("rsv-set");
        Add(cp); Add(cc); Add(ftm); Add(space);
        Add("Rafseazz.RidgesideVillage","2.5.18",needs:new[]{cp,space});
        Add("Rafseazz.RSVCP","2.5.18",cp,json:"{}");
        Add("Rafseazz.RSVCC","2.5.17",cc,needs:new[]{space});
        Add("Rafseazz.RSVFTM","2.5.17",ftm);
        library.SetSelection(false);
        library.SetEnabled("Rafseazz.RidgesideVillage",true);
        check(library.GetStates().All(s => s.Package.Enabled),"RSV 2.5.18 activates matching 2.5.17 CC and FTM companions");
        library=Open("sve-versions");
        Add(sve, "1.15.10");
        Add(sveMain, "1.15.11", cp,json:"{}");
        library.SetSelection(false);
        library.SetEnabled(sve,true);
        check(!Row(sveMain).Selected && Row(sve).DependencyWarning.Contains("版本"), "do not pair mismatched SVE content");
        library=Open("normal");
        Add(cp);
        library.SetEnabled(cp, false);
        Add("Test.Middle", needs: new[]{"pathoschild.contentpatcher"});
        Add("Test.Target",parent:"Test.Middle");
        Add("Test.Other");
        check(Row(cp).Selected && Row("Test.Middle").Selected,"automatically enable required framework");
        var proposal=library.PreviewDisable(cp);
        check(proposal.Select(p=>p.UniqueID).ToHashSet().SetEquals([cp,"Test.Middle","Test.Target"]) && Row(cp).Selected,
            "recovery preview includes dependent content without mutation");
        Add("Test.New",parent:cp,json:"{}");
        bool refused=false;
        try { library.DisableConfirmed(cp,proposal); }
        catch (InvalidOperationException) { refused=true; }
        check(refused && Row(cp).Selected,"stale recovery proposal refused");
        library.DisableConfirmed(cp, library.PreviewDisable(cp));
        check(!Row(cp).Selected && !Row("Test.New").Selected && !Row("Test.Target").Selected && Row("Test.Other").Selected,
            "disable just selected Mod and dependency closure");
        ModCatalogEntry[] Catalog() => ModCatalogEntry.Build(library.GetManagementStates(), null);
        check(Catalog().First().Package.UniqueID == "Test.Other", "checked Mod precedes disabled dependencies");
        library.SetEnabled("Test.Target",true);
        check(Row(cp).Selected && Row("Test.Middle").Selected && !Row("Test.New").Selected,"restore required chain only");
        var sorted = Catalog();
        check(sorted.Select(row => row.Package.UniqueID).SequenceEqual([cp,"Test.Middle","Test.Other","Test.Target","Test.New"]),
            "selection refresh places re-enabled dependencies first and sorts names within each group");
        check(sorted.Where(row => row.Matches(ModListFilter.All, ["test."])).Select(row => row.Package.UniqueID)
                .SequenceEqual(["Test.Middle","Test.Other","Test.Target","Test.New"])
            && sorted.Single(row => row.Matches(ModListFilter.Disabled, [])).Package.UniqueID == "Test.New",
            "search preserves checked-first ordering and disabled filter");
        Add("Test.Empty",parent:cp);
        check(Row("Test.Empty").NeedsAttention && Row("Test.Empty").DependencyReport.Contains("content.json"),"missing CP definition");
        const string from = """{"Changes":[{"Action":"EditImage","FromFile":"assets/tile.png"}]}""";
        Add("Test.From",parent:cp,json:from);
        check(Row("Test.From").DependencyWarning.Contains("assets/tile.png"),"missing literal source");
        Add("Test.Case",parent:cp,json:from,asset:"Assets/Tile.PNG");
        check(!Row("Test.Case").NeedsAttention,"case-insensitive source");
        Add("Test.Lazy",parent:cp,json:"""
         {"Changes":[{"Action":"EditImage","When":{"Season":"spring"},"FromFile":"spring.png"},
            {"Action":"Load","FromFile":"{{Token}}.png"},{"Action":"Include","FromFile":"../other.json"},
            {"Action":"Load","Enabled":false,"FromFile":"skipped.png"}]}
        """);
        check(!Row("Test.Lazy").NeedsAttention,"conditional and dynamic sources deferred");
        Add("ofts.jojaExp","1.1.0");
        check(Row("ofts.jojaExp").DependencyWarning.Contains("objects.png"),"incomplete Joja shop");
        Add("jibb.minecarts","4.6.0",cp,json:"{}");
        Add("Jessebot.Tsunami","1.0.0",cp,json:"{}");
        check(Row("jibb.minecarts").DependencyWarning.Contains("洪水") && Row("Jessebot.Tsunami").NeedsAttention,
            "both conflicting map entries show warning");
        library.SetEnabled("Jessebot.Tsunami",false);
        check(!Row("jibb.minecarts").NeedsAttention && !Row("Jessebot.Tsunami").NeedsAttention,"conflict cleared after disabling");
        Add("alja.CCCB","3.1.0");
        check(Row("alja.CCCB").NeedsAttention,"no installed bundle data");
        Add("Test.Variant",parent:"alja.CCCB");
        check(!Row("alja.CCCB").NeedsAttention,"alternate bundle data allowed");

        // Both parts of the manifest can constrain the same dependency.
        Add("Versions.Low",parent:cp,json:"{}",minimum:"1.1",dependencies:[new(cp.ToLowerInvariant(),true,"1.0")]);
        Add("Versions.Lower",parent:cp,json:"{}",minimum:"1",dependencies:[new(cp,true,"1.2")]);
        check(Row("Versions.Low").DependencyWarning.Contains("至少需要 1.1") &&
              Row("Versions.Lower").DependencyWarning.Contains("至少需要 1.2"), "strictest mandatory release in either direction");
        Add("Versions.Optional",parent:cp,json:"{}",minimum:"1.0.0.0",dependencies:[new(cp,false,"9.0"),new("Not.Installed",false)]);
        check(!Row("Versions.Optional").NeedsAttention && !Row("Versions.Optional").DependencyReport.Contains("9.0"),
            "optional minimum ignored and omitted zero segments equivalent");
        Add("Versions.Custom","0.8-preview");
        Add("Versions.Unknown",parent:cp,json:"{}",minimum:"4.0-beta",dependencies:[new("Versions.Custom",true,"2.0")]);
        check(!Row("Versions.Unknown").NeedsAttention && Row("Versions.Unknown").DependencyReport.Contains("4.0-beta"),
            "unknown minimum and installed prerelease are left to SMAPI");

        Add("Assets.First",parent:cp,asset:"face.png",json:"""
            {"Changes":[{"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png"},
                        {"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png"}]}
            """);
        Add("Assets.Safe",parent:cp,asset:"face.png",json:"""
            {"Changes":[{"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png","When":{"Season":"spring"}},
                        {"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png","Enabled":false},
                        {"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png","Priority":"Low"},
                        {"Action":"Load","Target":"Portraits/Abigail","FromFile":"face.png","TargetLocale":"fr"},
                        {"Action":"EditImage","Target":"Portraits/Abigail","FromFile":"face.png"}]}
            """);
        check(!Row("Assets.First").NeedsAttention && !Row("Assets.Safe").NeedsAttention,
            "same pack, conditional, disabled, priority, locale and overlay loads are not conflicts");
        Add("Assets.Second",parent:cp,asset:"other.png",json:"""
            {"Changes":[{"Action":"Load","Target":" portraits\\ABIGAIL ","FromFile":"other.png"}]}
            """);
        check(Row("Assets.First").DependencyWarning.Contains("Assets.Second") &&
              Row("Assets.Second").DependencyWarning.Contains("Assets.First") &&
              Row("Assets.First").Selected && Row("Assets.Second").Selected && !Row("Assets.Safe").NeedsAttention,
              "case-normalized full loads warn both owners without changing selection");
        library.SetEnabled("Assets.First",false);
        check(!Row("Assets.Second").NeedsAttention && !Row("Assets.First").DependencyReport.Contains("Assets.Second"),
            "disabling a full load clears both warnings");

        foreach (var (owner,version,pack,pairVersion) in new[]
        {
            ("AlphaMeece.SkillRings","2.2.10","AlphaMeece.CP.SkillRings","2.2.9"),
            ("Arannya.Weapons.Boomerangs","2.2","Arannya.Weapons.Boomerangs.CP","2.0"),
            ("JohnPeters.DiagonalSprinkler","1.0.0","JohnPeters.DiagonalSprinklerCP","1.0.0"),
            ("JohnPeters.CraftableDiagonalFloors","0.9.1","JohnPeters.CraftableDiagonalFloorsCP","0.9.1")
        })
        {
            library=Open(owner);
            Add(cp);
            Add(owner,version);
            check(Row(owner).DependencyWarning.Contains(pack),"missing companion named for " + owner);
            Add(pack,pairVersion,cp,needs:[owner],json:"{}");
            library.SetEnabled(owner,false);
            library.SetEnabled(cp,false);
            check(library.SetSelection(true,[owner.ToLowerInvariant()]) == 3 &&
                Row(owner).Selected && Row(pack).Selected && Row(cp).Selected && !Row(owner).NeedsAttention &&
                !Row(owner).Package.Dependencies.Any(), "enable exact pair and framework without adding a cycle " + owner);
            library.SetEnabled(pack,false);
            library=Open(owner);
            if (!OperatingSystem.IsWindows()) library.ApplyBeforeGameStart();
            Add("Other");
            check(Row(owner).Selected && !Row(pack).Selected && Row(owner).NeedsAttention,
                "restart and unrelated import preserve manual companion choice " + owner);
            var affected=library.PreviewDisable(owner);
            library.DisableForRecovery(owner,affected);
            library=Open(owner);
            library.UndoRecovery(library.PreviewRecoveryUndo());
            check(Row(owner).Selected && !Row(pack).Selected && Row("Other").Selected,
                "recovery undo restores original choice, not a fresh opt-in " + owner);
            library.SetEnabled(owner,true);
            check(Row(pack).Selected && !Row(owner).NeedsAttention, "explicit re-enable after undo " + owner);
        }

        const string rings="AlphaMeece.SkillRings", companion="AlphaMeece.CP.SkillRings";
        library=Open("pack-first");
        Add(cp);
        Add(companion,"2.2.9",cp,json:"{}");
        library.SetEnabled(companion,false);
        Add(rings,"2.2.10");
        check(Row(companion).Selected, "new owner import opts in matching installed companion");
        library.Remove(companion);
        library.SetEnabled(rings,true);
        check(!Row(companion).Selected && Row(companion).Package.PendingDelete && Row(rings).DependencyWarning.Contains("待删除"),
            "pending deletion never resurrected");

        library=Open("different");
        Add(cp);
        Add(companion,"2.3.0",cp,json:"{}");
        library.SetEnabled(companion,false);
        Add(rings,"2.2.10");
        library.SetEnabled(rings,true);
        check(!Row(companion).Selected && Row(rings).DependencyWarning.Contains("组合未验证"),
            "unverified companion version stays off");
        library=Open("wrong-framework");
        Add("Other.Framework");
        Add(companion,"2.2.9","Other.Framework",json:"{}");
        library.SetEnabled(companion,false);
        Add(rings,"2.2.10");
        check(!Row(companion).Selected && Row(rings).NeedsAttention,
            "matching ID and version with a different content framework stays off");
        Add("JohnPeters.DiagonalSprinkler","1.0.1");
        check(!Row("JohnPeters.DiagonalSprinkler").NeedsAttention, "unknown owner version is not assigned a companion");
    }
}
