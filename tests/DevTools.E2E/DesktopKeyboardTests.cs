using DevTools.Core.Mermaid;
using DevTools.Core.Shell;
using DevTools.Core.Storage;
using DevTools.UI.Tools.Mermaid;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace DevTools.E2E;

/// <summary>
/// v1.14.0. A browser tab must behave exactly as before (Alt+N, and the browser keeps Ctrl+N). With the test cookie that
/// turns the desktop window's keyboard on in this (Development) web host: Ctrl+N is New, the browser's own shortcuts are
/// cancelled, Monaco's find and the DevTools shortcuts still work.
/// </summary>
[Collection(AppCollection.Name)]
public class DesktopKeyboardTests(AppFixture app)
{
    // ---------- browser tab (unchanged) ----------

    [Fact]
    public async Task Browser_tab_keeps_Alt_N_and_leaves_Ctrl_N_to_the_browser()
    {
        await ResetMermaidAsync();
        var page = await app.NewPageAsync();
        await OpenMermaidAsync(page);
        await Expect(page.Locator("html[data-desktop-keyboard]")).ToHaveCountAsync(0);
        await WatchKeysAsync(page);
        var created = NewDiagramToasts(page);

        // Not cancelled, so the browser gets it (new window); the page makes no diagram.
        Assert.False(await PressAsync(page, "ControlOrMeta+n"));
        await page.WaitForTimeoutAsync(300);
        await Expect(created).ToHaveCountAsync(0);

        await page.Keyboard.PressAsync("Alt+n");
        await Expect(created).ToHaveCountAsync(1);
        await Expect(page.Locator("#mm-new .tip-shortcut")).ToHaveTextAsync(PlatformKeys.Label("Alt+N", "⌥N"));
        // Closed before the next test resets the drafts, so this page cannot save its draft late (500 ms debounce).
        await page.Context.CloseAsync();
    }

    // ---------- desktop window (test cookie) ----------

