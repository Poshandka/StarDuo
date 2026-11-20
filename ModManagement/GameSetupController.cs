using UIKit;
using UniformTypeIdentifiers;

namespace StarDuo.ModManagement;

public sealed class GameSetupController(string gameRoot,Action completed) : UIViewController
{
    private UIDocumentPickerViewController? picker;
    private UILabel? status;
    private UIButton? choose;
    public override void ViewDidLoad()
    {
        base.ViewDidLoad();Title="StarDuo";View!.BackgroundColor=UIColor.SystemBackground;
        var title=new UILabel{Text="StarDuo · PC 核心",Font=UIFont.BoldSystemFontOfSize(28),TextAlignment=UITextAlignment.Center};
        var explanation=new UILabel{Text="首次运行请选择 PC 1.6.15 资源包。\n资源只需安装一次，之后更新 App 可继续使用。\n安装完成后可管理 Mod 并开始游戏。",Lines=0,TextAlignment=UITextAlignment.Center};
        choose=UIButton.FromType(UIButtonType.System);choose.Configuration=UIButtonConfiguration.FilledButtonConfiguration;
        choose.SetTitle("选择资源包 ZIP",UIControlState.Normal);choose.TouchUpInside+=(_,_)=>Pick();
        status=new UILabel{Lines=0,TextAlignment=UITextAlignment.Center,TextColor=UIColor.SecondaryLabel};
        var stack=new UIStackView([title,explanation,choose,status]){Axis=UILayoutConstraintAxis.Vertical,Spacing=24,TranslatesAutoresizingMaskIntoConstraints=false};
        View.AddSubview(stack);
        NSLayoutConstraint.ActivateConstraints([stack.CenterXAnchor.ConstraintEqualTo(View.CenterXAnchor),stack.CenterYAnchor.ConstraintEqualTo(View.CenterYAnchor),stack.WidthAnchor.ConstraintLessThanOrEqualTo(480),stack.LeadingAnchor.ConstraintGreaterThanOrEqualTo(View.SafeAreaLayoutGuide.LeadingAnchor,24),stack.TrailingAnchor.ConstraintLessThanOrEqualTo(View.SafeAreaLayoutGuide.TrailingAnchor,-24)]);
    }
    private void Pick()
    {
        picker=new UIDocumentPickerViewController([UTTypes.Zip],asCopy:true);
        var imports=Path.Combine(Path.GetDirectoryName(gameRoot)!,"ResourceImports");
        if(Directory.Exists(imports))picker.DirectoryUrl=Foundation.NSUrl.FromFilename(imports);
        picker.DidPickDocumentAtUrls+=async(_,args)=>
        {
            var url=args.Urls.FirstOrDefault();if(url==null)return;
            bool access=url.StartAccessingSecurityScopedResource();choose!.Enabled=false;
            try
            {
                var progress=new Progress<double>(value=>status!.Text=$"正在安装资源 {value:P0}");
                await Task.Run(()=>GameResourceInstaller.Install(url.Path!,gameRoot,progress));
                status!.Text="资源安装完成";completed();
            }
            catch(Exception error){status!.Text=error.Message;}
            finally {if(access)url.StopAccessingSecurityScopedResource();choose.Enabled=true;}
        };
        PresentViewController(picker,true,null);
    }
}
