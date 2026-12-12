#if PRECOMPILED_PC_CORE
using System.Reflection;
using Microsoft.Xna.Framework;
#if !MACOS_PC_CORE
using Microsoft.Xna.Framework.Input;
#endif
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;

/// <summary>Keep original menu objects for mods while the world owns its update/input.</summary>
internal static class CompanionMenus
{
    private static readonly FieldInfo Active=typeof(Game1).GetField("_activeClickableMenu",BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public)!;
    private static readonly List<Frame> frames=[];
    public static Func<IClickableMenu,bool>? Presented;
    public static bool RenderWorldDialogue {get;set;}
    public static bool ShowsWorldDialogue=>RenderWorldDialogue && Game1.activeClickableMenu is DialogueBox;
    public static IClickableMenu? Current=>Game1.activeClickableMenu??frames.LastOrDefault(frame=>!frame.Closed)?.Menu;
    public static bool Owns(IClickableMenu? menu)=>menu!=null&&Presented?.Invoke(menu)==true&&
        Game1.gameMode==3&&Game1.player!=null&&!Game1.eventUp&&Game1.currentMinigame==null&&
        !Game1.showingEndOfNightStuff&&!Game1.freezeControls&&menu.GetChildMenu()==null&&
        (menu is DialogueBox||menu is ItemGrabMenu storage&&(storage.context is Chest||storage.sourceItem is Chest));
    public static bool AllowsWorld=>Game1.activeClickableMenu==null||Owns(Game1.activeClickableMenu);
    public static object Diagnostic=>new {menu=Current?.GetType().Name,independent=Owns(Current),scopeDepth=frames.Count};

    public sealed class Frame(IClickableMenu menu,bool dialogue)
    {
        internal readonly IClickableMenu Menu=menu;
        internal readonly bool Dialogue=dialogue;
        internal bool Closed,Finished;
    }
    private static void SetRaw(IClickableMenu? value)=>Active.SetValue(null,value);
    private static Frame? Begin(bool update,GameTime? time=null)
    {
        var menu=Game1.activeClickableMenu;if(!Owns(menu))return null;
        if(update)
        {
            // Calling the vanilla menu update retains typing/transition logic;
            // world buttons are deliberately not sent to updateActiveMenu.
            Game1.PushUIMode();
            try { menu!.update(time!); }
            finally { Game1.PopUIMode(); }
            menu=Game1.activeClickableMenu;if(!Owns(menu))return null;
            if(!Game1.player.UsingTool)Game1.player.CanMove=true;
        }
        var frame=new Frame(menu!,Game1.dialogueUp);frames.Add(frame);
        // The public setter disposes the previous menu and halts the farmer.
        // A temporary visibility scope must preserve the object and its mutex.
        SetRaw(null);Game1.dialogueUp=false;return frame;
    }
    private static void Finish(Frame? frame)
    {
        if(frame==null||frame.Finished)return;frame.Finished=true;
        frames.Remove(frame);
        if(frame.Closed)return;
        var replacement=Game1.activeClickableMenu;
        if(replacement==null)
        {SetRaw(frame.Menu);Game1.dialogueUp=frame.Dialogue;return;}
        if(ReferenceEquals(replacement,frame.Menu))return;
        // A real world interaction may open a different menu during this step.
        // Close the old chest through its original cleanup before handing over.
        SetRaw(frame.Menu);
        try { CloseOriginal(frame.Menu,true); }
        finally { SetRaw(replacement); }
    }
    public static void UpdatePrefix(GameTime __0,out Frame? __state)
    {
#if !MACOS_PC_CORE
        // Game1.Update clears this timer *after* _update. Clear just the short
        // release before UpdateChatBox sees it. Do not suppress the button,
        // the user's chat keys, an existing text session, or the emote wheel.
        if (Game1.rightStickHoldTime > 0 && HostedInputDevices.IsStickChatRelease(
                Game1.rightStickHoldTime, Game1.emoteMenuShowTime,
                Game1.input.GetGamePadState().IsButtonDown(Buttons.RightStick)))
            Game1.rightStickHoldTime = 0;
#endif
        __state=Begin(true,__0);
    }
    public static void DrawPrefix(out Frame? __state)=>__state=ShowsWorldDialogue?null:Begin(false);
    public static void TimePrefix(out Frame? __state)=>__state=Begin(false);
    public static Exception? FinishFrame(Exception? __exception,Frame? __state)
    {Finish(__state);return __exception;}

    private static void CloseOriginal(IClickableMenu menu,bool emergency)
    {
        // Dialogue has additional global/NPC cleanup that exitThisMenu does
        // not perform. Leaving dialogueUp set disables movement afterwards.
        if(menu is DialogueBox dialogue){dialogue.closeDialogue();return;}
        if(emergency)menu.emergencyShutDown();
        if(ReferenceEquals(Game1.activeClickableMenu,menu))menu.exitThisMenu(false);
    }
    public static void CloseForSave()
    {
        if(Game1.activeClickableMenu is IClickableMenu menu)CloseOriginal(menu,true);
    }

    public static void Close(bool emergency=false)
    {
        var menu=Current;if(!Owns(menu))return;
        if(!emergency&&!menu!.readyToClose())return;
        var previous=Game1.activeClickableMenu;
        if(previous==null)SetRaw(menu);
        foreach(var frame in frames)if(ReferenceEquals(frame.Menu,menu))frame.Closed=true;
        CloseOriginal(menu!,emergency);
        if(previous==null&&ReferenceEquals(Game1.activeClickableMenu,menu))SetRaw(null);
    }
}
#endif
