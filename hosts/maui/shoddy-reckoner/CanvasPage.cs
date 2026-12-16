// Copyright (c) Stephen Vincent Foster and Shoddy Language contributors.
// Licensed under the MIT License. See the LICENSE file in the project root.

using Shoddy.Maui;
using Shoddy.Runtime;

namespace ShoddyReckoner;

/// <summary>
/// A page that HOLDS a drawing (B1.4b): the scribbler canvas laid out
/// by MAUI with ordinary chrome around it — a picture inside the app's
/// UI, never the app's UI. Opened when the calculator draws (a plotter
/// chart, a turtle drawing — B4.5), closed by the navigation bar's own
/// back affordance or by the program's own close, whichever comes
/// first; MarkClosed arbitrates so the two cannot double-count. A page
/// pushed on top of this one hides it without closing it: the window is
/// still open and still gets its ticks.
/// </summary>
public sealed class CanvasPage : ContentPage
{
    readonly ScribblerHandle handle;

    public CanvasPage(ScribblerCanvasView view, ScribblerHandle handle)
    {
        this.handle = handle;
        Title = "Drawing";
        BackgroundColor = Colors.Black;
        Content = view;
    }

    protected override void OnNavigatedFrom(NavigatedFromEventArgs args)
    {
        base.OnNavigatedFrom(args);
        // Gone from the stack: the user went back past it, or the
        // program's close removed it. Still on the stack: another page
        // was pushed over it, and the window stays open. For a page the
        // program closed the handle is already closed and nothing is
        // queued; for one the user left, a Quit is.
        if (!Navigation.NavigationStack.Contains(this))
            MauiScribblerBackend.NoteDismissed(handle);
    }
}

/// <summary>
/// Installs the two content backends at startup (B1.4a): the scribbler
/// canvas — presented as a pushed CanvasPage — and the buzzer. Content
/// surfaces only; no app screen is drawn through either (B1.4).
/// </summary>
public static class Backends
{
    static readonly Dictionary<ScribblerCanvasView, CanvasPage> open = new();

    public static void Install()
    {
        MauiScribblerBackend.Install(
            present: (view, handle) =>
            {
                var page = new CanvasPage(view, handle);
                open[view] = page;
                _ = Shell.Current.Navigation.PushAsync(page);
            },
            dismiss: view =>
            {
                // The page of the window the program closed, wherever it
                // sits in the stack; every other page stays.
                if (!open.Remove(view, out CanvasPage? page)) return;
                INavigation nav = Shell.Current.Navigation;
                if (nav.NavigationStack.LastOrDefault() == page)
                    _ = nav.PopAsync();
                else if (nav.NavigationStack.Contains(page))
                    nav.RemovePage(page);
            });
        MauiAudioBackend.Install();
    }
}