    [Fact]
    public async Task Desktop_Ctrl_N_makes_a_new_diagram_and_Alt_N_still_works()
    {
        await ResetMermaidAsync();
        var page = await DesktopPageAsync();
        await OpenMermaidAsync(page);
        var created = NewDiagramToasts(page);

        await page.Keyboard.PressAsync("ControlOrMeta+n");
        await Expect(created).ToHaveCountAsync(1);
        await Expect(page.Locator("#mm-name")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^untitled(-\d+)?\.mmd$"));
        await Expect(page.Locator("#mm-new .tip-shortcut")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex(@"^(Ctrl\+N|⌘N)$"));

        await page.Keyboard.PressAsync("Alt+n");
        await Expect(created).ToHaveCountAsync(2);
        await page.Context.CloseAsync();
    }

    [Fact]
    public async Task Desktop_Ctrl_N_focuses_quick_add_even_from_the_composer()
    {
        var page = await DesktopPageAsync();
        await AppFixture.OpenAsync(page, "/tools/tracker", tracker: true);
        await page.Locator("#capture-input").FocusAsync();
        await page.Keyboard.TypeAsync("half a thought");

        await page.Keyboard.PressAsync("ControlOrMeta+n");

        await Expect(page.Locator("#quick-add")).ToBeFocusedAsync();
        await Expect(page.Locator(".quick-add .keys")).ToHaveTextAsync(new System.Text.RegularExpressions.Regex("^(CtrlN|⌘N)$"));
        await Expect(page.Locator("#capture-input")).ToHaveValueAsync("half a thought"); // nothing typed or lost
        await app.CloseAndClearTrackerDraftAsync(page, "half a thought");
    }

    [Fact]
    public async Task Desktop_cancels_browser_shortcuts_but_not_DevTools_or_Monaco_keys()
    {
        await ResetMermaidAsync();
        var page = await DesktopPageAsync();
        await OpenMermaidAsync(page);
        await Expect(page.Locator("html[data-desktop-keyboard]")).ToHaveCountAsync(1);
        await WatchKeysAsync(page);

        // Focus on the page, not in an editor. Each would print, reload, go back or close in a WebView.
        await page.Locator("h1").FocusAsync();
        foreach (var key in new[] { "ControlOrMeta+p", "F5", "ControlOrMeta+r", "ControlOrMeta+Shift+r", "Alt+ArrowLeft", "Alt+ArrowRight", "ControlOrMeta+w", "ControlOrMeta+f", "F3", "ControlOrMeta+u", "ControlOrMeta+Equal", "ControlOrMeta+Minus" })
        {
            Assert.True(await PressAsync(page, key), $"{key} was not cancelled");
        }

        // DevTools shortcuts still work: the palette (Ctrl+K) and the shortcut help (F1) with its Desktop window column.
        await page.Keyboard.PressAsync("ControlOrMeta+k");
        await Expect(page.Locator(".palette")).ToBeVisibleAsync();
        await page.Keyboard.PressAsync("Escape");
        await page.Keyboard.PressAsync("F1");
        await Expect(page.Locator(".shortcut-dialog .shortcuts section h4").Nth(2)).ToHaveTextAsync("Desktop window");
        await Expect(page.Locator("#sc-desktop-note")).ToContainTextAsync("Browser shortcuts are off here");
        await page.Keyboard.PressAsync("Escape");
        await Expect(page.Locator(".shortcut-dialog")).ToHaveCountAsync(0);

        // Inside Monaco, Ctrl+F is Monaco's find, not the WebView's find bar. Ctrl+N makes sure an editor is open.
        await page.Keyboard.PressAsync("ControlOrMeta+n");
        await page.Locator("#mm-pane-source .monaco-editor .view-lines").ClickAsync();
        await page.Keyboard.PressAsync("ControlOrMeta+f");
        await Expect(page.Locator("#mm-pane-source .find-widget.visible")).ToBeVisibleAsync();

        // The mouse's back button does not leave the tool.
        await page.Mouse.MoveAsync(400, 400);
        var cancelled = await page.EvaluateAsync<bool>("""
            () => {
              const e = new MouseEvent('mouseup', { button: 3, bubbles: true, cancelable: true });
              document.body.dispatchEvent(e);
              return e.defaultPrevented;
            }
            """);
        Assert.True(cancelled);
        Assert.EndsWith("/tools/mermaid", page.Url, StringComparison.Ordinal);
        await page.Context.CloseAsync();
    }

    // The page confirms each New with a toast ("New diagram untitled.mmd"). Earlier tests can leave a draft behind (its
    // page saves 500 ms after the last change), so the toast is a steadier signal than the diagram's name.
    private static ILocator NewDiagramToasts(IPage page) => page.Locator(".toast", new() { HasText = "New diagram" });

    private async Task<IPage> DesktopPageAsync()
    {
        var page = await app.NewPageAsync();
        await page.Context.AddCookiesAsync([new Cookie { Name = DesktopKeyboard.TestCookie, Value = "1", Url = app.BaseUrl }]);
        return page;
    }

    // A capture listener added after shell.js's own: it runs last on window and sees whether the page cancelled the key.
    private static Task WatchKeysAsync(IPage page) => page.EvaluateAsync("""
        () => {
          window.__keys = [];
          window.addEventListener('keydown', e => window.__keys.push(e.defaultPrevented), true);
        }
        """);

    /// <summary>Presses <paramref name="key"/> and returns whether the page called preventDefault() on it.</summary>
    private static async Task<bool> PressAsync(IPage page, string key)
    {
        var before = await page.EvaluateAsync<int>("() => window.__keys.length");
        await page.Keyboard.PressAsync(key);
        await page.WaitForFunctionAsync($"() => window.__keys.length > {before}");
        return await page.EvaluateAsync<bool>("() => window.__keys[window.__keys.length - 1]");
    }

    private async Task ResetMermaidAsync()
    {
        var repository = app.Services.GetRequiredService<IDiagramRepository>();
        foreach (var diagram in await repository.ListAsync(ct: TestContext.Current.CancellationToken))
        {
            await repository.DeleteAsync(diagram.Id, TestContext.Current.CancellationToken);
        }

        var state = app.Services.GetRequiredService<IToolStateStore>();
        await state.DeleteAsync(MermaidPage.ToolId, MermaidPage.UiKey, TestContext.Current.CancellationToken);
        await state.DeleteAsync(MermaidPage.ToolId, MermaidPage.NewDraftKey, TestContext.Current.CancellationToken);
    }

    private static async Task OpenMermaidAsync(IPage page)
    {
        await AppFixture.OpenAsync(page, "/tools/mermaid");
        await page.Locator("html[data-mermaid-ready]").WaitForAsync(new() { State = WaitForSelectorState.Attached });
    }
}
