using System;
using System.Collections.Generic;
using System.IO;
using System.Xml;

namespace StardewModdingAPI.Framework.ModLoading;

public static partial class SpaceCoreCompatibility
{
    // The only input is SpaceCore's freshly serialized in-memory XML. Never
    // infer the absence of Mod data from a previous day or a string search.
    public static bool TryWritePlainSave(MemoryStream input, XmlWriter output)
    {
        if (input.Position != 0 || input.Length < 128 * 1024 ||
            Environment.GetEnvironmentVariable("STARDUO_ORIGINAL_SAVE_XML") == "1")
            return false;
        var settings = new XmlReaderSettings
        {
            CloseInput = false, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null,
            IgnoreWhitespace = true
        };
        try
        {
            using var reader = XmlReader.Create(input, settings);
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.HasAttributes &&
                    reader.GetAttribute("xsi:type")?.StartsWith("Mods_", StringComparison.Ordinal) == true)
                    return false;
            }
        }
        catch (XmlException) { return false; }
        finally { input.Position = 0; }

        // Decide before touching the destination. A write failure must reach
        // the original save error handler, never retry over partial output.
        using var plain = XmlReader.Create(input, settings);
        output.WriteNode(plain, true);
        return true;
    }

    // SpaceCore writes child indices from the original document, with entries
    // ordered from right to left, descendants before parents. XmlNodeList[i]
    // walks the sibling list. On a large farm that made wide lists quadratic.
    public static bool ExtractModNodes(XmlNode root, List<KeyValuePair<string, string>> nodes, string prefix)
    {
        var indices = new List<int>();
        int first = nodes.Count;
        VisitChildren(root);
        nodes.Reverse(first, nodes.Count - first);
        return IsModNode(root);

        void VisitChildren(XmlNode parent)
        {
            int depth = indices.Count;
            indices.Add(0);
            for (XmlNode? child = parent.FirstChild; child is not null; indices[depth]++)
            {
                var next = child.NextSibling;
                if (IsModNode(child))
                {
                    int slot = nodes.Count;
                    nodes.Add(default);
                    if (child.HasChildNodes) VisitChildren(child);
                    nodes[slot] = new(prefix + "/" + string.Join("/", indices), child.OuterXml);
                    parent.RemoveChild(child);
                }
                else if (child.HasChildNodes) VisitChildren(child);
                child = next;
            }
            indices.RemoveAt(depth);
        }

        static bool IsModNode(XmlNode node) =>
            node is XmlElement { HasAttributes: true } && node.Attributes["xsi:type"]?.Value.StartsWith("Mods_", StringComparison.Ordinal) == true;
    }
}
