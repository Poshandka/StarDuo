using System.Text;
using System.Xml;
using Compat = StardewModdingAPI.Framework.ModLoading.SpaceCoreCompatibility;

internal static class SaveXmlChecks
{
    internal static void Run(Action<bool, string> check)
    {
        const string head = "<?xml version=\"1.0\" encoding=\"utf-8\"?><save xmlns:xsi=\"http://www.w3.org/2001/XMLSchema-instance\">";
        string large = head + "<name>" + new string('菜', 49000) + "</name>";
        MemoryStream Input(string xml) => new(Encoding.UTF8.GetBytes(xml));
        byte[] Write(MemoryStream data, bool stream)
        {
            using var output = new MemoryStream();
            using (var writer = XmlWriter.Create(output))
            {
                if (stream)
                    check(Compat.TryWritePlainSave(data, writer), "plain SpaceCore save");
                else
                {
                    var doc = new XmlDocument();
                    doc.Load(data);
                    doc.WriteContentTo(writer);
                }
            }
            return output.ToArray();
        }
        foreach (var body in new[] { "<a>Mods_Plain</a>", "<a xsi:type='Object'>a&amp;b</a><b/>",
            "<a xml:space='preserve'>  </a> <b><![CDATA[<&]]></b><!--ok-->", "<x></x>\n<y>&#xD;tail</y>" })
        {
            var xml = large + body + "</save>";
            check(Write(Input(xml), true).SequenceEqual(Write(Input(xml), false)), "plain XML output identical");
        }
        foreach (var xml in new[] { head + "</save>", large + "<x/>", large + "<x xsi:type='Mods_T'/></save>",
            large + "<a><x xsi:type='&#77;ods_T'/></a></save>", large + "<x xsi:type='Mods&#95;T'/></save>" })
        {
            using var input = Input(xml);
            using var output = new MemoryStream();
            using var writer = XmlWriter.Create(output);
            check(!Compat.TryWritePlainSave(input, writer) && input.Position == 0 &&
                writer.WriteState == WriteState.Start && output.Length == 0, "fallback before writing, stream rewound");
        }
        var nested = new XmlDocument();
        nested.LoadXml(head + "<a/><x xsi:type='Mods_Outer'><k/><y xsi:type='Mods_Inner'/></x><z xsi:type='Mods_Last'/></save>");
        List<KeyValuePair<string, string>> removed = new();
        Compat.ExtractModNodes(nested, removed, "/1");
        check(removed.Select(v => v.Key).SequenceEqual(new[] { "/1/1/2", "/1/1/1/1", "/1/1/1" }) &&
            removed[0].Value.Contains("Mods_Last") && removed[1].Value.Contains("Mods_Inner") &&
            !removed[2].Value.Contains("Mods_Inner") && nested.DocumentElement!.ChildNodes.Count == 1,
            "original sibling indices and nested sidecar order");
    }
}
