#if PRECOMPILED_PC_CORE
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using ObjCRuntime;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Objects;
using StardewValley.BellsAndWhistles;
using StardewValley.WorldMaps;
using StardewValley.TerrainFeatures;
#if !MACOS_PC_CORE
using UIKit;
#endif
using StarDuo.ModManagement;

/// <summary>The unchanged StarDuo frontend backed by the PC game's real objects.</summary>
internal sealed partial class PcCompanion : DrawableGameComponent
{
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ActionCallback(IntPtr name,long argument);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void InputCallback(ulong buttons,int lx,int ly,int rx,int ry);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void ImageCallback(IntPtr key);
    private static readonly ActionCallback OnAction=ReceiveAction;
    private static readonly InputCallback OnInput=ReceiveInput;
    private static readonly ImageCallback OnImage=ReceiveImage;
#if !MACOS_PC_CORE && !WINDOWS_DESKTOP
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] private delegate void RetryCheckpointCallback();
    private static readonly RetryCheckpointCallback OnRetryCheckpoint=ReceiveCheckpointRetry;
    [MonoPInvokeCallback(typeof(RetryCheckpointCallback))]
    private static void ReceiveCheckpointRetry()=>instance?.checkpoint.QueuePrevious();
#endif
    private static PcCompanion? instance;
    private static readonly FieldInfo MultiplayerField=typeof(Game1).GetField("multiplayer",BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!;
    private static readonly FieldInfo CapacityField=typeof(Multiplayer).GetField("playerLimit",BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
    private static readonly FieldInfo SelectedResponseField=typeof(DialogueBox).GetField("selectedResponse",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
    private static readonly MethodInfo FindSocialEntries=typeof(SocialPage).GetMethod("FindSocialCharacters",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
    private readonly ConcurrentQueue<(string Name,long Argument,long QueuedAt)> actions=new();
    private readonly CompanionModLibrary mods;
    private readonly PcModSettings modSettings = new();
    private readonly CompanionMapMarkers mapMarkers = new();
    private readonly ConcurrentQueue<string> imageRequests=new();
    private Dictionary<string,object?> state=new(), previousState=new();
    private SpriteBatch? batch;
    private Toolbar? touchToolbar;
    private Item? toolbarItem;
    private int toolbarSlot=-1,toolbarStack;
    private GameLocation? toolbarLocation;
    private Vector2? toolbarFinger;
#if !MACOS_PC_CORE
    [DllImport("__Internal",EntryPoint="starduo_toolbar_layout")]
    private static extern void ToolbarLayout(float x,float y,float width,float height,float step,int count);
    [DllImport("__Internal",EntryPoint="starduo_toolbar_bottom_fraction")]
    private static extern float ToolbarBottomFraction();
#endif
    private GameBitmapFont? bitmapFont;
    private Func<GameBitmapFont>? preparedFont;
    private SpriteFont? controlFont;
    private readonly Dictionary<string,object> controlTextSizes=new();
#if !MACOS_PC_CORE
    private IClickableMenu? quietPage;

    private IClickableMenu? QuietPage(IClickableMenu? menu)
    {
        if (!HostedFramePacing.ReduceMenuRate || visible || Game1.IsMultiplayer ||
            !HostedInputDevices.Active || !HostedInputDevices.HardwarePointerActive ||
            HostedInputDevices.TouchOwnsWorld || HostedInputDevices.Editing ||
            HostedInputDevices.PointerInteracting || Keyboard.GetState()!=default(KeyboardState) ||
            Game1.player.CursorSlotItem!=null || menu==null || menu.GetChildMenu()!=null) return null;

        // Never extend the idle interval to an arbitrary Mod menu or a child.
        if (menu is GameMenu gm && gm.GetType()==typeof(GameMenu) &&
            (uint)gm.currentTab < (uint)gm.pages.Count &&
            gm.pages[gm.currentTab] is InventoryPage inventory &&
            inventory.GetType()==typeof(InventoryPage) && inventory.GetChildMenu()==null)
            return inventory;
        return menu is ShopMenu shop && shop.GetType()==typeof(ShopMenu) && shop.heldItem==null ? shop : null;
    }
#endif
    // Older paired phones still request the Switch shoulder and menu legends.
    private static readonly string[] ControlLabels=["A","B","X","Y","LB","RB","LT","RT","LS","RS","Menu","View","L","R","ZL","ZR","L3","R3","+","−"];
    private RenderTarget2D? atlas;
#if !MACOS_PC_CORE
    private readonly InventoryAtlas inventoryAtlas=new();
    private RenderTarget2D? atlasPatch;
    private bool inventoryUploadFailed;
#endif
    private RenderTarget2D? calendarFrame;
    private RenderTarget2D? fishingFrame;
    private BobberBar? heldFishing;
    private bool capturingFishing;
#if !MACOS_PC_CORE
    private int observedTool = -1;
#endif
    private string calendarStamp = "";
    private string[] calendarDetails = [];
    private SocialPage? socialSource;
    private int previewPage=-1;
    private DialogueBox? parkedDialogue;
    private DialogueBox? touchedQuestion;
    private Response[]? touchedAnswers;
    private long parkedDialogueToken;
    private IClickableMenu? detached;
    private int page,ticks,lastIconHash;
    private int? lastAtlasHash;
    private long inventoryImageRevision;
    private long revision;
    private bool attached,localVisible,remoteVisible,dirty=true,pointerDown;
#if MACOS_PC_CORE
    private bool? localPauseWhenUnfocused;
#endif
    private bool visible=>localVisible||remoteVisible;
    private int pointerX,pointerY;
    private IKeyboardSubscriber? focusedText;
    private string inputBuffer = "";
    private long textSession;
    private int dialogueHash=int.MinValue;
    private bool dialogueAwaitingPublication;
    private object? uiHarmony;
    private bool originalChest;
    private ulong lastButtons;
    private ulong consumedButtons;
    private int craftHash=int.MinValue,craftResult,craftSelected;
    private long craftFrame,craftReceipt;
    private GameMenu? pendingInfoMenu;
    private int pendingInfoTick;
    private readonly MobileWorld world;
    private readonly MobileCheckpoint checkpoint;
    private readonly FarmHelpers helpers;
    private readonly FurnitureEditor furniture;
    private readonly GpuFrameReader roomReader=new();
    private sealed record RoomCapture(GameLocation Location,long SceneVersion,Rectangle Viewport,int Width,int Height,long Token,Color[]? Reference);
    private RoomCapture? roomPending;
    private long roomCaptureToken;
    private int roomDiscarded,roomChangesDuringDrag;
    private bool roomWasDragging;
    private bool roomResetRequested;
    private long roomHeldRevision;
    private bool? roomReferenceMatch;
    private Rectangle roomFrameViewport;
    private int roomFrameWidth,roomFrameHeight;
    private int roomFrameTick;
    private long roomSceneVersion=-1;
    private uint RoomSample
    {
        get
        {
            int index=roomFrameHeight/2*roomFrameWidth+roomFrameWidth/2;
            return roomFrameWidth>0&&(uint)index<(uint)roomReader.Pixels.Length?roomReader.Pixels[index].PackedValue:0;
        }
    }
    private bool suspended, backgroundSaveRequested;
    internal object MobileDiagnostic=>new {world=world.Diagnostic,checkpoint=checkpoint.Diagnostic,menus=CompanionMenus.Diagnostic,
        helpers=helpers.Diagnostic,furniture=furniture.Diagnostic,preview=new {reader=roomReader.Diagnostic,
            referenceMatch=roomReferenceMatch,discarded=roomDiscarded,changesDuringDrag=roomChangesDuringDrag,token=roomCaptureToken,sceneVersion=roomSceneVersion,sample=RoomSample},
        render=new {client=Game.Window.ClientBounds.ToString(),backbuffer=$"{GraphicsDevice.PresentationParameters.BackBufferWidth}x{GraphicsDevice.PresentationParameters.BackBufferHeight}",
            preferred=$"{Game1.graphics?.PreferredBackBufferWidth}x{Game1.graphics?.PreferredBackBufferHeight}",viewport=Game1.viewport.ToString(),ui=Game1.uiViewport.ToString()}};

    public PcCompanion(Game game, CompanionModLibrary mods, Func<bool>? coveredStartup = null, bool worldDialogueBubbles = false) : base(game)
    {
        this.mods=mods;
        mods.SettingsAvailable=modSettings.Available;mods.OpenSettings=modSettings.Open;
        mods.OpenRadianceTuner=modSettings.OpenTuner;
        instance=this;DrawOrder=int.MaxValue-1;
#if !MACOS_PC_CORE
        AppContext.SetData("Stardew.CompanionMapVisible", (Func<bool>)(() => visible && page == 1));
#endif
        world=new MobileWorld();checkpoint=new MobileCheckpoint(world, coveredStartup);checkpoint.Register();
#if !MACOS_PC_CORE && !WINDOWS_DESKTOP
        checkpoint.OfferRecovery=(loadingStarted,canRetry)=>NativeResumeFailure(loadingStarted?1:0,canRetry?OnRetryCheckpoint:null);
#endif
        helpers=new FarmHelpers();furniture=new FurnitureEditor();
        CompanionMenus.RenderWorldDialogue=worldDialogueBubbles;
        CompanionMenus.Presented=menu=>visible&&(menu is DialogueBox||!originalChest);
        NativeCallbacks(OnAction,OnInput,OnImage);
        GamePad.QueueHostedInput(new GamePadState(Vector2.Zero,Vector2.Zero,0,0,(Buttons)0));
#if !MACOS_PC_CORE
        GamePad.HostedStateFilter=state=>
        {
            if (world.CapturesMovePad(state)) return new GamePadState(Vector2.Zero,Vector2.Zero,0,0,(Buttons)0);
            DialoguePadState(ref state);
            return state;
        };
        GamePad.HostedVibrationSupported = index => ControllerCanRumble(index) != 0;
        GamePad.HostedVibration = (index,left,right,leftTrigger,rightTrigger) =>
            ControllerVibration(index,left,right,leftTrigger,rightTrigger) != 0;
#endif
        InstallPresentationHooks();
        game.Exiting+=(_,_)=>checkpoint.Save("game-exit");
    }
    private readonly Queue<Action> worldHooks=[];
#if STARDUO_NATIVE_UI && !MACOS_PC_CORE
    private bool checkedTouchMods;
    private Func<string,long,bool>? infoSuiteTouch;
#endif
    private bool drewFirstFrame;
    private void InstallPresentationHooks()
    {
        var assembly=AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(value=>value.GetName().Name=="0Harmony")??Assembly.Load("0Harmony");
        var harmony=assembly.GetType("HarmonyLib.Harmony",true)!;var patchType=assembly.GetType("HarmonyLib.HarmonyMethod",true)!;
        uiHarmony=Activator.CreateInstance(harmony,["StarDuo.NativePresentation"]);
        var patch=harmony.GetMethods().Single(method=>method.Name=="Patch"&&method.GetParameters().Length==5);
        void Install(MethodInfo original,object? prefix=null,object? postfix=null,object? finalizer=null,bool atLaunch=false,object? transpiler=null)
        {
            void Apply()=>patch.Invoke(uiHarmony,[original,prefix,postfix,transpiler,finalizer]);
#if MACOS_PC_CORE
            // SMAPI creates the desktop companion in GameLaunched, after the game loop has started.
            Apply();
#else
            if(atLaunch)Apply();else worldHooks.Enqueue(Apply);
#endif
        }
        foreach(var pair in new[]{(typeof(DialogueBox),nameof(DrawDialogue)),(typeof(ItemGrabMenu),nameof(DrawChest)),(typeof(BobberBar),nameof(DrawFishing))})
        {
            if(pair.Item1==typeof(DialogueBox) && CompanionMenus.RenderWorldDialogue)continue;
            var prefix=Activator.CreateInstance(patchType,[typeof(PcCompanion).GetMethod(pair.Item2,BindingFlags.Static|BindingFlags.Public)!]);
            object? after=null;
#if !MACOS_PC_CORE
            if (pair.Item1==typeof(ItemGrabMenu))
                after=Activator.CreateInstance(patchType,[typeof(HardwareMenuInput).GetMethod(nameof(HardwareMenuInput.DrawChestDrag))!]);
#endif
            Install(pair.Item1.GetMethod("draw",[typeof(SpriteBatch)])!,prefix,after);
        }
        void Prefix(MethodInfo original,MethodInfo handler,bool atLaunch=false)
            =>Install(original,Activator.CreateInstance(patchType,[handler]),atLaunch:atLaunch);
#if !MACOS_PC_CORE
        object HudPatch(string name)=>Activator.CreateInstance(patchType,[typeof(MobileHud).GetMethod(name)!])!;
        Install(typeof(DayTimeMoneyBox).GetMethod(nameof(DayTimeMoneyBox.draw),[typeof(SpriteBatch)])!,
            prefix:HudPatch(nameof(MobileHud.BeginClock)),postfix:HudPatch(nameof(MobileHud.DrawActions)),
            finalizer:HudPatch(nameof(MobileHud.EndClock)));
        foreach(var method in new[]{nameof(DayTimeMoneyBox.isWithinBounds),nameof(DayTimeMoneyBox.receiveLeftClick),nameof(DayTimeMoneyBox.performHoverAction)})
            Install(typeof(DayTimeMoneyBox).GetMethod(method,BindingFlags.DeclaredOnly|BindingFlags.Instance|BindingFlags.Public)!,
                prefix:HudPatch(nameof(MobileHud.ClockInput)));
        Install(typeof(HUDMessage).GetMethod(nameof(HUDMessage.draw))!,
            prefix:HudPatch(nameof(MobileHud.BeginMessage)),finalizer:HudPatch(nameof(MobileHud.EndMessage)));
        var instructionType=assembly.GetType("HarmonyLib.CodeInstruction",true)!;
        var resize=typeof(MobileHud).GetMethod(nameof(MobileHud.WorldWindowResize))!.MakeGenericMethod(instructionType);
        if(MobileHud.Tablet){
            foreach (var name in new[] { nameof(Toolbar.isWithinBounds), nameof(Toolbar.receiveLeftClick),
                nameof(Toolbar.receiveRightClick), nameof(Toolbar.performHoverAction) })
            {
                // The game checks the bounds before calling performHoverAction.
                // Both checks should see the same accepted hover sample.
                var handler = name is nameof(Toolbar.isWithinBounds) or nameof(Toolbar.performHoverAction)
                    ? nameof(MobileHud.ToolbarHover) : nameof(MobileHud.ToolbarPointer);
                Install(typeof(Toolbar).GetMethod(name, BindingFlags.DeclaredOnly|BindingFlags.Instance|BindingFlags.Public)!,
                    prefix:HudPatch(handler));
            }
            Install(typeof(ShopMenu).GetMethod(nameof(ShopMenu.performHoverAction))!,prefix:HudPatch(nameof(MobileHud.ShopHover)));
            Install(typeof(Game1).GetMethod(nameof(Game1.SetWindowSize))!,
                prefix:HudPatch(nameof(MobileHud.BeforeConfigResize)),
                postfix:HudPatch(nameof(MobileHud.AfterConfigResize)),
                transpiler:Activator.CreateInstance(patchType,[resize]));
            Install(typeof(ItemGrabMenu).GetMethod(nameof(ItemGrabMenu.gameWindowSizeChanged))!,
                prefix:HudPatch(nameof(MobileHud.BeforeChestResize)),postfix:HudPatch(nameof(MobileHud.AfterChestResize)));
        }
        else if(MobileCamera.FitZoomAtAllocation)
            Install(typeof(Game1).GetMethod(nameof(Game1.SetWindowSize))!,transpiler:Activator.CreateInstance(patchType,[resize]));
        var worldComposite=typeof(MobileCamera).GetMethod(nameof(MobileCamera.ReplaceWorldComposite))!.MakeGenericMethod(instructionType);
        Install(typeof(Game1).GetMethod("renderScreenBuffer",BindingFlags.Instance|BindingFlags.NonPublic)!,
            transpiler:Activator.CreateInstance(patchType,[worldComposite]));
        Install(typeof(Game1).GetMethod(nameof(Game1.ShouldDrawOnBuffer))!,
            postfix:Activator.CreateInstance(patchType,[typeof(MobileCamera).GetMethod(nameof(MobileCamera.KeepWorldBuffer))!]));
        Prefix(typeof(Game1).GetMethod(nameof(Game1.refreshWindowSettings))!,typeof(MobileCamera).GetMethod(nameof(MobileCamera.RefreshPinchViewport))!);
        var phoneToolbar=typeof(MobileHud).GetMethod(nameof(MobileHud.ToolbarFrame))!.MakeGenericMethod(instructionType);
        var socialClip=typeof(MobileHud).GetMethod(nameof(MobileHud.SocialPageClip))!.MakeGenericMethod(instructionType);
        var anchors=typeof(MobileHud).GetMethod(nameof(MobileHud.HudAnchors))!.MakeGenericMethod(instructionType);
        Install(typeof(DayTimeMoneyBox).GetMethod("updatePosition",BindingFlags.Instance|BindingFlags.NonPublic)!,
            transpiler:Activator.CreateInstance(patchType,[anchors]));
        Install(typeof(BuffsDisplay).GetMethod("updatePosition",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!,
            transpiler:Activator.CreateInstance(patchType,[anchors]));
        Install(typeof(SocialPage).GetMethod(nameof(SocialPage.draw),[typeof(SpriteBatch)])!,transpiler:Activator.CreateInstance(patchType,[socialClip]));
        Install(typeof(GameMenu).GetMethod(nameof(GameMenu.draw),[typeof(SpriteBatch)])!,
            postfix:Activator.CreateInstance(patchType,[typeof(ModMenuTab).GetMethod(nameof(ModMenuTab.Draw))!]));
        Install(typeof(GameMenu).GetMethod(nameof(GameMenu.performHoverAction))!,prefix:HudPatch(nameof(MobileHud.MenuHover)));
        Install(typeof(Game1).GetMethod("drawHUD",BindingFlags.Instance|BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic)!,
            prefix:HudPatch(nameof(MobileHud.CaptureHealthBar)),transpiler:Activator.CreateInstance(patchType,[anchors]));
        Install(typeof(Toolbar).GetMethod(nameof(Toolbar.draw),[typeof(SpriteBatch)])!,
            prefix:Activator.CreateInstance(patchType,[typeof(PcCompanion).GetMethod(nameof(BeginToolbarLayout))!]),
            transpiler:Activator.CreateInstance(patchType,[phoneToolbar]),
            finalizer:Activator.CreateInstance(patchType,[typeof(PcCompanion).GetMethod(nameof(EndToolbarLayout))!]));
#endif
#if MACOS_PC_CORE
        foreach(var original in typeof(Microsoft.Xna.Framework.Input.GamePad).GetMethods(BindingFlags.Public|BindingFlags.Static)
            .Where(method=>method.Name=="GetState"&&method.ReturnType==typeof(GamePadState)))
            Install(original,postfix:Activator.CreateInstance(patchType,[typeof(PcCompanion).GetMethod(nameof(DialoguePadState))!]),atLaunch:true);
#endif
        Prefix(typeof(Game1).GetMethod(nameof(Game1.didPlayerJustRightClick),[typeof(bool)])!,typeof(MobileWorld).GetMethod(nameof(MobileWorld.TouchActionPressed))!);
        Prefix(typeof(Character).GetMethod(nameof(Character.GetToolLocation),[typeof(bool)])!,typeof(MobileWorld).GetMethod(nameof(MobileWorld.ToolLocation))!);
        Prefix(typeof(Game1).GetMethod(nameof(Game1.pressUseToolButton))!,typeof(MobileWorld).GetMethod(nameof(MobileWorld.ControllerTool))!);
        Prefix(typeof(Game1).GetMethod("UpdateControlInput",BindingFlags.Instance|BindingFlags.NonPublic)!,typeof(MobileWorld).GetMethod(nameof(MobileWorld.NativeInputMode))!,atLaunch:true);
#if !MACOS_PC_CORE
        // Game1._update selects either updateActiveMenu or UpdateControlInput.
        // Use the stock menu's UI-mode scope, after SMAPI has sampled the mouse.
        const BindingFlags inputFlags=BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
        Prefix(typeof(Game1).GetMethod("drawMouseCursor",inputFlags)!,
            typeof(PcCompanion).GetMethod(nameof(BeforeWorldCursor))!);
        Prefix(typeof(Game1).GetMethod("updateActiveMenu",inputFlags)!,
            typeof(HardwareMenuInput).GetMethod(nameof(HardwareMenuInput.BeforeInput))!);
        Prefix(typeof(ItemGrabMenu).GetMethod(nameof(ItemGrabMenu.receiveLeftClick),[typeof(int),typeof(int),typeof(bool)])!,
            typeof(HardwareMenuInput).GetMethod(nameof(HardwareMenuInput.BeforeChestClick))!);
        Prefix(typeof(GameMenu).GetMethod(nameof(GameMenu.receiveKeyPress),[typeof(Keys)])!,
            typeof(HardwareMenuInput).GetMethod(nameof(HardwareMenuInput.BeforeMenuKey))!);
        Prefix(typeof(GameMenu).GetMethod(nameof(GameMenu.receiveLeftClick),[typeof(int),typeof(int),typeof(bool)])!,
            typeof(HardwareMenuInput).GetMethod(nameof(HardwareMenuInput.BeforeMenuClick))!);
        Prefix(typeof(Game1).GetMethod("pressActionButton",inputFlags)!,
            typeof(MobileWorld).GetMethod(nameof(MobileWorld.HardwareAction))!);
#endif
        var drawWorld=typeof(Game1).GetMethod("DrawWorld",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
        Install(drawWorld,postfix:Activator.CreateInstance(patchType,[typeof(MobileWorld).GetMethod(nameof(MobileWorld.DrawWorldMarker))!]));
        Prefix(typeof(StardewValley.Program).GetMethod(nameof(StardewValley.Program.GetSavesFolder))!,typeof(MobileCheckpoint).GetMethod(nameof(MobileCheckpoint.SavesFolder))!,atLaunch:true);
        Prefix(typeof(GameLocation).GetMethod(nameof(GameLocation.cleanupBeforeSave))!,typeof(MobileCheckpoint).GetMethod(nameof(MobileCheckpoint.CleanupLocation))!);
        Prefix(typeof(Game1).GetMethod(nameof(Game1.ExitToTitle))!,typeof(MobileCheckpoint).GetMethod(nameof(MobileCheckpoint.BeforeExit))!,atLaunch:true);
        var menuLayer=typeof(Game1).GetMethod("DrawMenu",BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic)!;
#if MACOS_PC_CORE
        Prefix(menuLayer,typeof(PcCompanion).GetMethod(nameof(DrawMenuLayer))!);
#else
        Install(menuLayer,prefix:HudPatch(nameof(MobileHud.BeginMenu)),finalizer:HudPatch(nameof(MobileHud.EndMenu)));
#endif
        Prefix(typeof(Game1).GetMethod("UpdateGameClock",BindingFlags.Static|BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public)!,typeof(FarmHelpers).GetMethod(nameof(FarmHelpers.ClockPrefix))!);
        Prefix(typeof(StardewValley.Object).GetMethod(nameof(StardewValley.Object.GetBoundingBox),Type.EmptyTypes)!,typeof(FurnitureEditor).GetMethod(nameof(FurnitureEditor.IgnoreSelectedBounds))!);
        var finalizer=Activator.CreateInstance(patchType,[typeof(CompanionMenus).GetMethod(nameof(CompanionMenus.FinishFrame))!]);
        foreach(var entry in new[]{("_update",nameof(CompanionMenus.UpdatePrefix)),("Draw",nameof(CompanionMenus.DrawPrefix))})
        {
            var original=typeof(Game1).GetMethods(BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public).Single(method=>method.Name==entry.Item1);
            var prefix=Activator.CreateInstance(patchType,[typeof(CompanionMenus).GetMethod(entry.Item2)!]);
            Install(original,prefix,finalizer:finalizer);
        }
        Install(typeof(Game1).GetMethod(nameof(Game1.shouldTimePass))!,
            Activator.CreateInstance(patchType,[typeof(CompanionMenus).GetMethod(nameof(CompanionMenus.TimePrefix))!]),finalizer:finalizer);
#if STARDUO_NATIVE_UI && !MACOS_PC_CORE && !WINDOWS_DESKTOP
        worldHooks.Enqueue(() =>
        {
            try
            {
                if (ItemFieldNames.Target(typeof(Netcode.NetFields), typeof(Netcode.INetSerializable)) is { } add)
                {
                    var labels = typeof(ItemFieldNames).GetMethod(nameof(ItemFieldNames.Replace))!.MakeGenericMethod(instructionType);
                    Install(add, transpiler: Activator.CreateInstance(patchType, [labels]), atLaunch: true);
                }
            }
            catch (Exception ex) { Console.WriteLine("Skipping item field labels: " + ex.GetType().Name); }
        });
        worldHooks.Enqueue(() =>
        {
            try
            {
                if (SaveBuffer.Target(typeof(SaveGame)) is { } move)
                {
                    var after = typeof(SaveBuffer).GetMethod(nameof(SaveBuffer.AfterMoveNext))!;
                    Install(move, postfix: Activator.CreateInstance(patchType, [after]), atLaunch: true);
                }
            }
            catch (Exception ex) { Console.WriteLine("Skipping save buffer hint: " + ex.GetType().Name); }
        });
#endif
    }
#if !MACOS_PC_CORE
    // The original toolbar uses this height for its bottom anchor and updates
    // its own hit boxes during draw. Scope the inset to that single menu.
    public static void BeginToolbarLayout(out int __state)
    {
        int height=Game1.uiViewport.Height;
        MobileHud.BeginToolbar();
        int inset=(int)Math.Ceiling(height*ToolbarBottomFraction());
        __state=inset>0?height:0;
        if(inset>0)Game1.uiViewport.Height=height-inset;
    }
    public static Exception? EndToolbarLayout(Exception? __exception,int __state)
    {
        if(__state>0)Game1.uiViewport.Height=__state;
        MobileHud.EndToolbar();
        return __exception;
    }
#endif
    public static bool DrawDialogue()=>instance?.visible!=true;
    public static void DialoguePadState(ref GamePadState __result)
    {
        if(instance==null||CompanionMenus.Current is not DialogueBox||!__result.IsButtonDown(Buttons.A))return;
#if MACOS_PC_CORE
        // Desktop controllers keep vanilla confirmation when the phone is not
        // holding A. Only the native callback's edge is owned by this adapter.
        if(((instance.lastButtons|instance.consumedButtons)&1)==0)return;
#endif
        Buttons buttons=0;
        foreach(Buttons button in Enum.GetValues(typeof(Buttons)))
            if(button!=Buttons.A&&((uint)button&((uint)button-1))==0&&__result.IsButtonDown(button))buttons|=button;
        // Confirmation is owned by ReceiveInput, including the press which
        // opened this dialogue. Vanilla must never repeat its held A state.
        __result=new GamePadState(__result.ThumbSticks.Left,__result.ThumbSticks.Right,__result.Triggers.Left,__result.Triggers.Right,buttons);
    }
    // DrawMenu dispatches SMAPI's menu-layer events even with no active menu.
    // Route that whole layer to the companion, including cached mod overlays.
    public static bool DrawMenuLayer()=>(CompanionMenus.ShowsWorldDialogue || !CompanionMenus.Owns(CompanionMenus.Current)) &&
        !(instance?.visible==true&&Game1.activeClickableMenu is BobberBar);
    public static bool DrawChest(ItemGrabMenu __instance)=>instance?.visible!=true||instance.originalChest||(__instance.context is not Chest&&__instance.sourceItem is not Chest);
    public static bool DrawFishing()=>instance?.visible!=true||instance.capturingFishing;
    [MonoPInvokeCallback(typeof(ActionCallback))] private static void ReceiveAction(IntPtr name,long argument)
    {
        QueueAction(Marshal.PtrToStringUTF8(name)??"",argument);
    }
    private static void QueueAction(string value,long argument)
    {
#if !MACOS_PC_CORE
        if (ModConfigNavigation.Applying && (value.StartsWith("menu.touch.",StringComparison.Ordinal) ||
            value is "native_side_close" or "native_pointer" or "world.tap")) return;
#endif
        instance?.actions.Enqueue((value,argument,value=="world.tap"?Stopwatch.GetTimestamp():0));
    }
    internal static void InterruptInput()
    {
        var owner=instance;if(owner==null)return;
        if(owner.suspended)return;owner.suspended=true;
#if !MACOS_PC_CORE
        owner.imageEpoch++;
        owner.world.InterruptMoveIt();
        owner.displayedCalendar=null;
#endif
        owner.world.InterruptCamera();owner.world.Cancel();owner.furniture.CancelTouch();owner.roomResetRequested=true;owner.roomReferenceMatch=null;
#if !MACOS_PC_CORE
        MobileCamera.ReleaseSpare();
#endif
    }
    internal static void Suspend()
    {
        InterruptInput();
        if (instance is not {} owner || owner.backgroundSaveRequested) return;
        owner.backgroundSaveRequested=true;
        owner.checkpoint.Save("background");
    }
    internal static void Resume()
    {
        if(instance is {} owner){owner.suspended=false;owner.backgroundSaveRequested=false;}
    }
    [MonoPInvokeCallback(typeof(ImageCallback))] private static void ReceiveImage(IntPtr key)
        =>instance?.imageRequests.Enqueue(Marshal.PtrToStringUTF8(key)??"");
    [MonoPInvokeCallback(typeof(InputCallback))] private static void ReceiveInput(ulong mask,int lx,int ly,int rx,int ry)
    {
        if(instance is PcCompanion owner)
        {
#if !MACOS_PC_CORE
            if(mask!=0||Math.Abs(lx)>8000||Math.Abs(ly)>8000)MobileHud.TouchMenu=null;
#endif
            owner.consumedButtons&=mask;
            if(CompanionMenus.Current is DialogueBox)
            {
                if((mask&1)!=0&&(owner.lastButtons&1)==0)
                {owner.actions.Enqueue(("native_dialogue_button",0,0));owner.consumedButtons|=1;}
            }
#if !MACOS_PC_CORE
            if((mask&2)!=0 && (owner.lastButtons&2)==0 && MobileMirror.TextureBackToken is > 0 and var token)
            {
                owner.actions.Enqueue(("native_texture_back",token,0));
                owner.consumedButtons|=2;
            }
            else
#endif
            if(CompanionMenus.Owns(CompanionMenus.Current)&&(mask&2)!=0)
            {
                if((owner.lastButtons&2)==0)
                {owner.actions.Enqueue(("native_side_close",0,0));owner.consumedButtons|=2;}
            }
            owner.lastButtons=mask;
            // A confirmation belongs to its original menu until the physical
            // button is released, even if that menu closes on this update.
            mask&=~owner.consumedButtons;
        }
        Buttons buttons=0;
        // Wire order is shared with previously released iPhone, Mac and Windows companions.
        Buttons[] mapping=[Buttons.A,Buttons.B,Buttons.Y,Buttons.X,Buttons.LeftStick,Buttons.RightStick,
            Buttons.LeftShoulder,Buttons.RightShoulder,Buttons.LeftTrigger,Buttons.RightTrigger,Buttons.Start,Buttons.Back,
            Buttons.DPadLeft,Buttons.DPadUp,Buttons.DPadRight,Buttons.DPadDown];
        for(int i=0;i<mapping.Length;i++)if((mask&(1UL<<i))!=0)buttons|=mapping[i];
        GamePad.QueueHostedInput(new GamePadState(new Vector2(lx/32767f,ly/32767f),new Vector2(rx/32767f,ry/32767f),
            (mask&256)!=0?1:0,(mask&512)!=0?1:0,buttons));
    }
    public override void Update(GameTime gameTime)
    {
        // Warm world-only hooks one at a time once the title is visible.
        // A direct save resume installs the rest before accepting game input.
        if(worldHooks.Count>0)
        {
            if(MobileWorld.Ready){while(worldHooks.TryDequeue(out var install))install();}
            else if(drewFirstFrame || checkpoint.IsRestoring)worldHooks.Dequeue()();
        }
        ticks++;
#if !MACOS_PC_CORE
        if((!attached || ticks%30==0) && Game.Services.GetService(typeof(UIViewController)) is UIViewController controller && controller.View?.Window!=null)
        {
            if (!attached) AttachDevices(controller.View);
            NativeAttach(controller.Handle);attached=true;
        }
#endif
        while(actions.TryDequeue(out var action))
        {
            // Pinch samples are absolute scales. Apply the most recent sample
            // before the next input event and keep begin/end ordering intact.
            if(action.Name=="camera.change")
                while(actions.TryPeek(out var next)&&next.Name=="camera.change"&&actions.TryDequeue(out next))
                    action=next;
            try { Handle(action.Name,action.Argument,action.QueuedAt); }
            catch(Exception error) { Console.WriteLine("[StarDuo UI] "+action.Name+": "+error); NativeNotice(error.Message); }
        }
#if STARDUO_NATIVE_UI && !MACOS_PC_CORE
        if (!checkedTouchMods && Ready)
        {
            checkedTouchMods = true;
            MobileVirtualKeyboard.Connect(Game);
            var icons = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "StardewModdingAPI")
                ?.GetType("StardewModdingAPI.Framework.ModLoading.InfoSuiteHud");
            Func<bool> mouse = static () => HostedInputDevices.MouseOwnsWorld;
            Func<Point> corner = MobileHud.ActionCorner;
            infoSuiteTouch = (Func<string,long,bool>?)icons?.GetMethod("Connect")?.Invoke(null, [mouse, corner]);
        }
#endif
#if !MACOS_PC_CORE
        HostedFramePacing.GameplayActive = !suspended && Game.IsActive && MobileWorld.Ready && Game1.activeClickableMenu == null;
        HostedFramePacing.AllowWorldSlices = HostedFramePacing.GameplayActive && Game1.multiplayerMode == 0 && !Game1.IsMultiplayer &&
            !Game1.eventUp && !Game1.fadeToBlack && Game1.locationRequest == null && Game1.currentMinigame == null &&
            HostedFrameMetrics.ScenePhase is "outdoor-world" or "indoor-world";
        if (HostedTimeline.Enabled && Ready)
        {
            int tool = Game1.player.CurrentToolIndex;
            if (observedTool >= 0 && tool != observedTool)
                HostedCompanionMetrics.Mark(HostedCompanionMetrics.Interaction.Tool);
            observedTool = tool;
        }
        bool worldReady = !suspended && Game.IsActive && MobileWorld.Ready;
        // RenderedWorld overlays can request a description for every rock on each draw.
        // Reuse only identical stock CJK regex tokens. Keep the original callbacks,
        // description providers, font metrics and wrapping live, including mod hooks.
        StarDuo.ModRuntime.MenuText.SetActive(worldReady &&
            (Game1.activeClickableMenu is GameMenu or ItemGrabMenu or ShopMenu ||
             Game1.currentLocation is StardewValley.Locations.MineShaft));
        bool mayReduce = worldReady && Game1.activeClickableMenu is not null and not BobberBar &&
            Game1.currentMinigame == null && (Game1.keyboardDispatcher?.Subscriber as TextBox)?.Selected != true;
        var pageAtRest = mayReduce ? QuietPage(Game1.activeClickableMenu) : null;
        HostedFramePacing.ObserveMenu(mayReduce, Environment.TickCount64, HostedInputDevices.PointerInteracting,
            pageAtRest != null && ReferenceEquals(pageAtRest,quietPage));
        quietPage = pageAtRest;
        MobileShader.FindLoadedShader();
        MobileShader.UpdateThermal(Game,suspended);
        HardwareMenuInput.ValidateMenu();
        MobileHud.Update(world);
#endif
        if(heldFishing!=null&&(!visible||!ReferenceEquals(heldFishing,Game1.activeClickableMenu)))
        {heldFishing=null;Mouse.QueuePointerInput(pointerX,pointerY,ButtonState.Released,false);}
        helpers.Update();furniture.Update();
        bool restoreBehindLoadingPage = !drewFirstFrame && checkpoint.CanStartBeforeFirstDraw;
        checkpoint.Update(drewFirstFrame || restoreBehindLoadingPage);
        if (restoreBehindLoadingPage && checkpoint.IsRestoring) Game.SuppressDraw();
        world.Update(gameTime);
        if(pendingInfoMenu!=null && ticks>pendingInfoTick)
        {
            if(Game1.activeClickableMenu!=pendingInfoMenu)pendingInfoMenu=null;
            else
            {
                int tab=pendingInfoMenu.pages.FindIndex(value=>value.GetType().FullName=="UIInfoSuite2.Options.ModOptionsPage");
                if(tab>=0){pendingInfoMenu.currentTab=tab;pendingInfoMenu.lastOpenedNonMapTab=tab;pendingInfoMenu=null;}
                else if(ticks-pendingInfoTick>60){pendingInfoMenu=null;NativeNotice("UI Info Suite 2 没有加入游戏菜单，请检查 SMAPI 日志。");}
            }
        }
#if !MACOS_PC_CORE
        MobileMirror.Update();
#endif
        var subscriber=Game1.keyboardDispatcher?.Subscriber;
        // Only the mobile Input Method Fix adapter opts custom Mod fields
        // into native IME. Standard game text boxes retain their own text.
        if(subscriber is not TextBox && subscriber!=null &&
           !(AppContext.TryGetSwitch("StarDuo.NativeModInput",out bool enabled) && enabled)) subscriber=null;
        if(subscriber?.Selected!=true)subscriber=null;
#if !MACOS_PC_CORE
        if (MobileHud.SuppressSearch(subscriber) && subscriber != null)
        {
            subscriber.Selected = false;
            subscriber = null;
        }
#endif
        if(subscriber!=focusedText)
        {
            focusedText=subscriber;textSession++;
#if !MACOS_PC_CORE
            HostedInputDevices.Editing = subscriber != null;
#endif
            inputBuffer="";
            NativeKeyboardFocus(subscriber==null?0:textSession,(subscriber as TextBox)?.Text??"");
        }
        if(ticks%(visible&&Game1.activeClickableMenu is BobberBar?2:6)==0)dirty=true;
        base.Update(gameTime);
    }
    private static bool Ready=>Game1.gameMode==3 && Game1.player!=null && Game1.currentLocation!=null;
    internal static bool FarmerCanMove => instance is { } owner && !owner.checkpoint.IsRestoring && Ready &&
        Game1.player.CanMove && Game1.activeClickableMenu == null && !Game1.eventUp &&
        !Game1.fadeToBlack && Game1.fadeToBlackAlpha <= 0 && !SaveGame.IsProcessing;
    internal static bool WaitingForStartupResume => instance?.checkpoint.WaitingForStartupResume == true;
    internal static bool IsRestoringCheckpoint => instance?.checkpoint.IsRestoring == true;
    internal static double? LastTapToMoveMilliseconds => instance?.world.LastTapToMoveMilliseconds;
    internal static IReadOnlyDictionary<string,double>? ResumeLoadSteps => instance?.checkpoint.LoadTimings;
    internal static object? ResumeOutcome => instance?.checkpoint.ResumeOutcome;
    private static ItemGrabMenu? CurrentChestMenu=>CompanionMenus.Current is ItemGrabMenu menu&&(menu.context is Chest||menu.sourceItem is Chest)?menu:null;
    private void Handle(string name,long argument,long queuedAt)
    {
#if STARDUO_NATIVE_UI && !MACOS_PC_CORE
        if (infoSuiteTouch?.Invoke(name, argument) == true)
        {
            if (name == "world.preview") world.CancelPointerWalk();
            return;
        }
#endif
        if(name=="hud.radiance"){modSettings.OpenTuner();dirty=true;return;}
#if !MACOS_PC_CORE
        if(name is "hud.journal" or "hud.menu"){MobileHud.Open(name,world);return;}
        if(name=="hud.dismiss"){MobileHud.Dismiss(argument);return;}
        if(name=="hud.mirrorBack"){MobileMirror.Back(argument);return;}
        if(name=="native_texture_back"){MobileMirror.BackTexture(argument);return;}
#endif
        if(name.StartsWith("toolbar.",StringComparison.Ordinal)){HandleToolbar(name,argument);return;}
        if(modSettings.Handle(name,argument)){dirty=true;return;}
        if(mods.Handle(name,argument)){dirty=true;return;}
        if(name.StartsWith("native_text", StringComparison.Ordinal))
        {
            // Return/Tab can move focus before UIKit sends the old field's final event.
            if(argument!=textSession || focusedText==null || !focusedText.Selected ||
                !ReferenceEquals(focusedText,Game1.keyboardDispatcher?.Subscriber)) return;
            if(name.StartsWith("native_text/", StringComparison.Ordinal))
            {
#if !MACOS_PC_CORE
                if (HostedInputDevices.Enabled && focusedText is ChatTextBox chat)
                    chat.setText(name[12..]); // Chat uses a list of snippets, not TextBox.Text.
                else
#endif
                if(focusedText is TextBox field) field.Text=name[12..];
                else
                {
                    // Non-TextBox subscribers expose input methods only. Use
                    // the difference of committed text for this session. Never
                    // deliver a suffix to another field after a focus change.
                    string next=name[12..];
                    int common=0;
                    while(common<next.Length && common<inputBuffer.Length && next[common]==inputBuffer[common])common++;
                    if(common>0 && char.IsHighSurrogate(next[common-1]))common--;
                    for(int n=inputBuffer.Length;n>common;n--)
                    {
                        if(!focusedText.Selected || !ReferenceEquals(focusedText,Game1.keyboardDispatcher?.Subscriber))return;
                        focusedText.RecieveCommandInput('\b');
                    }
                    if(common<next.Length && focusedText.Selected && ReferenceEquals(focusedText,Game1.keyboardDispatcher?.Subscriber))
                        focusedText.RecieveTextInput(next[common..]);
                    inputBuffer=next;
                }
            }
            else if(name=="native_text_done")
            {
#if !MACOS_PC_CORE
                MobileHud.FinishSearch(focusedText);
#endif
                focusedText.Selected=false;
            }
            else if(name=="native_text_return") focusedText.RecieveCommandInput('\r');
            else if(name=="native_text_tab") focusedText.RecieveCommandInput('\t');
            return;
        }
        if(name=="native_ui_visible")
        {
            localVisible=argument!=0;mods.KeepPresentedSurfaces(localVisible,remoteVisible);dirty=true;return;
        }
        if(name=="native_remote_presented")
        {
            remoteVisible=argument!=0;
            mods.KeepPresentedSurfaces(localVisible,remoteVisible);
#if WINDOWS_DESKTOP
            // A returning phone starts with an empty atlas and image cache.
            if(remoteVisible){previewPage=-1;dialogueHash=int.MinValue;previousState.Clear();}
#endif
#if MACOS_PC_CORE
            // The phone is an active controller even when the desktop window
            // has no keyboard focus. Restore the owner's pause setting once
            // the remote presentation lease ends.
            if(remoteVisible){localPauseWhenUnfocused??=Game1.options.pauseWhenOutOfFocus;Game1.options.pauseWhenOutOfFocus=false;}
            else if(localPauseWhenUnfocused is bool previous){Game1.options.pauseWhenOutOfFocus=previous;localPauseWhenUnfocused=null;}
#endif
            dirty=true;return;
        }
        if(name=="native_side_close"){CompanionMenus.Close();dirty=true;return;}
        if(name=="native_manual_walk"){world.Cancel();if(Ready)Game1.player.controller=null;return;}
        if(name=="native_aspect"||name.StartsWith("native_ui_")||name is "native_preview" or "native_suspended")return;
#if !MACOS_PC_CORE
        if(name.StartsWith("menu.touch.",StringComparison.Ordinal)){MobileHud.Touch(name,argument);dirty=true;return;}
#endif
        if(name=="native_pointer"||name=="native_pointer_release")
        {
            if(name=="native_pointer")
            {
#if !MACOS_PC_CORE
                if (!pointerDown) MobileMirror.FocusAt(argument);
#endif
                var bounds=Game.Window.ClientBounds;
                pointerX=(int)((ulong)argument>>32)*bounds.Width/65535;
                pointerY=(int)((ulong)argument&0xffff)*bounds.Height/65535;
                Mouse.QueuePointerInput(pointerX,pointerY,ButtonState.Pressed,pointerDown);pointerDown=true;
            }
            else { Mouse.QueuePointerInput(pointerX,pointerY,ButtonState.Released,false);pointerDown=false; }
            return;
        }
        if(name.StartsWith("host.press."))
        {
            var value=name[11..].ToUpperInvariant();Buttons button=value switch {"A"=>Buttons.A,"B"=>Buttons.B,"X"=>Buttons.Y,"Y"=>Buttons.X,"+"=>Buttons.Start,_=>Buttons.Back};
#if !MACOS_PC_CORE
            if(value=="B" && MobileMirror.TextureBackToken is > 0 and var token)
            {MobileMirror.BackTexture(token);return;}
#endif
            if(value=="B"&&CompanionMenus.Owns(CompanionMenus.Current))
            {CompanionMenus.Close();dirty=true;return;}
            if(value=="A"&&CompanionMenus.Current is DialogueBox dialogue)
            {AdvanceDialogue(dialogue,null);dirty=true;return;}
            GamePad.QueueHostedInput(new GamePadState(Vector2.Zero,Vector2.Zero,0,0,button));
            GamePad.QueueHostedInput(new GamePadState(Vector2.Zero,Vector2.Zero,0,0,(Buttons)0));return;
        }
        if(name.StartsWith("host.key.") && Enum.TryParse<Keys>(name[9..],out var key))
        { Keyboard.QueueHostedKey(key);return; }
        if(!Ready)return;
        if(name=="stardew_checkpoint"){checkpoint.Save("companion");dirty=true;return;}
        if(name=="native_dialogue_button" && Game1.activeClickableMenu is DialogueBox current)
        {
            AdvanceDialogue(current,null);dirty=true;return;
        }
        if(name=="native_question_begin"){
            touchedQuestion=CompanionMenus.ShowsWorldDialogue?Game1.activeClickableMenu as DialogueBox:null;
            touchedAnswers=touchedQuestion?.responses;
            return;
        }
        if(name is "native_question_choose" or "native_question_cancel"){
            var question=touchedQuestion;var answers=touchedAnswers;
            touchedQuestion=null;touchedAnswers=null;
            if(name=="native_question_cancel" || question==null || Game1.activeClickableMenu!=question || !question.isQuestion ||
                answers is not {Length:>0} || answers!=question.responses || question.responseCC==null ||
                question.characterIndexInDialogue<question.getCurrentString().Length-1)return;
            var point=new Point((int)(((ulong)argument>>32)*(double)Game1.uiViewport.Width/65535d),
                (int)((argument&0xffff)*Game1.uiViewport.Height/65535d));
            int index=question.responseCC.FindIndex(option=>option.bounds.Contains(point));
            if(index>=0 && index<answers.Length)AdvanceDialogue(question,point,index);
            return;
        }
        if(world.Handle(name,argument,queuedAt))return;
        if(helpers.Handle(name,argument)||furniture.Handle(name,argument,page)){dirty=true;return;}
        if(name=="mod.info_suite")
        {
            var menu=new GameMenu();
            // The mod adds its page on SMAPI's MenuChanged event, after the
            // game observes the newly assigned active menu on its next update.
            Game1.activeClickableMenu=menu;pendingInfoMenu=menu;pendingInfoTick=ticks;return;
        }
        if(name=="dialogue_resume")
        {
            if(parkedDialogue==null || Game1.activeClickableMenu!=parkedDialogue || argument!=parkedDialogueToken)return;
            parkedDialogue=null;dirty=true;return;
        }
        if(name=="dialogue_browse")
        {
            if(Game1.activeClickableMenu is not DialogueBox conversation || parkedDialogue!=null ||
                (uint)((ulong)argument>>32)!=(uint)revision)return;
            int destination=(int)(argument&0xffff);
            if(destination is not (0 or 1 or 3 or 4 or 7))return;
            parkedDialogue=conversation;parkedDialogueToken=revision;
            name="stardew_page";argument=destination;
        }
        if(name=="stardew_page")
        {
            if((int)argument!=0&&CurrentChestMenu!=null)CompanionMenus.Close(true);
            if((int)argument!=6)furniture.Reset();
            if((int)argument!=4)socialSource=null;
            page=(int)argument;detached=null;previewPage=-1;lastAtlasHash=null;dirty=true;return;
        }
        if(name.StartsWith("stardew_bag_"))
        {
            if((uint)((ulong)argument>>32)!=(uint)revision)return;
            int index=(int)(argument&0xffff);
            if(index<0||index>=Game1.player.Items.Count)return;
            var items=Game1.player.Items;var item=items[index];
            switch(name)
            {
                case "stardew_bag_equip":Game1.player.CurrentToolIndex=index;break;
                case "stardew_bag_move":
                    int target=(int)((argument>>16)&0xffff);
                    if(target>=items.Count||target==index)break;
                    MoveInventorySlot(index,target);
                    break;
                case "stardew_bag_organize":ItemGrabMenu.organizeItemsInList(items);break;
                case "stardew_bag_merge":
                    for(int i=0;i<items.Count;i++)for(int j=i+1;j<items.Count;j++)
                        if(items[i]!=null&&items[j]!=null&&items[i].canStackWith(items[j]))
                        { items[j].Stack=items[i].addToStack(items[j]);if(items[j].Stack==0)items[j]=null; }
                    break;
                case "stardew_bag_split":
                    if(item==null||item.Stack<2)break;
                    int empty=Enumerable.Range(0,items.Count).FirstOrDefault(i=>items[i]==null,-1);
                    if(empty<0)break;var half=item.getOne();half.Stack=item.Stack/2;item.Stack-=half.Stack;items[empty]=half;break;
                case "stardew_bag_trash_stack":
                    if(item!=null&&item.canBeTrashed()){Utility.trashItem(item);items[index]=null;}break;
                case "stardew_bag_drop_stack":
                    DropInventorySlot(index);
                    break;
            }
            lastAtlasHash=null;dirty=true;return;
        }
        if(name is "dialogue_continue" or "dialogue_answer" or "dialogue_choose")
        {
            if((uint)((ulong)argument>>32)!=(uint)revision||Game1.activeClickableMenu is not DialogueBox dialogue||parkedDialogue==dialogue)return;
            bool question=Field<bool>(dialogue,"isQuestion");
            if(question!=(name!="dialogue_continue"))return;
            int x=(int)(argument&0xffff),y=(int)((argument>>16)&0xffff);
            int? choice=null;
            if(question)
            {
                int index=name=="dialogue_choose"?(int)(uint)argument:
                    Field<List<ClickableComponent>>(dialogue,"responseCC")?.FindIndex(region=>region.bounds.Contains(x,y))??-1;
                if(Field<Response[]>(dialogue,"responses") is not { } answers || (uint)index>=(uint)answers.Length)return;
                choice=index;
            }
            AdvanceDialogue(dialogue,name=="dialogue_choose"?null:new Point(x,y),choice);dirty=true;return;
        }
        if(name.StartsWith("menu_"))
        {
            if((uint)((ulong)argument>>32)!=(uint)revision)return;
            var menu=detached??Game1.activeClickableMenu;if(menu==null||menu==parkedDialogue)return;
            int x=(int)(argument&0xffff),y=(int)((argument>>16)&0xffff);
            if(menu is ItemGrabMenu storage && (storage.context as Chest??storage.sourceItem as Chest) is Chest box)
            {
#if !MACOS_PC_CORE
                HardwareMenuInput.CancelChest(storage);
#endif
                var items=box.GetItemsForPlayer();
                if(name=="menu_take")
                {
                    int index=(y-192)/64*12+x/64;
                    if(y>=192&&index>=0&&index<items.Count&&items[index]!=null)
                    {
                        var item=items[index];box.grabItemFromChest(item,Game1.player);
                        var remainder=Game1.player.addItemToInventory(item);
                        if(remainder!=null)box.addItem(remainder);
                    }
                }
                if(name=="menu_store")
                {
                    int index=y/64*12+x/64;
                    if(index>=0&&index<Game1.player.Items.Count&&Game1.player.Items[index] is Item item)
                        Game1.player.Items[index]=box.addItem(item);
                }
                if(name=="menu_fill")storage.FillOutStacks();
                if(name=="menu_organize_chest")ItemGrabMenu.organizeItemsInList(items);
                lastAtlasHash=null;dirty=true;
                if(name is "menu_take" or "menu_store" or "menu_fill" or "menu_organize_chest")return;
            }
            if(name=="menu_down")menu.receiveLeftClick(x,y,true);
            if(name=="menu_up")menu.releaseLeftClick(x,y);
            if(name=="menu_drag")menu.leftClickHeld(x,y);
            if(name is "menu_split_one" or "menu_split_half")menu.receiveRightClick(x,y,true);
            if(name=="menu_scroll_up")menu.receiveScrollWheelAction(120);
            if(name=="menu_scroll_down")menu.receiveScrollWheelAction(-120);
            dirty=true;return;
        }
        if(name=="stardew_chest_full"){originalChest=argument!=0;dirty=true;return;}
        if(name=="stardew_craft_one")
        {
            if(page!=24||(uint)((ulong)argument>>32)!=(uint)craftFrame)return;
            var recipes=Game1.player.craftingRecipes.Keys.OrderBy(x=>x).ToArray();int i=(int)(uint)argument;
            if(i<0||i>=recipes.Length)return;
            craftSelected=i;craftReceipt++;craftResult=4;
            var recipe=new CraftingRecipe(recipes[i],false);
            if(!recipe.doesFarmerHaveIngredientsInInventory())craftResult=2;
            else if(!Game1.player.couldInventoryAcceptThisItem(recipe.createItem()))craftResult=3;
            else
            {
                // Execute vanilla's crafting transaction, including quest,
                // achievement and mod hooks, rather than only consuming items.
                var crafting=new CraftingPage(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height);
                var pages=Field<List<Dictionary<ClickableTextureComponent,CraftingRecipe>>>(crafting,"pagesOfCraftingRecipes")!;
                for(int p=0;p<pages.Count;p++)
                {
                    var component=pages[p].FirstOrDefault(pair=>pair.Value.name==recipes[i]).Key;
                    if(component==null)continue;
                    typeof(CraftingPage).GetField("currentCraftingPage",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)!.SetValue(crafting,p);
                    typeof(CraftingPage).GetMethod("clickCraftingRecipe",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)!.Invoke(crafting,[component,true]);
                    var held=Field<Item>(crafting,"heldItem");
                    if(held!=null)
                    {
                        var remainder=Game1.player.addItemToInventory(held);
                        typeof(CraftingPage).GetField("heldItem",BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Instance)!.SetValue(crafting,remainder);
                        if(remainder!=null)crafting.emergencyShutDown();
                    }
                    craftResult=1;break;
                }
            }
            dirty=true;return;
        }
        if(name=="fishing_hold"||name=="fishing_release")
        {
            if(name=="fishing_hold")
            {
                if(argument!=revision||!visible||Game1.activeClickableMenu is not BobberBar bar)return;
                heldFishing=bar;
            }
            else heldFishing=null;
            Mouse.QueuePointerInput(pointerX,pointerY,heldFishing!=null?ButtonState.Pressed:ButtonState.Released,false);return;
        }
        if(!name.StartsWith("native_"))NativeNotice("PC 核心暂未接入此操作："+name);
    }
    private void Put(string key,object? value)=>state["stardew."+key]=value;
    private void Rect(string key,Rectangle value)
    { Put(key+".x",value.X);Put(key+".y",value.Y);Put(key+".w",value.Width);Put(key+".h",value.Height); }
    private void PublishState()
    {
        if (state.Count == previousState.Count)
        {
            bool changed = false;
            foreach (var pair in state)
                if (!previousState.TryGetValue(pair.Key, out var old) || !Equals(old, pair.Value))
                { changed = true; break; }
            if (!changed) return;
        }
#if !MACOS_PC_CORE
        long started=HostedTimeline.Start();
#endif
        string json=JsonSerializer.Serialize(state);
        NativePublish(json);
#if !MACOS_PC_CORE
        HostedTimeline.Finish(HostedTimeline.Kind.StatePublish,started,json.Length,state.Count);
#endif
    }
    private static void MoveInventorySlot(int from,int to) =>
        InventoryTouch.MoveSlot(Game1.player.Items,from,to);
    private static void DropInventorySlot(int slot)
    {
        var item=Game1.player.Items[slot];
        if(item?.canBeDropped()!=true)return;
        var origin=Game1.player.Position+new Vector2(256,0);
        Game1.createItemDebris(item,origin,1,Game1.currentLocation);
        Game1.player.Items[slot]=null;
    }
    private void HandleToolbar(string name,long payload)
    {
        if(name=="toolbar.cancel"){toolbarSlot=-1;toolbarFinger=null;toolbarItem=null;return;}
        var farmer=Game1.player;
        if(!MobileWorld.WorldInput||touchToolbar==null||farmer.UsingTool||!Game1.displayHUD)return;
        if(name=="toolbar.begin"){
            int index=(int)payload;
            if(index<0||index>=touchToolbar.buttons.Count||index>=farmer.Items.Count)return;
            toolbarSlot=index;toolbarItem=farmer.Items[index];toolbarStack=toolbarItem?.Stack??0;
            toolbarLocation=Game1.currentLocation;toolbarFinger=null;return;
        }
        int from=toolbarSlot;
        if(from<0)return;
        if(name=="toolbar.drag"){
            toolbarFinger=new((uint)((ulong)payload>>32)/65535f,(uint)(payload&0xffff)/65535f);
            return;
        }
        toolbarSlot=-1;toolbarFinger=null;
        var held=toolbarItem;toolbarItem=null;
        if(toolbarLocation!=Game1.currentLocation||from>=farmer.Items.Count||!ReferenceEquals(held,farmer.Items[from])||(held?.Stack??0)!=toolbarStack)return;
        if(name=="toolbar.select"){
            var center=touchToolbar.buttons[from].bounds.Center;
            touchToolbar.receiveLeftClick(center.X,center.Y);
        }else if(name=="toolbar.move"&&held!=null&&payload>=0&&payload<touchToolbar.buttons.Count&&payload<farmer.Items.Count&&payload!=from){
            int to=(int)payload;MoveInventorySlot(from,to);
            if(farmer.CurrentToolIndex==from&&ReferenceEquals(held,farmer.Items[to]))farmer.CurrentToolIndex=to;
        }else if(name=="toolbar.drop")DropInventorySlot(from);
        lastAtlasHash=null;dirty=true;
    }
    private void PublishTouchTestState()
    {
        var farmer=Game1.player;
        Put("touch.test.fixtureReady",Environment.GetEnvironmentVariable("STARDUO_COMPANION_FIXTURE_READY")=="1");
        Put("touch.test.x",farmer.Position.X);Put("touch.test.y",farmer.Position.Y);Put("touch.test.width",Game1.viewport.Width);Put("touch.test.height",Game1.viewport.Height);
        Put("touch.test.viewportX",Game1.viewport.X);Put("touch.test.viewportY",Game1.viewport.Y);Put("touch.test.menu",CompanionMenus.Current?.GetType().Name??"");
        float menuScale=1;
#if !MACOS_PC_CORE
        menuScale=MobileHud.MenuScale();
#endif
        double Project(int value,int size)=>.5+(value/(double)size-.5)*menuScale;
        if(CompanionMenus.Current?.upperRightCloseButton is {} close){
            Put("touch.test.closeX",Project(close.bounds.Center.X,Game1.uiViewport.Width));
            Put("touch.test.closeY",Project(close.bounds.Center.Y,Game1.uiViewport.Height));
        }
        Put("touch.test.page",page);Put("touch.test.walking",world.Walking);
#if !MACOS_PC_CORE
        Put("touch.test.uiScale",Game1.options.uiScale);Put("touch.test.menuScale",menuScale);Put("touch.test.hudToolDraws",MobileHud.ToolDraws);
        Put("touch.test.smapiActive",AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name=="StardewModdingAPI"));
        Put("touch.test.directMenuTaps",MobileHud.DirectTaps);Put("touch.test.directMenuScrolls",MobileHud.DirectScrolls);
        if(Game1.activeClickableMenu is GameMenu gameMenu && gameMenu.tabs.Count>1){
            var cursor=Game1.getMousePosition(true);
            Put("touch.test.menuHandX",Project(cursor.X,Game1.uiViewport.Width));Put("touch.test.menuHandY",Project(cursor.Y,Game1.uiViewport.Height));
            Put("touch.test.tab",gameMenu.currentTab);var tab=gameMenu.tabs[1].bounds.Center;
            Put("touch.test.tabX",Project(tab.X,Game1.uiViewport.Width));Put("touch.test.tabY",Project(tab.Y,Game1.uiViewport.Height));
            var options=gameMenu.tabs.FirstOrDefault(t=>t.name=="options");
            if(options!=null){Put("touch.test.optionsX",Project(options.bounds.Center.X,Game1.uiViewport.Width));
                Put("touch.test.optionsY",Project(options.bounds.Center.Y,Game1.uiViewport.Height));}
            if(gameMenu.GetCurrentPage() is OptionsPage op)Put("touch.test.optionsIndex",Field<int>(op,"currentItemIndex"));
        }
        if(Game1.activeClickableMenu is ShopMenu shop&&shop.forSaleButtons.Count>=3){
            var row=shop.forSaleButtons[2].bounds;var first=shop.forSaleButtons[0].bounds.Center;
            Put("touch.test.shopX",Project(row.Center.X,Game1.uiViewport.Width));
            Put("touch.test.shopY",Project(row.Center.Y,Game1.uiViewport.Height));
            Put("touch.test.shopFirstY",Project(first.Y,Game1.uiViewport.Height));
            Put("touch.test.shopIndex",shop.currentItemIndex);Put("touch.test.shopMoney",farmer.Money);
        }
#endif
        Put("touch.test.tool",farmer.CurrentTool?.GetType().Name??"");Put("touch.test.usingTool",farmer.UsingTool);
        Put("touch.test.bagWood",farmer.Items.Where(item=>item?.QualifiedItemId=="(O)388").Sum(item=>item.Stack));
        var box=Game1.currentLocation.Objects.TryGetValue(new Vector2(61,20),out var obj)?obj as Chest:null;
        Put("touch.test.chestWood",box?.GetItemsForPlayer().Where(item=>item?.QualifiedItemId=="(O)388").Sum(item=>item.Stack)??0);
        if(LaunchSettings.WorldTouchFixture){
            Put("touch.test.flowers",farmer.Items.Where(i=>i?.QualifiedItemId=="(O)18").Sum(i=>i.Stack));
            Put("touch.test.flowerOnGround",Game1.currentLocation.Objects.ContainsKey(new Vector2(58,20)));
            Put("touch.test.equipped",farmer.CurrentToolIndex);
            Put("touch.test.row",string.Join("|",farmer.Items.Take(12).Select(i=>i?.QualifiedItemId??"")));
            var chunk=Game1.currentLocation.debris.FirstOrDefault(d=>d.item?.QualifiedItemId=="(O)388"&&d.Chunks.Count>0)?.Chunks[0];
            if(chunk!=null){
                var point=chunk.GetVisualPosition()+new Vector2(24,24);
                Put("touch.test.dropX",point.X);Put("touch.test.dropY",point.Y);
            }
        }
    }

    private void DrawTouchToolbar()
    {
#if !MACOS_PC_CORE
        touchToolbar=MobileWorld.WorldInput&&Game1.activeClickableMenu==null&&Game1.displayHUD&&Game1.onScreenMenus!=null
            ?Game1.onScreenMenus.OfType<Toolbar>().FirstOrDefault():null;
        if(touchToolbar?.buttons.Count is not >0){
            ToolbarLayout(0,0,0,0,0,0);toolbarSlot=-1;toolbarFinger=null;toolbarItem=null;return;
        }
        var slots=touchToolbar.buttons;var box=slots[0].bounds;
        float width=Game1.uiViewport.Width,height=Game1.uiViewport.Height;
        if(width<=0||height<=0)return;
        float step=slots.Count>1?slots[1].bounds.X-box.X:box.Width;
        float magnification=MobileHud.ToolbarScale;
        var offset=MobileHud.ToolbarOffset;
        ToolbarLayout((box.X*magnification+offset.X)/width,(box.Y*magnification+offset.Y)/height,
            box.Width*magnification/width,box.Height*magnification/height,step*magnification/width,slots.Count);
        if(toolbarFinger is Vector2 finger&&toolbarItem!=null){
            var viewport=GraphicsDevice.Viewport;
            float scale=viewport.Width/width;
            batch!.Begin(samplerState:SamplerState.PointClamp,transformMatrix:Matrix.CreateScale(scale));
            toolbarItem.drawInMenu(batch,new Vector2(finger.X*width-32*magnification,finger.Y*height-44*magnification),
                magnification,.9f,.9f,StackDrawType.Hide,Color.White,false);
            batch.End();
        }
#endif
    }
    public override void Draw(GameTime gameTime)
    {
        if(Game1.menuTexture==null||Game1.smallFont==null)return;
#if !MACOS_PC_CORE
        if (!drewFirstFrame && bitmapFont == null) preparedFont=GameBitmapFont.Prepare();
#endif
        drewFirstFrame=true;
        batch??=new SpriteBatch(GraphicsDevice);
        DrawTouchToolbar();
#if !MACOS_PC_CORE
        MobileHud.ClearIfInactive();
        MobileHud.SyncMenuBounds();
        ModConfigNavigation.Draw(batch);
#endif
        // Texture uploads and render-target readbacks only happen for changed
        // content; the companion never reads the main framebuffer every tick.
        // One readback may already exceed the slice. Finish that image, then yield.
#if !MACOS_PC_CORE
        BeginImageFrame();
        if (pendingSheet != null) FinishSheet();
        else if (AsyncImages)
        {
            if (ReadyToIssue && !imageRequests.IsEmpty) AsyncImageRequests();
        }
        else
#endif
        if (imageRequests.TryDequeue(out var key))
        {
            long began = Stopwatch.GetTimestamp();
            int count = 0;
            do
            {
                bool supplied = false;
                try { supplied = SupplyImage(key); }
                catch (Exception ex) { Console.WriteLine("[StarDuo image] "+key+": "+ex.Message); }
#if !WINDOWS_DESKTOP
                if (!supplied) NativeImage(key,IntPtr.Zero,0,0,0);
#endif
                count++;
#if !MACOS_PC_CORE
                if (pendingSheet != null) break;
#endif
            } while (count < 6 && Stopwatch.GetElapsedTime(began).TotalMilliseconds < 1.5 && imageRequests.TryDequeue(out key));
#if !MACOS_PC_CORE
            if (HostedTimeline.Enabled) HostedTimeline.Finish(HostedTimeline.Kind.CompanionImages,began,count);
#endif
        }
        if(roomResetRequested)
        {roomReader.Dispose();roomPending=null;previewPage=-1;roomResetRequested=false;dirty=true;}
        bool roomActive=visible&&Ready&&page==6&&Game1.activeClickableMenu==null&&!suspended;
        if(furniture.Dragging)
        {
            if(!roomWasDragging)roomHeldRevision=revision;
            else if(roomHeldRevision!=revision)roomChangesDuringDrag++;
        }
        roomWasDragging=furniture.Dragging;
        if(!roomActive)
        {
            if(roomReader.Allocated){roomReader.Dispose();roomPending=null;}
        }
        else if(!furniture.Dragging&&roomReader.TryRead(out long token))CompleteRoomFrame(token);
        if(!visible || page!=1)mapMarkers.Hidden();
        if(!dirty)return;
        // Dropping the link doesn't change the player's selected page. Keep
        // the bookmark while the same conversation remains open on the host.
        if(parkedDialogue!=Game1.activeClickableMenu || !Ready)parkedDialogue=null;
#if !MACOS_PC_CORE
        long buildStarted=HostedTimeline.Start();
#endif
        dirty=false;(state,previousState)=(previousState,state);state.Clear();Put("ready",Ready?1:0);Put("title",Game1.gameMode==0?1:0);Put("page",page);
        Put("host.remotePresented",remoteVisible);
        if(parkedDialogue!=null)Put("dialogue.parked",parkedDialogueToken);
        if(!ReferenceEquals(controlFont,Game1.smallFont))
        {
            controlFont=Game1.smallFont;controlTextSizes.Clear();
            foreach(string label in ControlLabels)
            {
                var measured=controlFont.MeasureString(label=="−"?"-":label);
                controlTextSizes["stardew.font.control."+label+".w"]=(int)Math.Ceiling(measured.X)+4;
                controlTextSizes["stardew.font.control."+label+".h"]=(int)Math.Ceiling(measured.Y)+8;
            }
        }
        foreach(var label in controlTextSizes)
            state[label.Key]=label.Value;
        Put("multiplayer_mode",Game1.multiplayerMode);
        state["host.lan.state"]=Game1.server?.connected()==true?3:Ready&&Game1.multiplayerMode==1?5:Game1.server!=null?2:Game1.client!=null?4:0;
        state["host.lan.count"]=Ready?Game1.getOnlineFarmers().Count():0;
        state["host.lan.capacity"]=(int)CapacityField.GetValue(MultiplayerField.GetValue(null))!;
        state["host.save.busy"]=SaveGame.IsProcessing?1:0;
        state["host.save.error"]=!Game1.IsMultiplayer&&checkpoint.Error!=null?1:0;
        world.Publish(Put);helpers.Publish(Put);Put("resume.status",checkpoint.Status);
        modSettings.RefreshAvailability(mods.IsOpen);
        Put("mods.chests",modSettings.ChestsAvailable?1:0);
        Put("mods.info",modSettings.InfoAvailable?1:0);
        Put("mods.radiance",modSettings.TunerState);
        mods.Publish(Put);
        if(mods.IsOpen)modSettings.Publish(Put);
        Put("ui.viewportW",GraphicsDevice.Viewport.Width);Put("ui.viewportH",GraphicsDevice.Viewport.Height);
        if(Ready&&LaunchSettings.CompanionTest)PublishTouchTestState();
        // Landscape still needs the real mod availability for its shortcuts.
        // Publish that small state without generating hidden companion atlases.
        if(!visible){dialogueAwaitingPublication=false;PublishState();return;}
        if(Ready)
        {
            var farmer=Game1.player;Put("time",Game1.timeOfDay);Put("day",Game1.dayOfMonth);Put("year",Game1.year);
            if(LaunchSettings.EditorTest)
            {
                Put("touch.test.tick",ticks);Put("touch.test.x",farmer.Position.X);Put("touch.test.y",farmer.Position.Y);
                Put("touch.test.width",Game1.viewport.Width);Put("touch.test.height",Game1.viewport.Height);
                Put("touch.test.viewportX",Game1.viewport.X);Put("touch.test.viewportY",Game1.viewport.Y);
                Put("touch.test.walking",world.Walking);Put("touch.test.menu",CompanionMenus.Current?.GetType().Name??"");
                Put("touch.test.fixtureReady",Environment.GetEnvironmentVariable("STARDUO_EDITOR_FIXTURE_READY")=="1");
                Put("touch.test.health",farmer.health);Put("touch.test.maxHealth",farmer.maxHealth);
                Put("touch.test.helpers",helpers.Diagnostic);Put("touch.test.furniture",furniture.Diagnostic);Put("touch.test.page",page);
                Put("touch.test.roomCount",Game1.currentLocation.furniture.Count());Put("touch.test.bagChairs",farmer.Items.OfType<Furniture>().Sum(item=>item.Stack));
                var first=Game1.currentLocation.furniture.FirstOrDefault();
                Put("touch.test.firstX",first?.TileLocation.X??-1);Put("touch.test.firstY",first?.TileLocation.Y??-1);Put("touch.test.firstRotation",first?.currentRotation.Value??-1);
                Put("touch.test.roomX",roomFrameViewport.X);Put("touch.test.roomY",roomFrameViewport.Y);Put("touch.test.roomW",roomFrameViewport.Width);Put("touch.test.roomH",roomFrameViewport.Height);
                Put("touch.test.frameWidth",roomFrameWidth);Put("touch.test.frameHeight",roomFrameHeight);
                Put("touch.test.preview",new {reader=roomReader.Diagnostic,referenceMatch=roomReferenceMatch,
                    discarded=roomDiscarded,changesDuringDrag=roomChangesDuringDrag,token=roomCaptureToken,sceneVersion=roomSceneVersion,sample=RoomSample});
                Put("touch.test.mapW",Game1.currentLocation.Map.Layers[0].LayerWidth*64);Put("touch.test.mapH",Game1.currentLocation.Map.Layers[0].LayerHeight*64);
                foreach(string axis in new[]{"X","Y"})Put("touch.test.target"+axis,int.TryParse(Environment.GetEnvironmentVariable("STARDUO_EDITOR_TARGET_"+axis),out var value)?value:0);
            }
            Put("season",Utility.getSeasonNumber(Game1.currentSeason));Put("rain",Game1.isRaining?1:0);
            Put("energy",(int)farmer.Stamina);Put("maxEnergy",farmer.MaxStamina);Put("health",farmer.health);Put("maxHealth",farmer.maxHealth);
            Put("slots",farmer.MaxItems);Put("selected",farmer.CurrentToolIndex);Put("menu",Game1.activeClickableMenu!=null&&parkedDialogue==null?1:0);
            Put("multiplayer",Game1.IsMultiplayer?1:0);
            for(int i=0;i<5;i++)Put("skill."+i,farmer.getEffectiveSkillLevel(i));
            if(Game1.activeClickableMenu is DialogueBox dialogue&&parkedDialogue==null)PublishDialogue(dialogue);
            else if(Game1.activeClickableMenu is BobberBar fishing)PublishFishing(fishing);
            else if(page==0||CurrentChestMenu!=null)
            {
                PublishInventory();
#if !MACOS_PC_CORE
                if(inventoryUploadFailed)return;
#endif
            }
            else if(page==1)PublishMap();
            else if(page is 3 or 4 or 7 or 11)
            {
                if(page!=3&&previewPage!=page){previewPage=page;revision++;}
                PublishNotebook();
            }
            else if(page==24)PublishCrafts();
            else if(page==23){if(previewPage!=page){previewPage=page;revision++;}PublishToday();}
            else if(page==6)PublishRoom();
            else { revision++; }
        }
        state["present.previewRevision"]=revision;
        state["present.previewPage"]=Game1.activeClickableMenu is DialogueBox&&parkedDialogue==null?20:Game1.activeClickableMenu is BobberBar?21:CurrentChestMenu!=null?22:page==6&&previewPage!=6?-1:page;
#if !MACOS_PC_CORE
        if (AsyncImages && state["present.previewPage"] is int expected && expected is 1 or 3 or 21 && previewPage != expected)
            state["present.previewPage"] = -1;
#endif
#if !MACOS_PC_CORE
        HostedTimeline.Finish(HostedTimeline.Kind.CompanionBuild,buildStarted,(localVisible?1:0)|(remoteVisible?2:0),page);
#endif
        PublishState();
        base.Draw(gameTime);
    }
    private void ItemState(Item? item,int index,string prefix)
    {
        var key=prefix+".item."+index;Put(key+".count",item?.Stack??0);Put(key+".name",item?.DisplayName??"");
        Put(key+".id",item?.QualifiedItemId??"");Put(key+".quality",item?.Quality??0);
        Put(key+".droppable",item?.canBeDropped()==true?1:0);Put(key+".trashable",item?.canBeTrashed()==true?1:0);
        Put(key+".mergeable",item?.maximumStackSize()>1?1:0);Put(key+".reclaim",item==null?0:Utility.getTrashReclamationPrice(item,Game1.player));
        if(prefix=="bag") { Put("item."+index+".present",item==null?0:1);Put("item."+index+".id",item?.ItemId??"");Put("item."+index+".name",item?.DisplayName??"");Put("item."+index+".kind",item is Furniture?3:0); }
    }
    private unsafe void CompleteRoomFrame(long token)
    {
        var capture=roomPending;roomPending=null;
        if(capture==null||capture.Token!=token||capture.Location!=Game1.currentLocation||capture.SceneVersion!=furniture.SceneVersion)
        {roomDiscarded++;dirty=true;return;}
        if(capture.Reference!=null)roomReferenceMatch=capture.Reference.AsSpan().SequenceEqual(roomReader.Pixels);
        if(furniture.Dragging)roomChangesDuringDrag++;
        roomFrameViewport=capture.Viewport;roomFrameWidth=capture.Width;roomFrameHeight=capture.Height;
        roomSceneVersion=capture.SceneVersion;previewPage=6;revision++;
        fixed(Color* pixels=roomReader.Pixels)NativeImage("__preview",(IntPtr)pixels,capture.Width,capture.Height,revision);
        dirty=true;
    }
    private void PublishRoom()
    {
        var size=GraphicsDevice.PresentationParameters;
        if(!suspended&&Game1.activeClickableMenu==null&&!roomReader.Pending&&!furniture.Dragging&&(previewPage!=6||ticks-roomFrameTick>=18||roomSceneVersion!=furniture.SceneVersion))
        {
            var view=new Rectangle(Game1.viewport.X,Game1.viewport.Y,Game1.viewport.Width,Game1.viewport.Height);
            var map=Game1.currentLocation.Map.Layers[0];
            var visible=Rectangle.Intersect(view,new Rectangle(0,0,map.LayerWidth*64,map.LayerHeight*64));
            if(visible.Width<=0||visible.Height<=0)visible=view;
            // Read only the visible map, rather than the black area around a
            // small room. Keep pixels and touch coordinates in the same crop.
            double scaleX=size.BackBufferWidth/(double)view.Width,scaleY=size.BackBufferHeight/(double)view.Height;
            int left=Math.Clamp((int)Math.Floor((visible.Left-view.Left)*scaleX),0,size.BackBufferWidth-1);
            int top=Math.Clamp((int)Math.Floor((visible.Top-view.Top)*scaleY),0,size.BackBufferHeight-1);
            int right=Math.Clamp((int)Math.Ceiling((visible.Right-view.Left)*scaleX),left+1,size.BackBufferWidth);
            int bottom=Math.Clamp((int)Math.Ceiling((visible.Bottom-view.Top)*scaleY),top+1,size.BackBufferHeight);
            var crop=new Rectangle(left,top,right-left,bottom-top);
            long token=++roomCaptureToken;
            if(roomReader.Begin(crop,size.BackBufferHeight,token))
            {
                Color[]? reference=null;
                // An opt-in integration check compares the exact same GPU
                // frame with MonoGame's independent synchronous path once.
                if(roomReferenceMatch==null&&Environment.GetEnvironmentVariable("STARDUO_PREVIEW_VERIFY")=="1")
                {
                    reference=new Color[crop.Width*crop.Height];
                    GraphicsDevice.GetBackBufferData(crop,reference,0,reference.Length);
                }
                roomPending=new RoomCapture(Game1.currentLocation,furniture.SceneVersion,visible,crop.Width,crop.Height,token,reference);
                roomFrameTick=ticks;
            }
        }
        furniture.Publish(Put,roomFrameViewport);
        for(int i=0;i<36;i++)ItemState(i<Game1.player.Items.Count?Game1.player.Items[i]:null,i,"bag");
    }
#if !MACOS_PC_CORE
    private static bool HasFixedMiningIcon(Item? item)
    {
        if(StarDuo.ModRuntime.ManagedDetours.InventoryIconDrawingPatched ||
            item is not StardewValley.Object obj || obj.GetType()!=typeof(StardewValley.Object) ||
            obj.IsRecipe || obj.bigCraftable.Value || !int.TryParse(obj.ItemId,out _))
            return false;
        return obj.Category is StardewValley.Object.GemCategory or StardewValley.Object.mineralsCategory or
            StardewValley.Object.metalResources or StardewValley.Object.buildingResources or
            StardewValley.Object.monsterLootCategory ||
            obj.QualifiedItemId is "(O)378" or "(O)380" or "(O)382" or "(O)384" or "(O)386" or "(O)390" or
                "(O)535" or "(O)536" or "(O)537" or "(O)749";
    }
#endif
    private void PublishInventory()
    {
        var items=Game1.player.Items;
        var chest=CurrentChestMenu?.ItemsToGrabMenu.actualInventory;
        var box=CurrentChestMenu is ItemGrabMenu storageMenu?storageMenu.context as Chest??storageMenu.sourceItem as Chest:null;
        int capacity=chest==null?0:Math.Max(box?.GetActualCapacity()??36,chest.Count);
#if !MACOS_PC_CORE
        inventoryAtlas.Begin(36+capacity);
        inventoryUploadFailed=false;
#endif
        var icons=new HashCode();var counts=new HashCode();
        icons.Add(Game1.player.CurrentToolIndex);icons.Add(page);icons.Add(chest!=null);icons.Add(capacity);
        void AddSlot(Item? item,int index,string prefix)
        {
            ItemState(item,index,prefix);
            int count=item?.Stack??0;
            counts.Add(count);
            icons.Add(item?.QualifiedItemId);icons.Add(item?.Quality);icons.Add(item?.GetType());
#if !MACOS_PC_CORE
            // These stock sprites draw no digits with StackDrawType.Hide. The
            // companion already receives each quantity in the slot state.
            bool fixedIcon=HasFixedMiningIcon(item);
            inventoryAtlas.Observe(prefix=="bag"?index:index+36,item,fixedIcon);
            if(fixedIcon)
                return;
#endif
            icons.Add(count);
        }
        for(int i=0;i<36;i++)
        {
            AddSlot(i<items.Count?items[i]:null,i,"bag");
            if(chest!=null)Rect("bag.slot."+i,new Rectangle(i%12*64,i/12*64,64,64));
        }
        for(int i=0;i<capacity;i++)
        {
            AddSlot(i<chest!.Count?chest[i]:null,i,"chest");
            Rect("chest.slot."+i,new Rectangle(i%12*64,192+i/12*64,64,64));
        }
        Put("ui.atlas",1);Put("ui.atlas.cell",64);Put("ui.chest",chest!=null?1:0);Put("chest.slots",capacity);
        if(CurrentChestMenu is ItemGrabMenu storage)Rect("chest.fill",storage.fillStacksButton?.bounds??new Rectangle(0,0,1,1));
        int iconHash=icons.ToHashCode();
        int value=HashCode.Combine(iconHash,counts.ToHashCode());
        int displayed=chest!=null?22:0;
        bool force=lastAtlasHash==null||revision==0||previewPage!=displayed;
        if(force||value!=lastAtlasHash)
        {
            long nextRevision=revision+1;
#if !MACOS_PC_CORE
            if(!force && iconHash==lastIconHash && ReuseInventoryPreview(revision,nextRevision)!=0)
            {
                revision=nextRevision;lastAtlasHash=value;
                PublishInventoryStamps();
                state["present.previewImageRevision"]=inventoryImageRevision;
                return;
            }
#endif
            int height=192+(capacity+11)/12*64;
            var full=new Rectangle(0,0,768,height);
            var region=full;
            RenderTarget2D target;
#if !MACOS_PC_CORE
            region=inventoryAtlas.Region(height,force);
            if(region!=full)
            {
                if(atlasPatch?.Width!=region.Width||atlasPatch.Height!=region.Height)
                {
                    atlasPatch?.Dispose();
                    atlasPatch=new RenderTarget2D(GraphicsDevice,region.Width,region.Height,false,SurfaceFormat.Color,DepthFormat.None);
                }
                target=atlasPatch;
            }
            else
#endif
            {
                if(atlas?.Height!=height){atlas?.Dispose();atlas=new RenderTarget2D(GraphicsDevice,768,height,false,SurfaceFormat.Color,DepthFormat.None);}
                target=atlas;
            }
#if !MACOS_PC_CORE
            long atlasStarted=HostedTimeline.Start();
#endif
            Render(target,()=>
            {
                for(int i=0;i<36+capacity;i++)
                {
                    var list=i<36?items:chest;int slot=i<36?i:i-36;
                    if(list!=null&&slot<list.Count&&list[slot]!=null)
                        list[slot].drawInMenu(batch!,new Vector2(i%12*64,i/12*64),1,1,0.9f,StackDrawType.Hide,Color.White,false);
                }
            },region==full?null:Matrix.CreateTranslation(-region.X,-region.Y,0));
#if !MACOS_PC_CORE
            HostedTimeline.Finish(HostedTimeline.Kind.AtlasDraw,atlasStarted,36+capacity,region.Width*region.Height);
            long readStarted=HostedTimeline.Start();
            var pixels=inventoryAtlas.Read(target,region,height,nextRevision);
            HostedTimeline.Finish(HostedTimeline.Kind.AtlasRead,readStarted,region.Width,region.Height);
            unsafe { fixed(Color* data=pixels) inventoryUploadFailed=NativeInventoryImage((IntPtr)data,768,height,nextRevision)==0; }
            inventoryAtlas.Finish(!inventoryUploadFailed);
            if(inventoryUploadFailed){lastAtlasHash=null;dirty=true;return;}
#else
            Upload("__preview",target,nextRevision);
#endif
            lastAtlasHash=value;lastIconHash=iconHash;previewPage=displayed;
            revision=inventoryImageRevision=nextRevision;
        }
#if !MACOS_PC_CORE
        PublishInventoryStamps();
#endif
        state["present.previewImageRevision"]=inventoryImageRevision;
    }
#if !MACOS_PC_CORE
    private void PublishInventoryStamps()
    {
        if(inventoryAtlas.Stamps.Length==0)return;
        Put("ui.atlas.session",inventoryAtlas.Session);
        Put("ui.atlas.slotVersions",inventoryAtlas.Stamps);
    }
    [DllImport("__Internal",EntryPoint="starduo_inventory_image")]
    private static extern int NativeInventoryImage(IntPtr data,int width,int height,long revision);
#endif
    private void PublishFishing(BobberBar fishing)
    {
        // Render the actual minigame into a small surface, preserving its own
        // update, input and pause rules. Avoid a full game-frame CPU readback.
        var crop=new Rectangle(-56,-96,288,768);
        // Vanilla's first-catch instructions sit outside BobberBar.width.
        // Include both their mouse and controller artwork, plus sonar gear.
        if(Game1.player.fishCaught==null||Game1.player.fishCaught.Length==0)
        {
            int tutorialX=Field<bool>(fishing,"flipBubble")?fishing.width+72:-200;
            crop=Rectangle.Union(crop,new Rectangle(tutorialX-12,180,216,300));
        }
        if(Field<List<string>>(fishing,"bobbers")?.Contains("(O)SonarBobber")==true)
        {
            int markerX=fishing.xPositionOnScreen>Game1.viewport.Width*.75f?-80:216;
            crop=Rectangle.Union(crop,new Rectangle(markerX-44,0,128,160));
        }
        Put("ui.fishing",1);Rect("ui.crop",new Rectangle(0,0,crop.Width,crop.Height));
        Put("ui.viewportW",crop.Width);Put("ui.viewportH",crop.Height);
        Rect("ui",new Rectangle(0,0,crop.Width,crop.Height));
#if !MACOS_PC_CORE
        bool delayed = AsyncImages;
        if (delayed)
        {
            if (!ReadyToIssue || fishRead.Busy || Stopwatch.GetElapsedTime(lastFishingIssue).TotalSeconds < 1d/15) return;
            lastFishingIssue = Stopwatch.GetTimestamp();
        }
#endif
        int uiLayers=0;
        while(Game1.uiMode){Game1.PopUIMode();uiLayers++;}
#if !MACOS_PC_CORE
        HostedCompanionMetrics.Mark(HostedCompanionMetrics.Interaction.Fishing);
#endif
        capturingFishing=true;
        try
        {
            var shift=Matrix.CreateTranslation(-crop.X-fishing.xPositionOnScreen,-crop.Y-fishing.yPositionOnScreen,0);
#if !MACOS_PC_CORE
            if (delayed)
            {
                Preview(fishRead, 21, crop.Width, crop.Height, () => fishing.draw(batch!), shift);
                return;
            }
#endif
        if(fishingFrame?.Width!=crop.Width||fishingFrame?.Height!=crop.Height)
        {fishingFrame?.Dispose();fishingFrame=new RenderTarget2D(GraphicsDevice,crop.Width,crop.Height,false,SurfaceFormat.Color,DepthFormat.None);}
            Render(fishingFrame!,()=>fishing.draw(batch!),shift);
        }
        finally
        {
            capturingFishing=false;
            for(int layer=0;layer<uiLayers;layer++)Game1.PushUIMode();
        }
        previewPage=21;revision++;Upload("__preview",fishingFrame,revision);
    }
    private void PublishDialogue(DialogueBox dialogue)
    {
        dialogueAwaitingPublication=false;
        string text=dialogue.getCurrentString();
        var hash=new HashCode();hash.Add(dialogue);hash.Add(text);hash.Add(Field<bool>(dialogue,"transitioning"));
        hash.Add(Field<Dialogue>(dialogue,"characterDialogue")?.getPortraitIndex());
        int next=hash.ToHashCode();bool changed=previewPage!=20||dialogueHash!=next;
#if !MACOS_PC_CORE
        if (changed) HostedCompanionMetrics.Mark(HostedCompanionMetrics.Interaction.Dialogue);
#endif
        if(changed){revision++;dialogueHash=next;previewPage=20;}
        Put("ui.dialogue",1);Put("dialogue.text",text);
        var source=Field<Dialogue>(dialogue,"characterDialogue");var speaker=source?.speaker;
        Put("dialogue.speaker",speaker?.displayName??"");
        bool transition=Field<bool>(dialogue,"transitioning");Put("dialogue.transitioning",transition?1:0);
        bool canAdvance=!transition&&Field<int>(dialogue,"safetyTimer")<=0;
        Put("dialogue.canAdvance",canAdvance?1:0);Put("dialogue.choicesReady",canAdvance?1:0);
        bool question=Field<bool>(dialogue,"isQuestion");
        var responses=question?Field<Response[]>(dialogue,"responses")??[]:[];
        Put("dialogue.count",responses.Length);Put("dialogue.expectsChoices",question?1:0);Put("dialogue.indexedChoices",1);
        Put("dialogue.selected",Field<int>(dialogue,"selectedResponse"));
        Rect("ui",new Rectangle(dialogue.xPositionOnScreen,dialogue.yPositionOnScreen,dialogue.width,dialogue.height));
        var regions=Field<List<ClickableComponent>>(dialogue,"responseCC");
        for(int i=0;i<responses.Length;i++){Put("dialogue.choice."+i+".label",responses[i].responseText);if(regions!=null&&i<regions.Count)Rect("dialogue.choice."+i,regions[i].bounds);}
        if(speaker?.Portrait is Texture2D face)
        {
            int index=Math.Max(0,source?.getPortraitIndex()??0);
            var sourceRect=new Rectangle(index%2*64,index/2*64,64,64);
            Rect("dialogue.portrait",new Rectangle(0,0,64,64));
            if(changed)
            {
                // The unchanged companion expects the selected face, rather
                // than the PC portrait sheet containing all expressions.
                using var selectedFace=new RenderTarget2D(GraphicsDevice,64,64,false,SurfaceFormat.Color,DepthFormat.None);
                Render(selectedFace,()=>batch!.Draw(face,Vector2.Zero,sourceRect,Color.White));
                Upload("__preview",selectedFace,revision);
            }
        }
    }
    private void AdvanceDialogue(DialogueBox dialogue,Point? target,int? choice=null)
    {
        if(dialogueAwaitingPublication||Field<bool>(dialogue,"transitioning")||Field<int>(dialogue,"safetyTimer")>0)return;
        // Each native confirmation calls the original handler once. Complete
        // its typing first, since the companion already displays the whole line.
        dialogue.finishTyping();
        // The original click handler commits the hovered answer. The companion
        // has its own layout and touch input never moves the game's mouse.
        if(choice.HasValue)SelectedResponseField.SetValue(dialogue,choice.Value);
        var point=target??new Point(dialogue.xPositionOnScreen+dialogue.width/2,dialogue.yPositionOnScreen+dialogue.height/2);
        if(target==null&&Field<List<ClickableComponent>>(dialogue,"responseCC") is {Count:>0} choices)
            point=choices[Math.Clamp(Field<int>(dialogue,"selectedResponse"),0,choices.Count-1)].bounds.Center;
        dialogue.receiveLeftClick(point.X,point.Y,true);
        // Invalidate the page token immediately: multiple queued confirmations
        // from one rendered page must not consume the following page.
        revision++;dirty=true;dialogueAwaitingPublication=true;
    }
    private static T? Field<T>(object owner,string name) => LaunchSettings.Read<T>(owner,name,true);
    private void PublishNotebook()
    {
        Put("notebook.ready",1);int i=0;
        if(page==7||page==11)
            foreach(var quest in Game1.player.questLog)
            {
                if(quest.destroy.Value)continue;
                Put("notebook."+i+".name",quest.questTitle);Put("notebook."+i+".detail",quest.questDescription);Put("notebook."+i+".objective",quest.currentObjective);
                Put("notebook."+i+".kind",quest.completed.Value?2:quest.showNew.Value?1:0);Put("notebook."+i+".level",quest.dailyQuest.Value?quest.daysLeft.Value:0);i++;
            }
        else if(page==4)
        {
            List<SocialPage.SocialEntry> entries;
            if(socialSource==null)
            {
                socialSource=new SocialPage(0,0,Game1.uiViewport.Width,Game1.uiViewport.Height);
                entries=Field<List<SocialPage.SocialEntry>>(socialSource,"SocialEntries")!;
            }
            else entries=(List<SocialPage.SocialEntry>)FindSocialEntries.Invoke(socialSource,null)!;
            foreach(var entry in entries)
            {
                if(entry.IsPlayer)continue;
                var key="notebook."+i;var friendship=entry.Friendship;
                Put(key+".name",entry.DisplayName);Put(key+".kind",entry.IsMet?1:0);Put(key+".level",entry.HeartLevel);
                Put(key+".lockedHearts",entry.IsDatable&&friendship?.IsDating()!=true&&friendship?.IsMarried()!=true?1:0);
                Put(key+".gifts",friendship?.GiftsThisWeek??0);Put(key+".talked",friendship?.TalkedToToday==true?1:0);
                Put(key+".sprite",entry.InternalName);i++;
            }
        }
        else if(page==3)
        {
            string stamp = $"{Game1.uniqueIDForThisGame}:{Game1.year}:{Game1.currentSeason}:{Game1.dayOfMonth}:{Game1.uiViewport.Width}:{Game1.uiViewport.Height}:{LocalizedContentManager.CurrentLanguageCode}";
            bool changed = calendarStamp != stamp || detached is not Billboard;
            if(changed)
            {
                var next = new Billboard(false);
                calendarDetails = new string[next.calendarDays.Count];
                for (int day = 0; day < calendarDetails.Length; day++)
                {
                    var center = next.calendarDays[day].bounds.Center;
                    next.performHoverAction(center.X, center.Y);
                    calendarDetails[day] = Field<string>(next, "hoverText") ?? "";
                }
                next.performHoverAction(-1, -1);
                detached = next; calendarStamp = stamp;
            }
            var calendar=(Billboard)detached;
            Rect("ui.crop",new Rectangle(calendar.xPositionOnScreen,calendar.yPositionOnScreen,calendar.width,calendar.height));
            for(int day=0;day<calendar.calendarDays.Count;day++)
            {
                Rect("notebook."+day,calendar.calendarDays[day].bounds);
                Put("notebook."+day+".detail",calendarDetails[day]);
            }
#if !MACOS_PC_CORE
            if (AsyncImages)
            {
                int width = GraphicsDevice.Viewport.Width, height = GraphicsDevice.Viewport.Height;
                if (displayedCalendar != stamp || previewPage != 3 || calendarRead.Surface?.Width != width || calendarRead.Surface.Height != height)
                {
                    int day = Game1.dayOfMonth;
                    Preview(calendarRead, 3, width, height, () => calendar.draw(batch!), valid: () =>
                        day == Game1.dayOfMonth && ReferenceEquals(detached,calendar) && width == GraphicsDevice.Viewport.Width && height == GraphicsDevice.Viewport.Height,
                        delivered: () => displayedCalendar = stamp);
                }
            }
            else
#endif
            if(changed||previewPage!=3||calendarFrame?.Width!=GraphicsDevice.Viewport.Width||calendarFrame?.Height!=GraphicsDevice.Viewport.Height)
            {
                calendarFrame?.Dispose();calendarFrame=new RenderTarget2D(GraphicsDevice,GraphicsDevice.Viewport.Width,GraphicsDevice.Viewport.Height,false,SurfaceFormat.Color,DepthFormat.None);
                Render(calendarFrame,()=>calendar.draw(batch!));previewPage=3;revision++;Upload("__preview",calendarFrame,revision);
            }
            i=calendar.calendarDays.Count;
        }
        Put("notebook.count",i);
    }
    private void PublishMap()
    {
        Put("map.tracked",mapMarkers.Read());
        Put("map.location",Game1.currentLocation.DisplayName);
        var location=WorldMapManager.GetPositionData(Game1.currentLocation,Game1.player.TilePoint);
        Put("map.located",location.HasValue?1:0);
        // The PC API already returns the four-times-scaled map coordinates
        // expected by the existing companion.
        if(location.HasValue){var point=location.Value.GetMapPixelPosition();Put("map.x",(int)Math.Round(point.X));Put("map.y",(int)Math.Round(point.Y));}
        if(previewPage!=1)
        {
#if !MACOS_PC_CORE
            if (AsyncImages)
            {
                Preview(mapRead, 1, 64, 64, () => Game1.player.FarmerRenderer.drawMiniPortrat(batch!,Vector2.Zero,.9f,4,2,Game1.player));
                return;
            }
#endif
            using var face=new RenderTarget2D(GraphicsDevice,64,64,false,SurfaceFormat.Color,DepthFormat.None);
            Render(face,()=>Game1.player.FarmerRenderer.drawMiniPortrat(batch!,Vector2.Zero,.9f,4,2,Game1.player));
            previewPage=1;revision++;Upload("__preview",face,revision);
        }
    }
    private void PublishCrafts()
    {
        var recipes=Game1.player.craftingRecipes.Keys.OrderBy(x=>x).ToArray();
        var hash=new HashCode();hash.Add(craftReceipt);
        foreach(var name in recipes)hash.Add(name);
        foreach(var item in Game1.player.Items){hash.Add(item?.QualifiedItemId);hash.Add(item?.Stack);}
        int next=hash.ToHashCode();
        if(next!=craftHash||previewPage!=24){craftHash=next;craftFrame=++revision;previewPage=24;}
        Put("craft.count",recipes.Length);Put("craft.frame",craftFrame);Put("craft.selected",craftSelected);Put("craft.result",craftResult);
        for(int i=0;i<recipes.Length;i++)
        {
            var recipe=new CraftingRecipe(recipes[i],false);var key="craft."+i;
            Put(key+".name",recipe.DisplayName);Put(key+".ready",recipe.doesFarmerHaveIngredientsInInventory()?1:0);
            var result=recipe.createItem();CraftIcon(key,result);Put(key+".amount",result.Stack);Put(key+".count",recipe.recipeList.Count);
            int index=0,possible=int.MaxValue;
            foreach(var ingredient in recipe.recipeList)
            {
                var part=key+"."+index++;var item=ItemRegistry.Create(recipe.getSpriteIndexFromRawIndex(ingredient.Key));
                int have=Game1.player.Items.Where(value=>value!=null&&CraftingRecipe.ItemMatchesForCrafting(value,ingredient.Key)).Sum(value=>value.Stack);
                Put(part+".name",recipe.getNameFromIndex(ingredient.Key));Put(part+".have",have);Put(part+".need",ingredient.Value);CraftIcon(part,item);
                possible=Math.Min(possible,have/Math.Max(1,ingredient.Value));
            }
            Put(key+".possible",possible==int.MaxValue?0:possible);
        }
    }
    private void PublishToday()
    {
        var groups=new Dictionary<(int Kind,string Source,string Item),int>();
        int machines=0,crops=0,dry=0;
        void Add(int kind,string source,string item,int count=1)
        {var key=(kind,source,item);groups[key]=groups.GetValueOrDefault(key)+count;}
        void Soil(HoeDirt soil)
        {
            if(soil.readyForHarvest())
            {crops++;Add(1,"",soil.crop==null?"":ItemRegistry.GetDataOrErrorItem(soil.crop.indexOfHarvest.Value).DisplayName);}
            if(soil.crop?.dead.Value==false&&soil.needsWatering()&&!soil.isWatered())
            {dry++;Add(2,"",ItemRegistry.GetDataOrErrorItem(soil.crop.indexOfHarvest.Value).DisplayName);}
        }
        foreach(var pair in Game1.currentLocation.terrainFeatures.Pairs)if(pair.Value is HoeDirt soil)Soil(soil);
        foreach(var obj in Game1.currentLocation.Objects.Values)
        {
            if(obj is IndoorPot pot)Soil(pot.hoeDirt.Value);
            if(obj.readyForHarvest.Value&&obj.heldObject.Value is Item output)
            {machines++;Add(0,obj.DisplayName,output.DisplayName,output.Stack);}
        }
        Put("today.ready",1);Put("today.machines",machines);Put("today.crops",crops);Put("today.dry",dry);Put("today.count",groups.Count);
        int i=0;foreach(var group in groups.OrderBy(pair=>pair.Key.Kind).ThenBy(pair=>pair.Key.Item))
        {string key="today."+i++;Put(key+".kind",group.Key.Kind);Put(key+".source",group.Key.Source);Put(key+".item",group.Key.Item);Put(key+".count",group.Value);}
    }
    private void CraftIcon(string key,Item item)
    {
        var data=ItemRegistry.GetDataOrErrorItem(item.QualifiedItemId);
        Rect(key+".icon",data.GetSourceRect());Put(key+".big",item is StardewValley.Object obj&&obj.bigCraftable.Value?1:0);
    }
    private void Render(RenderTarget2D target,Action draw,Matrix? transform=null,Action? afterDraw=null)
    {
        RenderSurface(target, () =>
        {
            batch!.Begin(SpriteSortMode.Deferred,BlendState.AlphaBlend,SamplerState.PointClamp,DepthStencilState.None,RasterizerState.CullNone,transformMatrix:transform);
            try { draw(); } finally { batch.End(); }
        }, afterDraw);
    }

    private void RenderSurface(RenderTarget2D target, Action paint, Action? afterDraw)
    {
        var previous=GraphicsDevice.GetRenderTargets();var viewport=GraphicsDevice.Viewport;var scissor=GraphicsDevice.ScissorRectangle;
        try
        {
            GraphicsDevice.SetRenderTarget(target);GraphicsDevice.Clear(Color.Transparent);
            paint();
            afterDraw?.Invoke();
        }
        finally {GraphicsDevice.SetRenderTargets(previous);GraphicsDevice.Viewport=viewport;GraphicsDevice.ScissorRectangle=scissor;}
    }
    private unsafe bool SupplyImage(string raw)
    {
        const string prefix="module:stardew/";if(!raw.StartsWith(prefix,StringComparison.Ordinal))return false;var key=raw[prefix.Length..];
        if(key.StartsWith("map-head/",StringComparison.Ordinal)){
            if(mapMarkers.TryImage(key,out var face,out var rect)){
                var pixels=new Color[rect.Width*rect.Height];face!.GetData(0,rect,pixels,0,pixels.Length);
                fixed(Color* p=pixels)NativeImage(raw,(IntPtr)p,rect.Width,rect.Height,0);
                return true;
            }
            return false;
        }
        if(key.StartsWith("mod-preview/",StringComparison.Ordinal)){
            if(mods.GetPreview(key[12..]) is not {} art)return false;
            NativeModPreview(raw,art.File,art.Crop);return true;
        }
        Texture2D? texture=key switch {"menu"=>Game1.menuTexture,"cursors"=>Game1.mouseCursors,"objects"=>Game1.objectSpriteSheet,
            "tools"=>Game1.toolSpriteSheet,"weapons"=>Game1.content.Load<Texture2D>("TileSheets/weapons"),
            "map"=>Game1.content.Load<Texture2D>("LooseSprites/map"),"cursors16"=>Game1.content.Load<Texture2D>("LooseSprites/Cursors_1_6"),
            "furniture"=>Game1.content.Load<Texture2D>("TileSheets/furniture"),_=>null};
        if(key=="big-craftables")texture=Game1.bigCraftableSpriteSheet;
        if(key=="map-winter")texture=Game1.content.Load<Texture2D>("LooseSprites/map_winter");
        if(texture!=null)
        {
#if !MACOS_PC_CORE
            if (QueueSheet(key,raw,texture)) return true;
#endif
            Upload(raw,texture,0);return true;
        }
        if(key.StartsWith("villager/")&&Game1.getCharacterFromName(key[9..]) is NPC npc)
        {Upload(raw,npc.Sprite.Texture,0);return true;}
        if(key.StartsWith("text/")||key.StartsWith("block/"))
        {
            if (MakeLabel(raw,key) is not {} label) return false;
            using var target=new RenderTarget2D(GraphicsDevice,label.Width,label.Height,false,SurfaceFormat.Color,DepthFormat.None);
            Render(target,()=>DrawLabel(label));
            Upload(raw,target,0);return true;
        }
        return false;
    }
    private sealed record Label(string Key, string Text, int Wrap, bool Bitmap, int Width, int Height);
    private Label? MakeLabel(string raw,string key)
    {
        string text;int wrap=0;
        if(key.StartsWith("block/")){int end=key.IndexOf('/',6);if(end<0)return null;int.TryParse(key[6..end],out wrap);text=key[(end+1)..];}
        else text=key[5..];
        if(text=="−")text="-";
        bool controlLabel=key.StartsWith("text/")&&ControlLabels.Contains(key[5..]);
        // One original bitmap font for all companion prose and numbers.
        // Controller labels retain their previous font and padded pixels.
        bool unicode=!controlLabel;
        if(unicode && bitmapFont==null)
        {
            bitmapFont=preparedFont?.Invoke() ?? new GameBitmapFont();
            preparedFont=null;
        }
        if(wrap>0&&!unicode)text=Game1.parseText(text,Game1.smallFont,wrap);
        var size=unicode?bitmapFont!.Measure(text,wrap):Game1.smallFont.MeasureString(text);
        int width=Math.Clamp(wrap>0?wrap:(int)Math.Ceiling(size.X)+(controlLabel?4:0),4,4096),height=Math.Clamp((int)Math.Ceiling(size.Y)+(controlLabel?8:0),4,2048);
        return new(raw,text,wrap,unicode,width,height);
    }
    private void DrawLabel(Label label)
    {
#if !MACOS_PC_CORE
        HostedCompanionMetrics.Mark(HostedCompanionMetrics.Interaction.Label);
#endif
        if(label.Bitmap) bitmapFont!.Draw(batch!,label.Text,label.Wrap,Game1.textColor);
        else batch!.DrawString(Game1.smallFont,label.Text,Vector2.Zero,Game1.textColor);
    }
    private static unsafe void Upload(string key,Texture2D image,long revision)
    {
        var pixels=new Color[image.Width*image.Height];
#if !MACOS_PC_CORE
        long started=key=="__preview"?HostedTimeline.Start():0;
#endif
        image.GetData(pixels);
#if !MACOS_PC_CORE
        HostedTimeline.Finish(HostedTimeline.Kind.AtlasRead,started,image.Width,image.Height);
#endif
        fixed(Color* pointer=pixels)NativeImage(key,(IntPtr)pointer,image.Width,image.Height,revision);
    }
#if !WINDOWS_DESKTOP
    [DllImport("__Internal",EntryPoint="starduo_native_callbacks")] private static extern void NativeCallbacks(ActionCallback action,InputCallback input,ImageCallback image);
#if !MACOS_PC_CORE
    [DllImport("__Internal",EntryPoint="starduo_reuse_inventory_preview")]
    private static extern int ReuseInventoryPreview(long currentRevision,long nextRevision);
    [DllImport("__Internal",EntryPoint="starduo_controller_can_rumble")]
    private static extern int ControllerCanRumble(int index);
    [DllImport("__Internal",EntryPoint="starduo_controller_vibration")]
    private static extern int ControllerVibration(int index,float left,float right,float leftTrigger,float rightTrigger);
    [DllImport("__Internal",EntryPoint="starduo_native_resume_failure")]
    private static extern void NativeResumeFailure(int loadingStarted,RetryCheckpointCallback? retry);
#endif
    [DllImport("__Internal",EntryPoint="starduo_native_attach")] private static extern void NativeAttach(IntPtr controller);
    [DllImport("__Internal",EntryPoint="starduo_native_publish")] private static extern void NativePublish(string json);
    [DllImport("__Internal",EntryPoint="starduo_native_image")] private static extern void NativeImage(string key,IntPtr pixels,int width,int height,long revision);
    [DllImport("__Internal",EntryPoint="starduo_supply_mod_preview")] private static extern void NativeModPreview(string key,string file,int crop);
    [DllImport("__Internal",EntryPoint="starduo_native_notice")] private static extern void NativeNotice(string message);
    [DllImport("__Internal",EntryPoint="starduo_native_keyboard_focus")] private static extern void NativeKeyboardFocus(long session,string text);
#endif
}
#endif
