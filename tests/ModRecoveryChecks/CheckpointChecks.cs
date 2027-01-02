using System.Globalization;
using System.Text.Json;

internal static class CheckpointChecks
{
    public static void Run(string work, Action<bool, string> check)
    {
        string documents = Path.Combine(work, "CheckpointTests");
        string root = Path.Combine(documents, "Checkpoints");
        string latest = Path.Combine(root, "latest.json");
        string complete = Directory.CreateDirectory(Path.Combine(root, "Complete")).FullName;
        var start = new DateTime(2026, 1, 6, 12, 33, 0, DateTimeKind.Utc);
        string Generation(int i) => $"20260106T1233{i:D2}000-abcde000";
        string Folder(int i) => Path.Combine(complete, Generation(i));
        string Pending(int i) => Path.Combine(root, "Pending", Generation(i));

        CheckpointIndex.Record Stage(int i, ulong farm = 7)
        {
            string key = $"小月_{farm}";
            string folder = Pending(i);
            string save = Directory.CreateDirectory(Path.Combine(folder, "Saves", key)).FullName;
            File.WriteAllText(Path.Combine(save, key), $"farm {farm} save {i}");
            File.WriteAllText(Path.Combine(save, "SaveGameInfo"), "<Farmer><farmName>星露农场</farmName></Farmer>");
            File.WriteAllText(Path.Combine(save, "sidecar.json"), "{}");
            File.WriteAllText(Path.Combine(folder, "location.xml"), "<Farm/>");
            File.WriteAllText(Path.Combine(folder, "map.tbin"), "map");
            return new(1, farm, 1, "spring", 4, 1200, 0, "Farm", false, 50, 120, 0, 0, 100, 200,
                key, [], CheckpointIndex.Inventory(folder), start.AddSeconds(i));
        }
        void Save(int i, ulong farm = 7) => CheckpointIndex.Publish(root, Generation(i), Stage(i, farm));
        void Old(int i, ulong farm = 7)
        {
            var record = Stage(i, farm);
            File.WriteAllText(Path.Combine(Pending(i), "resume.json"), JsonSerializer.Serialize(record));
            Directory.Move(Pending(i), Folder(i));
        }
        bool Exactly(params int[] expected) =>
            Directory.GetDirectories(complete).ToHashSet(StringComparer.Ordinal).SetEquals(expected.Select(Folder));

        List<CheckpointIndex.HistoryItem> History() => CheckpointIndex.History(documents);
        check(History().Count == 0 && CheckpointIndex.LaunchOptions(documents) == default &&
              HomeCheckpoint.Read(documents) == null, "new player has no resume action");
        foreach (var (width, height) in new[] { (320, 548), (375, 647), (402, 778), (568, 320),
                 (756, 382), (834, 1166), (1210, 790) })
        foreach (bool resume in new[] { true, false })
        {
            var layout = new HomeLayout(width, height, resume);
            check(layout.Width <= width && (layout.Width - layout.ColumnGap) / 2 >= 128 &&
                  layout.LogoY + layout.LogoWidth / 3 + layout.SignHeight < layout.PrimaryY &&
                  layout.PrimaryHeight >= 44 && layout.PrimaryY + layout.PrimaryHeight <= layout.MenuY &&
                  (resume ? layout.MenuHeight >= 44 : layout.MenuHeight == 0) &&
                  layout.MenuY + layout.MenuHeight < layout.PairY && layout.PairHeight >= 44 &&
                  layout.PairY + layout.PairHeight < layout.FooterY && layout.FooterHeight >= 44 &&
                  layout.FooterY + layout.FooterHeight <= height,
                  $"standalone launch actions fit {width}x{height}, resume {resume}");
        }
        foreach (var (width, height) in new[] { (320, 548), (375, 647), (402, 778), (568, 320),
                 (756, 382), (834, 1166), (1210, 790) })
        foreach (bool receipt in new[] { true, false })
        foreach (bool cloud in new[] { true, false })
        {
            var layout = new HomeLayout(width, height, true);
            foreach (double size in new[] { layout.FooterHeight, Math.Clamp(58 * Math.Max(.76,
                         Math.Min(width / 530d, Math.Min(width, height) / 810d)), 44, 72) })
            {
                var footer = new HomeFooter(width, size, layout.FooterInset, receipt, cloud);
                check(footer.AuthorX >= (receipt ? footer.Edge + footer.Side : 0) &&
                      footer.AuthorX + footer.AuthorWidth <= (cloud ? footer.CloudX : footer.HelpX) + .001 &&
                      footer.CreditWidth >= 66 && footer.AuthorWidth >= footer.CreditWidth + 2 * size &&
                      footer.HelpX + size <= width && (!cloud || footer.CloudX + footer.Side <= footer.HelpX),
                      $"author plate, history, cloud and help fit {width}x{height}, {size}pt");
            }
        }
        Save(1);
        var card = HomeCheckpoint.Read(documents)!;
        var local = start.AddSeconds(1).ToLocalTime();
        string clock = local.ToString("HH:mm", CultureInfo.InvariantCulture);
        check(card is { Farm: "星露农场", Artwork: "CheckpointFarm", Location: "Farm" } && card.IsCurrent(documents) &&
              card.SavedTime(local) == "今天 " + clock && card.SavedTime(local.AddDays(1)) == "昨天 " + clock &&
              card.SavedTime(local.AddDays(2)) == local.ToString("yyyy/M/d HH:mm", CultureInfo.InvariantCulture) &&
              (card with { SavedUtc = default }).SavedTime(local) == "",
              "standalone shows the published farm and local save time, never the in-game clock");
        check(CheckpointIndex.LaunchOptions(documents, includeFarm: true) == (start.AddSeconds(1), "Farm", "星露农场") &&
              History() is [{ Latest: true, Farm: "星露农场" }], "one checkpoint has no earlier choice");
        check(CheckpointIndex.LaunchOptions(documents).Farm == null, "settings and warmup skip farm details");
        Save(2, 9);
        check(!card.IsCurrent(documents) && HomeCheckpoint.Read(documents)?.Generation == Generation(2),
              "an old home card no longer targets a newly published farm");
        Save(3);
        Save(4);
        check(Exactly(1, 2, 3, 4), "keep three checkpoints per farm, even with the same farmer name");
        string pointer = File.ReadAllText(latest);
        var rows = History();
        var third = rows.Where(item => item.Slot == "小月_7").ElementAt(2);
        check(rows.Count == 4 && rows.Single(item => item.Latest) == rows[0] &&
              CheckpointIndex.SelectedCheckpoint(root, third.Id)?.Folder == Folder(1) &&
              CheckpointIndex.SelectedCheckpoint(root, rows.Single(row => row.Slot == "小月_9").Id)?.Folder == Folder(2) &&
              File.ReadAllText(latest) == pointer,
              "pick exact third or other-farm entry without changing the pointer");
        check(CheckpointIndex.SelectedCheckpoint(root, null) == null &&
              CheckpointIndex.SelectedCheckpoint(root, "../Complete/" + third.Id) == null &&
              CheckpointIndex.SelectedCheckpoint(root, third.Id + "0") == null,
              "missing, redirected or mismatched selection never falls back");
        var changed = Stage(5);
        File.WriteAllText(Path.Combine(Pending(5), "map.tbin"), "bad");
        try { CheckpointIndex.Publish(root, Generation(5), changed); throw new Exception("Changed bytes accepted."); }
        catch (InvalidDataException) { }
        check(Exactly(1, 2, 3, 4) && File.ReadAllText(latest) == pointer, "verification failure leaves latest and history intact");
        Directory.CreateDirectory(latest + ".pending");
        try { Save(6); throw new Exception("Unexpected pointer update."); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Directory.Delete(latest + ".pending");
        check(File.ReadAllText(latest) == pointer && Exactly(1, 2, 3, 4) &&
              CheckpointIndex.LaunchOptions(documents, includeFarm: true) == (start.AddSeconds(4), "Farm", "星露农场") && History().SequenceEqual(rows),
              "failed pointer update does not prune or change recovery choices");
        Save(7);
        check(Exactly(2, 3, 4, 7), "next commit keeps the last three successful saves for that farm");
        check(CheckpointIndex.SelectedCheckpoint(root, third.Id) == null, "pruned selection cannot load another generation");
        check(string.CompareOrdinal(CheckpointIndex.NewGeneration(root, start), Generation(7)) > 0,
              "clock rollback cannot hide the previous checkpoints");

        string normal = Directory.CreateDirectory(Path.Combine(documents, "Saves", "小月_7")).FullName;
        string marker = Path.Combine(normal, "小月_7");
        File.WriteAllText(marker, "overnight");
        for (int i = 8; i <= 15; i++) Old(i);
        for (int i = 16; i <= 20; i++) Old(i, 9);
        string broken = Path.Combine(Folder(15), "map.tbin");
        File.WriteAllText(broken, "bad");
        string extra = Path.Combine(Folder(8), "keep.txt");
        File.WriteAllText(extra, "mine");
        File.WriteAllText(Path.Combine(Folder(9), "resume.json"), "{");
        string backup = Path.Combine(complete, "Backup");
        Directory.Move(Folder(10), backup);
        Save(21);
        check(Directory.Exists(backup) && Directory.Exists(Folder(9)) && File.ReadAllText(extra) == "mine" &&
              File.ReadAllText(marker) == "overnight" && Directory.Exists(Pending(5)),
              "leave unknown backups, malformed records, untracked files, pending writes and normal saves alone");
        check(!Directory.Exists(Folder(11)) && !Directory.Exists(Folder(12)) && Directory.Exists(Folder(13)) &&
              Directory.Exists(Folder(14)) && Directory.Exists(Folder(21)) && File.ReadAllText(broken) == "bad",
              "bad checksum does not displace either good fallback when trimming a legacy history");
        check(Directory.Exists(Folder(2)) && Enumerable.Range(16, 5).All(i => Directory.Exists(Folder(i))),
              "legacy history of a different farm is untouched");
        Save(22, 9);
        check(!Directory.Exists(Folder(2)) && !Directory.Exists(Folder(18)) && Directory.Exists(Folder(19)) &&
              Directory.Exists(Folder(20)) && Directory.Exists(Folder(22)) && Directory.Exists(Folder(13)) &&
              CheckpointIndex.LaunchOptions(documents, includeFarm: true) == (start.AddSeconds(22), "Farm", "星露农场") && History().Count == 6,
              "each farm trims its own backlog on its next successful commit");

        if (!OperatingSystem.IsWindows())
        {
            // Even a link with identical bytes and a matching manifest must not be pruned.
            string map = Path.Combine(Folder(13), "map.tbin");
            string target = Path.Combine(documents, "external-map");
            File.Move(map, target);
            File.CreateSymbolicLink(map, target);
            Save(23);
            check(File.Exists(map) && File.ReadAllText(target) == "map" && Directory.Exists(Folder(14)),
                  "linked files are left untouched and do not displace backups");
        }
        var wrong = Stage(24) with { FarmId = 77 };
        File.WriteAllText(Path.Combine(Pending(24), "resume.json"), JsonSerializer.Serialize(wrong));
        Directory.Move(Pending(24), Folder(24));
        Save(25);
        Save(26);
        Save(27);
        check(Directory.Exists(Folder(24)) && !Directory.Exists(Folder(21)) && !Directory.Exists(Folder(23)) &&
              Directory.Exists(Folder(25)) && Directory.Exists(Folder(26)) && Directory.Exists(Folder(27)),
              "only delete records matching both the save key and farm ID");
        var selected = History().First();
        File.AppendAllText(Path.Combine(Folder(27), "resume.json"), " ");
        check(CheckpointIndex.SelectedCheckpoint(root, selected.Id) == null, "reject a changed manifest");
        selected = History().First();
        File.WriteAllText(Path.Combine(Folder(27), "map.tbin"), "bad");
        check(CheckpointIndex.SelectedCheckpoint(root, selected.Id) == null &&
              History().Count(item => item.Slot == "小月_7") == 2 && History().All(item => !item.Latest),
              "skip altered and wrong-farm rows without labelling a different save as latest");

        string info = Path.Combine(Folder(27), "Saves", "小月_7", "SaveGameInfo");
        File.WriteAllText(info, "<Farmer><farmName>  小溪 &amp; 松林  </farmName></Farmer>");
        check(CheckpointIndex.LaunchOptions(documents, includeFarm: true).Farm == "小溪 & 松林",
              "home reads only the latest farm label, independently of recovery validation");
        foreach (string xml in new[] { "<broken", "<!DOCTYPE Farmer><Farmer><farmName>bad</farmName></Farmer>", "<Farmer/>" })
        {
            File.WriteAllText(info, xml);
            var launch = CheckpointIndex.LaunchOptions(documents, includeFarm: true);
            check(launch.Farm == null && launch.Location == "Farm" && launch.LatestUtc == start.AddSeconds(27),
                  "unreadable farm labels must not hide Continue or borrow a name from history");
        }
        File.Delete(info);
        check(CheckpointIndex.LaunchOptions(documents, includeFarm: true).Farm == null, "missing farm label");
        if (!OperatingSystem.IsWindows())
        {
            File.CreateSymbolicLink(info, Path.Combine(Folder(26), "Saves", "小月_7", "SaveGameInfo"));
            check(CheckpointIndex.LaunchOptions(documents, includeFarm: true).Farm == null, "never follow linked farm labels");
        }
    }
}
