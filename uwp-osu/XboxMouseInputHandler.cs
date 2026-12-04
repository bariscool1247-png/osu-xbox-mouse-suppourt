// Copyright (c) Aei. Licensed under the MIT Licence.
// See the LICENSE file in the repository root for full licence text.

using System.Collections.Generic;
using osu.Framework.Input.Handlers;
using osu.Framework.Input.StateChanges;
using osu.Framework.Platform;
using osuTK.Input;

namespace UwpOsu;

/// <summary>
/// Injects genuine hardware-mouse events (delivered by the Xbox shell thanks to the manifest spoof in
/// Package.appxmanifest) straight into the framework's input state, instead of relaying them through
/// the platform window as synthetic pointer events.
///
/// Why this matters for the original osu! cursor:
/// MenuCursorContainer hides itself whenever the last input was not a real mouse device
/// (<c>HideCursorOnNonMouseInput</c> + its internal <c>MouseInputDetector</c>). With the pad-driven or
/// stick-emulated console pointer that condition is basically always "not a mouse", so the authentic
/// osu! skin cursor never shows. Events posted through this handler come from a genuine
/// <see cref="IStatefulDevice"/>, so osu! believes a real mouse is present and shows its own cursor
/// natively - no visibility hacks needed anywhere else.
///
/// All posting goes through <see cref="UwpHostBridge"/> calls, which marshal onto the correct threads,
/// so <see cref="PumpState"/> is safe to call from any thread (the game update loop).
/// </summary>
public partial class XboxMouseInputHandler : InputHandler
{
    /// <summary>Set by MainPage the moment a genuine hardware mouse is detected (XAML/CoreWindow event or Raw Input).</summary>
    public volatile bool MousePresent;

    private readonly List<IInput> events = new List<IInput>();
    private readonly object pendingLock = new object();

    private float lastX = float.MinValue;
    private float lastY = float.MinValue;
    private int buttons;
    private float scrollH;
    private float scrollV;

    /// <summary>Queue a hardware mouse position (in unscaled DIPs, i.e. the coordinates XAML reports).</summary>
    public void PostMove(float x, float y)
    {
        lock (pendingLock)
        {
            lastX = x;
            lastY = y;
        }
    }

    /// <summary>Queue a hardware mouse button (index 0..4 = left/middle/right/x1/x2).</summary>
    public void PostButton(int index, bool pressed)
    {
        lock (pendingLock)
        {
            if (pressed)
                buttons |= 1 << index;
            else
                buttons &= ~(1 << index);
        }
    }

    /// <summary>Queue wheel movement in notches (+ = away from the user / right).</summary>
    public void PostScroll(float horizontal, float vertical)
    {
        lock (pendingLock)
        {
            scrollH += horizontal;
            scrollV += vertical;
        }
    }

    public override bool Initialize(GameHost host)
    {
        if (!base.Initialize(host))
            return false;

        Enabled.BindValueChanged(_ =>
        {
            lock (pendingLock)
            {
                events.Clear();
                buttons = 0;
                scrollH = scrollV = 0;
                lastX = lastY = float.MinValue;
            }
        }, true);

        // The game update loop drains the queue on the input thread, where state applies cleanly.
        host.UpdateThread.Scheduler.AddDelayed(pump, 0, true);
        return true;
    }

    private void pump()
    {
        if (!Enabled.Value || !MousePresent)
            return;

        List<IInput> toPost;

        lock (pendingLock)
        {
            if (events.Count == 0)
                return;

            toPost = new List<IInput>(events);
            events.Clear();
        }

        InputState.Post(toPost);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                Host?.UpdateThread.Scheduler.Add(() => { }); // ensure no dangling scheduled delegate after teardown
            }
            catch
            {
                // host already gone
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>Builds the queued frame's input list (called under <see cref="pendingLock"/>).</summary>
    private void buildEvents()
    {
        // order: move first, then button states, then scrolls, matching how a physical device would report.
        if (lastX != float.MinValue)
            events.Add(new MousePositionAbsolute { Position = new osuTK.Vector2(lastX, lastY) });

        postKey(MouseButton.Left, (buttons & (1 << 0)) != 0);
        postKey(MouseButton.Middle, (buttons & (1 << 1)) != 0);
        postKey(MouseButton.Right, (buttons & (1 << 2)) != 0);
        postKey(MouseButton.Button1, (buttons & (1 << 3)) != 0);
        postKey(MouseButton.Button2, (buttons & (1 << 4)) != 0);

        if (scrollH != 0)
            events.Add(new ScrollRelative(Axis.X) { Amount = new osuTK.Vector2(scrollH, 0) }.GetBaseInputs());

        if (scrollV != 0)
            events.Add(new ScrollRelative(Axis.Y) { Amount = new osuTK.Vector2(0, scrollV) }.GetBaseInputs());

        scrollH = scrollV = 0;
    }

    private void postKey(MouseButton button, bool pressed) => events.Add(new MouseButton(button) { State = pressed });

    // Called by UwpHostBridge's public Post* entry points (MainPage wires them up).
    internal void enqueue(System.Action addUnderLock)
    {
        lock (pendingLock)
        {
            addUnderLock();
            buildEventsLocked();
        }
    }

    private void buildEventsLocked()
    {
        events.Clear();
        buildEvents();
    }
}
