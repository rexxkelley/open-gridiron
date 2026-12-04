// SPDX-License-Identifier: GPL-3.0-only

using System.Runtime.CompilerServices;
using Godot;

namespace OpenGridiron.Client;

/// <summary>
/// Short fade for HUD panels. <c>Visible</c> turns on before a fade-in and turns off only when a fade-out ends, so
/// existing <c>Visible</c> checks keep describing what is on screen. A panel that is fading out releases focus and
/// takes no mouse or focus input until it is gone.
/// </summary>
internal static class UiPanelFade
{
    /// <summary>Fade length in seconds; short enough not to hold up the next decision.</summary>
    public const double Seconds = 0.18;

    private sealed class State
    {
        public Tween? Tween;
        public bool FadingOut;
        public Action? OnHidden;
    }

    private static readonly ConditionalWeakTable<Control, State> States = new();

    /// <summary>True while a fade-out runs. The panel is still <c>Visible</c> but must not take input.</summary>
    public static bool IsFadingOut(Control panel) => States.TryGetValue(panel, out State? state) && state.FadingOut;

    public static void Show(Control panel)
    {
        State state = States.GetOrCreateValue(panel);
        if (panel.Visible && !state.FadingOut)
        {
            return;
        }

        bool wasHidden = !panel.Visible;
        Stop(state);
        state.OnHidden = null;
        state.FadingOut = false;
        Enable(panel);
        panel.Visible = true;
        if (!panel.IsInsideTree())
        {
            panel.Modulate = Colors.White;
            return;
        }

        if (wasHidden)
        {
            panel.Modulate = new Color(1f, 1f, 1f, 0f);
        }

        state.Tween = Animate(panel, 1f, onDone: null);
    }

    /// <summary>Fades out, then sets <c>Visible</c> false and runs <paramref name="onHidden"/> once it is hidden.</summary>
    public static void Hide(Control panel, Action? onHidden = null)
    {
        State state = States.GetOrCreateValue(panel);
        if (state.FadingOut)
        {
            if (onHidden is not null && state.OnHidden is null)
            {
                state.OnHidden = onHidden;
            }

            return;
        }

        if (!panel.Visible)
        {
            onHidden?.Invoke();
            return;
        }

        Stop(state);
        ReleaseFocusWithin(panel);
        state.OnHidden = onHidden;
        if (!panel.IsInsideTree())
        {
            Finish(panel, state);
            return;
        }

        state.FadingOut = true;
        Block(panel);
        state.Tween = Animate(panel, 0f, onDone: () => Finish(panel, state));
    }

    /// <summary>Completes any running fade at once. Check code uses this because it steps without frames.</summary>
    public static void Settle(Control panel)
    {
        State state = States.GetOrCreateValue(panel);
        if (state.FadingOut)
        {
            Finish(panel, state);
        }
        else if (state.Tween is not null)
        {
            Stop(state);
            panel.Modulate = Colors.White;
        }
    }

    /// <summary>Sets visibility with no animation and cancels any fade in progress (pause suspension).</summary>
    public static void Snap(Control panel, bool visible)
    {
        State state = States.GetOrCreateValue(panel);
        Stop(state);
        state.OnHidden = null;
        state.FadingOut = false;
        Enable(panel);
        panel.Modulate = Colors.White;
        panel.Visible = visible;
    }

    private static Tween Animate(Control panel, float alpha, Action? onDone)
    {
        Tween tween = panel.CreateTween().SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
        tween.TweenProperty(panel, "modulate:a", alpha, Seconds);
        if (onDone is not null)
        {
            tween.TweenCallback(Callable.From(onDone));
        }

        return tween;
    }

    private static void Finish(Control panel, State state)
    {
        Action? onHidden = state.OnHidden;
        state.OnHidden = null;
        state.Tween = null;
        state.FadingOut = false;
        Enable(panel);
        panel.Modulate = Colors.White;
        panel.Visible = false;
        onHidden?.Invoke();
    }

    private static void Stop(State state)
    {
        state.Tween?.Kill();
        state.Tween = null;
    }

    private static void ReleaseFocusWithin(Control panel)
    {
        Control? focus = panel.IsInsideTree() ? panel.GetViewport()?.GuiGetFocusOwner() : null;
        if (focus is not null && (ReferenceEquals(focus, panel) || panel.IsAncestorOf(focus)))
        {
            focus.ReleaseFocus();
        }
    }

    private static void Block(Control panel)
    {
        panel.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Disabled;
        panel.MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Disabled;
    }

    private static void Enable(Control panel)
    {
        panel.FocusBehaviorRecursive = Control.FocusBehaviorRecursiveEnum.Inherited;
        panel.MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Inherited;
    }
}
