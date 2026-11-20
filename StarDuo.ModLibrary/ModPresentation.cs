using System.Text.Json;

namespace StarDuo.ModLibrary;

public sealed record ModPreview(string File, int Crop, string Caption);
public sealed record ModPresentation(string Description, ModPreview? Preview);

public sealed partial class ModLibrary
{
    private readonly Dictionary<string,ModPresentation> presentation = new(StringComparer.Ordinal);

    // Package keys change when a mod is reimported. Only the list/details UI
    // asks for this metadata, so preparing mods at game launch does no artwork I/O.
    public ModPresentation GetPresentation(ModPackage package)
    {
        if(presentation.TryGetValue(package.Key,out var previous))return previous;
        string folder=Path.Combine(packages,package.Key);
        string description=package.UniqueID.ToUpperInvariant() switch {
            "POLTERGEISTER.SEASONALCUTECHARACTERS" => "村民会随季节和节日换装，对话头像也会一起变化。",
            "DAISYNIKO.EARTHYRECOLOUR" => "用柔和的大地色重绘道路、树林和室外地图。",
            "NYAPU.PORTRAITS" => "把村民的对话头像换成 Nyapu 绘制的像素肖像。",
            "PATHOSCHILD.CHESTSANYWHERE" => "在同一个界面打开不同地点的箱子，远程存取物品。",
            "ANNOSZ.UIINFOSUITE2" => "在游戏里查看每日运气、作物成长和工具升级等提示。",
            "PATHOSCHILD.CONTENTPATCHER" => "让内容包替换贴图、对话和游戏数据。许多美化 Mod 需要它。",
            "SPACECHASE0.GENERICMODCONFIGMENU" => "在游戏里调整支持此菜单的 Mod 设置。",
            _ => ""
        };
        ModPreview? preview=null;
        try {
            if(description.Length==0){
                string path=Path.Combine(folder,"manifest.json");
                if(!File.Exists(path))path=Directory.EnumerateFiles(folder).FirstOrDefault(p=>Path.GetFileName(p).Equals("manifest.json",StringComparison.OrdinalIgnoreCase))??path;
                if(new FileInfo(path) is {Exists:true,Length:<=1048576}){
                    using var doc=JsonDocument.Parse(File.ReadAllText(path),new JsonDocumentOptions{AllowTrailingCommas=true,CommentHandling=JsonCommentHandling.Skip});
                    var value=String(doc.RootElement,"Description")?.Trim()??"";
                    description=value.Length>512?value[..511]+"…":value;
                }
            }
            ModPreview? Find(string relative,int crop,string caption){
                var file=new FileInfo(Path.Combine(folder,relative));
                return file.Exists&&file.LinkTarget==null&&file.Length is >0 and <=16777216?new(file.FullName,crop,caption):null;
            }
            foreach(var file in new[]{"preview.png","preview.jpg","preview.jpeg","Preview.png","screenshot.png","cover.jpg","assets/preview.png","assets/preview.jpg"}){
                preview=Find(file,0,"作者预览");if(preview!=null)break;
            }
            preview??=package.UniqueID.ToUpperInvariant() switch{
                "POLTERGEISTER.SEASONALCUTECHARACTERS"=>Find("assets/Portraits/Abigail/Abigail_Spring.png",1,"阿比盖尔 · 春季头像"),
                "NYAPU.PORTRAITS"=>Find("assets/Abigail.png",1,"阿比盖尔 · 对话头像"),
                "DAISYNIKO.EARTHYRECOLOUR"=>Find("assets/TerrainFeatures/tree1_spring.png",2,"春季树木配色"),
                _=>null
            };
            preview??=Find("icon.png",0,"作者图标");
        } catch(Exception e) when(e is IOException or UnauthorizedAccessException or JsonException) { }
        return presentation[package.Key]=new(description,preview);
    }
}
