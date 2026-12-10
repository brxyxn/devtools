using AngleSharp.Dom;
using Bunit;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;

namespace DevTools.UI.Tests;

/// <summary>
/// bUnit's event helpers (<c>Click()</c>, <c>Change()</c>, <c>KeyDown()</c>…), run on the renderer's dispatcher so that
/// finding the element's event handler and dispatching to it happen in one step.
/// </summary>
/// <remarks>
/// Why: bUnit reads the element's handler ID on the test thread, then posts the event to the renderer. When the page
/// re-renders in between (a debounce, a restore or a timer finishing on the dispatcher), that ID no longer exists and the
/// test fails with <c>UnknownEventHandlerIdException</c> — only on a busy machine, which is why CI saw it and laptops
/// mostly did not. On the dispatcher nothing else can render between the two steps.
/// </remarks>
// DEV NOTE: these replace bUnit's methods without touching a single test. For an extension method call, C# first looks
// in the namespace the calling code is declared in (DevTools.UI.Tests), and only then in the namespaces brought in by
// `using` (Bunit). Same names and parameters here therefore win over bUnit's. Go has nothing like it (no overloading);
// in TS it is closer to shadowing an import with a local function of the same name.
// The Dispatcher is Blazor's single-threaded "UI thread" (one goroutine that owns the render tree); InvokeAsync from
// the test thread queues the work there, and from code already on it runs the work inline.
internal static class AtomicEvents
{
    public static void Click(this IElement element, MouseEventArgs? eventArgs = null) =>
        Run(element, () => EventHandlerDispatchExtensions.Click(element, eventArgs!));

    public static void DoubleClick(this IElement element, MouseEventArgs? eventArgs = null) =>
        Run(element, () => EventHandlerDispatchExtensions.DoubleClick(element, eventArgs!));

    public static void Change<T>(this IElement element, T value) =>
        Run(element, () => EventHandlerDispatchExtensions.Change(element, value));

    public static void Input<T>(this IElement element, T value) =>
        Run(element, () => EventHandlerDispatchExtensions.Input(element, value));

    public static void Focus(this IElement element, FocusEventArgs? eventArgs = null) =>
        Run(element, () => EventHandlerDispatchExtensions.Focus(element, eventArgs!));

    public static void Blur(this IElement element, FocusEventArgs? eventArgs = null) =>
        Run(element, () => EventHandlerDispatchExtensions.Blur(element, eventArgs!));

    public static void KeyDown(this IElement element, Key key, bool repeat = false, string? type = null) =>
        Run(element, () => EventHandlerDispatchExtensions.KeyDown(element, key, repeat, type!));

    public static void KeyDown(this IElement element, KeyboardEventArgs eventArgs) =>
        Run(element, () => EventHandlerDispatchExtensions.KeyDown(element, eventArgs));

    public static Task KeyDownAsync(this IElement element, KeyboardEventArgs eventArgs) =>
        Dispatcher(element).InvokeAsync(() => EventHandlerDispatchExtensions.KeyDownAsync(element, eventArgs));

    /// <summary>
    /// Picks an element and fires an event on it in one dispatcher turn: <c>layout.Fire(c => c.FindAll("tr")[3], e => e.Click())</c>.
    /// </summary>
    // Needed for elements picked out of FindAll(...): unlike Find(...), bUnit doesn't look those up again after a
    // render, so one picked on the test thread can already be gone when the event fires.
    public static void Fire<TComponent>(this IRenderedComponent<TComponent> cut, Func<IRenderedComponent<TComponent>, IElement> pick, Action<IElement> fire)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => fire(pick(cut))).GetAwaiter().GetResult();

    /// <summary>The async form of <see cref="Fire{TComponent}"/>, for handlers the test must wait for (<c>KeyDownAsync</c>).</summary>
    public static Task FireAsync<TComponent>(this IRenderedComponent<TComponent> cut, Func<IRenderedComponent<TComponent>, IElement> pick, Func<IElement, Task> fire)
        where TComponent : IComponent =>
        cut.InvokeAsync(() => fire(pick(cut)));

    // Blocks only until the event has been handed to the component (bUnit's own Click() doesn't wait for an async
    // handler either), so the behaviour of every test stays the same.
    private static void Run(IElement element, Action fire) =>
        Dispatcher(element).InvokeAsync(fire).GetAwaiter().GetResult();

    private static Dispatcher Dispatcher(IElement element) =>
        // bUnit keeps its context as a service of the AngleSharp document the markup was parsed into.
        (element.Owner?.Context.GetService<BunitContext>() ?? throw new InvalidOperationException("The element was not rendered by bUnit."))
        .Renderer.Dispatcher;
}
