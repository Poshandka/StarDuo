using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley.ItemTypeDefinitions;
using StardewValley.Menus;
using StarDuo.ModRuntime;

// Real Steam types, already-loaded textures. This harness needs no graphics device.
static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
static void Set(object target, string field, object value) =>
    target.GetType().GetField(field, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)!
        .SetValue(target, value);
static void Check(bool ok, string label)
{
    if (!ok) throw new Exception(label);
}

var page = Empty<CollectionsPage>();
var item = Empty<ParsedItemData>();
var texture = Empty<Texture2D>();
var replacement = Empty<Texture2D>();
var rect = new Rectangle(32, 48, 16, 16);
Set(item, "Texture", texture);
Set(item, "LoadedTexture", true);
Set(item, "DefaultSourceRect", rect);
Set(item, "TextureName", "Mods/Example/Items");
Set(item, "ItemType", Empty<ObjectDataDefinition>());
Check(!CollectionIcons.CanDefer(page, item), "unbound");
Environment.SetEnvironmentVariable("STARDUO_COLLECTIONS", "legacy");
CollectionPageImages.Install();
Check(!CollectionIcons.CanDefer(page, item), "legacy");
Environment.SetEnvironmentVariable("STARDUO_COLLECTIONS", null);
CollectionPageImages.Install();
Check(CollectionIcons.CanDefer(page, item), "known item");
Set(item, "IsErrorItem", true);
Check(!CollectionIcons.CanDefer(page, item), "error item");
Set(item, "IsErrorItem", false);
Set(item, "TextureName", @"Maps\springobjects");
Check(!CollectionIcons.CanDefer(page, item), "stock sheet");
Set(item, "TextureName", "Mods/Example/Items");
var first = Empty<ClickableTextureComponent>();
var second = Empty<ClickableTextureComponent>();
var custom = Empty<ClickableTextureComponent>();
page.collections = new() { [0] = [[first, custom], [second]] };
foreach (var icon in new[] { first, second, custom }) CollectionIcons.Remember(icon, page, item);
custom.texture = replacement;
page.currentPage = -1;
CollectionIcons.BeforeDraw(page);
Check(first.texture == null, "invalid index");
page.currentPage = 0;
CollectionIcons.BeforeDraw(page);
Check(first.texture == texture && first.sourceRect == rect && first.startingSourceRect == rect, "visible icon");
Check(custom.texture == replacement && second.texture == null, "custom and hidden");
first.sourceRect = Rectangle.Empty;
page.currentPage = 1;
CollectionIcons.BeforeDraw(page);
page.currentPage = 0;
CollectionIcons.BeforeDraw(page);
Check(second.texture == texture && first.sourceRect == Rectangle.Empty, "paging and reuse");
long available = -1;
CollectionPageImages.Install(() => available);
var others = Enumerable.Range(0, 20).Select(_ => Empty<ClickableTextureComponent>()).ToList();
page.collections[0].Add(others);
foreach (var other in others) CollectionIcons.Remember(other, page, item);
CollectionIcons.BeforeDraw(page);
CollectionIcons.BeforeDraw(page);
Check(others.All(c => c.texture == null), "no spare budget");
available = 27;
CollectionIcons.BeforeDraw(page);
int n = others.Count(c => c.texture != null);
Check(n is > 0 and <= 8, "bounded slice");
CollectionIcons.BeforeDraw(page);
Check(others.Count(c => c.texture != null) == n, "one slice per frame");
page.currentPage = 2;
available = -1;
CollectionIcons.BeforeDraw(page);
Check(others.All(c => c.texture == texture), "jump completes before draw");
Console.WriteLine("PASS collection fallback, visibility, paging, replacements, headroom and per-frame bounds");

int batches = 0, drains = 0;
CollectionPageImages.Install(null, () => { batches++; return new FinishGroup(() => drains++); });
var icons = Enumerable.Range(0, 66).Select(_ => Empty<ClickableTextureComponent>()).ToList();
page.collections[0].Add(icons);
foreach (var icon in icons) CollectionIcons.Remember(icon, page, item);
CollectionIcons.BeforeDraw(page);
Check(batches == 0 && drains == 0, "no group while visiting an already loaded page");
page.currentPage = 3;
CollectionIcons.BeforeDraw(page);
Check(icons.All(c => c.texture == texture) && batches == 1 && drains == 1, "one group completes before draw");
CollectionIcons.BeforeDraw(page);
Check(batches == 1 && drains == 1, "no group on repeat draw");
Console.WriteLine("PASS collection upload scope");

sealed class FinishGroup(Action finish) : IDisposable
{
    public void Dispose() => finish();
}
