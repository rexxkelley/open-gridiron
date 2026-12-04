// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Play-caller grid scrolling over real frames: the mouse wheel over a play card scrolls the grid, and moving
/// keyboard focus down the grid keeps the focused card fully on screen.
/// </summary>
internal static class PlayCallerScrollChecks
{
    public static async Task RunAsync(ExhibitionPlayCallerUi caller, Viewport viewport, Func<int, Task> waitFrames)
    {
        await waitFrames(4);
        ScrollContainer scroll = caller.GridScrollForCheck;
        PlayCallerCategory? overflowing = null;
        foreach (PlayCallerCategory category in Enum.GetValues<PlayCallerCategory>())
        {
            caller.SelectCategoryForCheck(category);
            await waitFrames(3);
            float content = scroll.GetChild<Control>(0).Size.Y;
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_CALLER_SCROLL_CATEGORY {category} cards={caller.VisibleCards.Count} content={content:F0} view={scroll.Size.Y:F0} max={scroll.GetVScrollBar().MaxValue:F0}"));
            if (overflowing is null && content > scroll.Size.Y + 40)
            {
                overflowing = category;
            }
        }

        Require(overflowing is not null, "Some play-caller tab must hold more plays than fit, to exercise scrolling.");
        caller.SelectCategoryForCheck(overflowing!.Value);
        await waitFrames(3);
        scroll.ScrollVertical = 0;
        await waitFrames(2);

        // Mouse wheel over the first card.
        Button first = caller.CardButtonForCheck(caller.VisibleCards[0].Key)!;
        Vector2 at = first.GetGlobalRect().GetCenter();
        viewport.PushInput(new InputEventMouseMotion { Position = at, GlobalPosition = at }, true);
        await waitFrames(2);
        foreach (bool pressed in new[] { true, false })
        {
            viewport.PushInput(new InputEventMouseButton
            {
                ButtonIndex = MouseButton.WheelDown, Pressed = pressed, Factor = 1, Position = at, GlobalPosition = at
            }, true);
        }

        await waitFrames(3);
        int wheel = scroll.ScrollVertical;
        GD.Print($"OPENGRIDIRON_CALLER_SCROLL_WHEEL scroll={wheel}");
        Require(wheel > 0, "Mouse wheel over a play card must scroll the play grid.");

        // Keyboard / D-pad: walk focus down through every row; the focused card must stay inside the grid view.
        scroll.ScrollVertical = 0;
        await waitFrames(2);
        caller.FocusCardByKeyForCheck(caller.VisibleCards[0].Key);
        await waitFrames(2);
        int worstOutside = 0;
        float viewTop = scroll.GetGlobalRect().Position.Y, viewHeight = scroll.Size.Y, worstShift = 0;
        int rows = (caller.VisibleCards.Count + 2) / 3 + 1;
        for (int step = 0; step < rows; step++)
        {
            viewport.PushInput(new InputEventAction { Action = "ui_down", Pressed = true });
            viewport.PushInput(new InputEventAction { Action = "ui_down", Pressed = false });
            await waitFrames(3);
            if (viewport.GuiGetFocusOwner() is not Control focused)
            {
                continue;
            }

            Rect2 view = scroll.GetGlobalRect();
            Rect2 card = focused.GetGlobalRect();
            int outside = (int)MathF.Ceiling(MathF.Max(0, MathF.Max(view.Position.Y - card.Position.Y, card.End.Y - view.End.Y)));
            worstOutside = Math.Max(worstOutside, outside);
            worstShift = MathF.Max(worstShift, MathF.Max(MathF.Abs(view.Position.Y - viewTop), MathF.Abs(view.Size.Y - viewHeight)));
            GD.Print(string.Create(CultureInfo.InvariantCulture,
                $"OPENGRIDIRON_CALLER_SCROLL_FOCUS step={step} focus={focused.Name} scroll={scroll.ScrollVertical} outside_px={outside} view={view}"));
        }

        Require(scroll.ScrollVertical > 0, "Moving focus down the grid must scroll it.");
        Require(worstShift <= 0.5f, $"The play grid must not move or resize while browsing (shifted {worstShift:F0}px).");
        Require(worstOutside <= 1, $"The focused play card must stay fully visible while browsing ({worstOutside}px clipped).");
        GD.Print(string.Create(CultureInfo.InvariantCulture,
            $"OPENGRIDIRON_PLAY_CALLER_SCROLL_OK tab={overflowing} wheel={wheel} focus_clip_px={worstOutside} grid_shift_px={worstShift:F0}"));
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("OPENGRIDIRON_PLAY_CALLER_SCROLL_FAIL " + message);
        }
    }
}
