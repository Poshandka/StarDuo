#if PRECOMPILED_PC_CORE && !MACOS_PC_CORE
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewValley;

internal sealed partial class MobileMoveIt
{
    private Point pressStart;
    private bool pressing, dragging, padCursor;
    private MoveItPad pad;

    internal void Repeat(bool enabled) => Continuous=enabled;

    internal void Gesture(string action, Point tile)
    {
        if (location==null) return;
        try
        {
            switch (action)
            {
                case "world.preview":
                    pressing=location.isTileOnMap(tile);
                    pressStart=tile;
                    padCursor=dragging=releasePending=false;
                    break;
                case "world.hold":
                case "world.drag":
                    if (!pressing) return;
                    if (owned==null && corner==null && !Pick(pressStart,!Continuous))
                    { pressing=false;return; }
                    if (action=="world.drag") { dragging=true;Aim(tile); }
                    break;
                case "world.move_release":
                    if (!dragging || !pressing) return;
                    dragging=pressing=false;
                    if (corner is { } start)
                    {
                        if (location.isTileOnMap(tile)) Select(Span(start,tile),!Continuous);
                        else Deselect();
                        return;
                    }
                    if (owned==null) return;
                    if (!location.isTileOnMap(tile) || tile==source)
                    { Deselect();return; }
                    Aim(tile);
                    releasePending=true;
                    break;
                case "world.tap":
                    pressing=dragging=padCursor=false;
                    Tap(tile);
                    break;
                case "world.drag_end":
                case "world.preview_cancel":
                case "camera.begin":
                    if (dragging || (releasePending && action!="world.preview_cancel") ||
                        corner!=null && action!="world.preview_cancel") Deselect();
                    pressing=dragging=false;
                    break;
            }
        }
        catch (Exception e) { Abort(e); }
    }

    // GetHostedManualState still sees the original sample. The game's own
    // input loop receives a neutral controller while our grid owns it.
    internal bool CapturesPad(in GamePadState state) => Active || pad.Captured ||
        (state.IsButtonDown(MoveItPad.Shortcut) && Free);

    internal bool Pad(in GamePadState state, double elapsed)
    {
        var stick=state.ThumbSticks.Left;
        Buttons keys=0;
        void Key(Buttons key,ButtonState button) { if (button==ButtonState.Pressed) keys|=key; }
        var b=state.Buttons;
        Key(Buttons.LeftStick,b.LeftStick);Key(Buttons.RightStick,b.RightStick);
        if (!Active && !pad.Captured && keys!=MoveItPad.Shortcut)
        {
            pad=default;
            return false;
        }
        Key(Buttons.A,b.A);Key(Buttons.B,b.B);Key(Buttons.X,b.X);Key(Buttons.Y,b.Y);
        Key(Buttons.LeftShoulder,b.LeftShoulder);Key(Buttons.RightShoulder,b.RightShoulder);
        var d=state.DPad;
        Key(Buttons.DPadLeft,d.Left);Key(Buttons.DPadRight,d.Right);
        Key(Buttons.DPadDown,d.Down);Key(Buttons.DPadUp,d.Up);
        var command=pad.Sample(keys,stick.X,stick.Y,elapsed,Active,out int dx,out int dy);
        if (command==MoveItPad.Command.Toggle)
        {
            if (Active) Stop();
            else if (Free)
            {
                Begin();
                padCursor=Active;
                if (Active) Hint("A 确认，B 取消，LB 多选，RB 复制，X 撤销，Y 连续");
            }
            return Active || pad.Captured;
        }
        if (location==null) return pad.Captured;
        if (command==MoveItPad.Command.None) return true;

        // Changing input device cannot finish a pending finger drop.
        pressing=dragging=releasePending=false;
        padCursor=true;
        switch (command)
        {
            case MoveItPad.Command.Cancel:
                if (owned!=null || corner!=null) Deselect(); else Stop();
                break;
            case MoveItPad.Command.Multi:
                SetMode(true,!MultiSelect);
                break;
            case MoveItPad.Command.Copy:
                SetMode(false,!CopyMode);
                break;
            case MoveItPad.Command.Undo:
                if (CanUndo) Undo(); else Hint("没有可撤销的搬移");
                break;
            case MoveItPad.Command.ToggleRepeat:
                Repeat(!Continuous);
                Hint(Continuous?"已开启连续搬移":"已关闭连续搬移");
                break;
            case MoveItPad.Command.Select:
                Tap(preview);
                break;
            case MoveItPad.Command.Move:
                var next=new Point(preview.X+dx,preview.Y+dy);
                var view=Game1.viewport;
                int x=next.X*64+32,y=next.Y*64+32;
                if (location.isTileOnMap(next) && x>=view.X && y>=view.Y &&
                    x<view.X+view.Width && y<view.Y+view.Height) Aim(next);
                break;
        }
        return true;
    }
}
#endif
