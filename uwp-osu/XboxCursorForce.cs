using System;
using osu.Framework.Allocation;
using osu.Framework.Graphics;
using osu.Framework.Graphics.Containers;
using osu.Framework.Graphics.Cursor;
using osu.Framework.Input.Events;
using osu.Game;
using osu.Game.Graphics.Cursor;
using osu.Game.Rulesets.UI;
using osu.Game.Screens;

namespace UwpOsu;

/// <summary>
/// Keeps the original osu! cursor (the skin "cursor" sprite / default menu cursor drawable) visible everywhere,
/// replacing the plain Windows arrow the Xbox shell draws on top of the swap chain.
///
/// Why the game cursor normally never shows under the dev-mode mouse spoof:
/// 1. MenuCursorContainer pops itself out whenever the last input was not a real Windows mouse event — with the
///    pad or the stick-emulated pointer that is basically always true, so the osu! cursor stays hidden in menus.
///    This component overrides that decision every frame once a hardware mouse has been seen and the current
///    screen wants its cursor (IOsuScreen.CursorVisible), so the osu! cursor appears exactly where it would on PC.
/// 2. Gameplay hands the singular user cursor to the ruleset's own CursorContainer (DrawableRuleset : IProvideCursor);
///    we pin that container's render state too, so a missed platform "cursor visible" flip can never leave it
///    invisible mid-transition.
/// The Windows arrow itself is hidden from MainPage as soon as a real mouse is detected (CoreWindow.PointerCursor = null),
/// so only the osu! cursor remains. The pin is re-applied in Update() before every draw, so there is no flicker, and it
/// yields automatically where osu! legitimately hides the cursor (intro, videos, idle screensaver, dialog handoffs).
/// </summary>
public partial class XboxCursorForce : CompositeDrawable
{
    private readonly Action<string> log;

    public XboxCursorForce(Action<string> log)
    {
        this.log = log;
        RelativeSizeAxes = Axes.Both;
    }

    /// <summary>Set by MainPage the moment a genuine hardware mouse is detected through the manifest spoof.</summary>
    public volatile bool HardwareMouseActive;

    private GlobalCursorDisplay cursorDisplay = null!;
    private MenuCursorContainer menuCursor = null!;
    private CursorContainer? pinnedGameplayCursor;
    private bool loggedMenu;

    [Resolved]
    private OsuGame game { get; set; } = null!;

    [BackgroundDependencyLoader]
    private void load()
    {
        // Assigned during OsuGameBase content load, before any screen pushes — safe to grab here.
        cursorDisplay = game.GlobalCursorDisplay;
        menuCursor = cursorDisplay.MenuCursor;
    }

    protected override void Update()
    {
        base.Update();

        if (!HardwareMouseActive || cursorDisplay == null || menuCursor == null)
            return;

        // Do not fight screens that intentionally hide the cursor (intro, video playback, idle, transitions).
        if ((game.ScreenStack.CurrentScreen as IOsuScreen)?.CursorVisible != true)
        {
            releaseGameplayPin();
            return;
        }

        // In gameplay the ruleset provides its own osu! cursor (DrawableRuleset via IProvideCursor). Pin that one
        // rendered and leave the menu cursor alone — same authority order as GlobalCursorDisplay uses per frame.
        var playfieldCursor = (game.ScreenStack.CurrentScreen as IProvideCursor)?.Cursor
                              ?? findPlayfieldCursor();

        if (playfieldCursor != null && !ReferenceEquals(playfieldCursor, menuCursor))
        {
            if (playfieldCursor.State.Value == Visibility.Visible && playfieldCursor.VisibilityState.Value != VisibilityState.Visible)
                playfieldCursor.VisibilityState.Value = VisibilityState.Visible;

            if (!ReferenceEquals(pinnedGameplayCursor, playfieldCursor))
            {
                releaseGameplayPin();
                pinnedGameplayCursor = playfieldCursor;
            }

            return;
        }

        releaseGameplayPin();

        // Force the menu cursor visible: MenuCursorContainer.updateState() would PopOut() because the last input
        // (pad / emulated pointer) is not a real mouse. Setting State makes its own logic agree; setting
        // VisibilityState right after covers the same frame even while a PopIn/PopOut animation is mid-flight.
        if (menuCursor.State.Value != Visibility.Visible)
            menuCursor.State.Value = Visibility.Visible;

        if (menuCursor.VisibilityState.Value != VisibilityState.Visible)
            menuCursor.VisibilityState.Value = VisibilityState.Visible;

        if (!loggedMenu)
        {
            loggedMenu = true;
            log("osu! cursor takeover active (hardware mouse seen): menu cursor forced visible");
        }
    }

    // Fallback for gameplay hosts that surface the cursor through the playfield rather than the screen itself.
    private CursorContainer? findPlayfieldCursor()
    {
        try
        {
            foreach (var dr in game.ScreenStack.CurrentScreen?.ChildrenOfType<DrawableRuleset>().ToArray() ?? Array.Empty<DrawableRuleset>())
            {
                if (dr is IProvideCursor p && p.ProvidingUserCursor)
                    return p.Cursor;
            }
        }
        catch
        {
            // tree still loading; next frame will retry
        }

        return null;
    }

    private void releaseGameplayPin()
    {
        if (pinnedGameplayCursor == null)
            return;

        // Let the framework's own visibility logic take over again when leaving the screen that provided the cursor.
        if (pinnedGameplayCursor.IsAlive)
            pinnedGameplayCursor.VisibilityState.UnbindFromReadonly();

        pinnedGameplayCursor = null;
    }
}
