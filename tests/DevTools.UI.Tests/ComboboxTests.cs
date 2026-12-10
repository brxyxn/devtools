using Bunit;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Tests;

public class ComboboxTests : BunitContext
{
    private readonly List<string> _saved = [];

    private IRenderedComponent<Combobox> Render(string value = "qwen3:8b")
    {
        JSInterop.Mode = JSRuntimeMode.Loose; // FocusAsync from the chevron
        return Render<Combobox>(p => p
            .Add(c => c.Id, "model")
            .Add(c => c.Value, value)
            .Add(c => c.Options, ["llama3.1:8b", "qwen3:8b", "qwen3:32b"])
            .Add(c => c.ValueChanged, EventCallback.Factory.Create<string>(this, _saved.Add)));
    }

    private static IEnumerable<string> Options(IRenderedComponent<Combobox> combo) =>
        combo.FindAll("[role=option] .label").Select(o => o.TextContent);

    [Fact]
    public void Focus_opens_every_option_and_marks_the_current_one()
    {
        var combo = Render();
        Assert.Empty(combo.FindAll("[role=listbox]"));

        combo.Find("input").Focus();

        Assert.Equal(["llama3.1:8b", "qwen3:8b", "qwen3:32b"], Options(combo));
        Assert.Equal("true", combo.Find("input").GetAttribute("aria-expanded"));
        var current = combo.Find(".combo-option.is-sel");
        Assert.Equal("qwen3:8b", current.QuerySelector(".label")!.TextContent);
        Assert.Equal("true", current.GetAttribute("aria-selected"));
    }

    [Fact]
    public void Typing_filters_and_highlights_the_match()
    {
        var combo = Render();
        combo.Find("input").Focus();

        combo.Find("input").Input("qwen");

        Assert.Equal(["qwen3:8b", "qwen3:32b"], Options(combo));
        Assert.Equal("qwen", combo.Find("mark").TextContent);
    }

    [Fact]
    public void Arrow_down_and_enter_pick_an_option()
    {
        var combo = Render();
        var input = combo.Find("input");
        input.Focus();
        input.Input("qwen");

        input.KeyDown("ArrowDown");
        input.KeyDown("ArrowDown");
        input.KeyDown("Enter");

        Assert.Equal(["qwen3:32b"], _saved);
        Assert.Empty(combo.FindAll("[role=listbox]"));
    }

    [Fact]
    public void Clicking_an_option_picks_it()
    {
        var combo = Render();
        combo.Find("input").Focus();

        combo.Fire(c => c.FindAll("[role=option]")[0], e => e.Click());

        Assert.Equal(["llama3.1:8b"], _saved);
        Assert.Equal("llama3.1:8b", combo.Find("input").GetAttribute("value"));
    }

    [Fact]
    public void Typed_text_that_matches_nothing_is_kept_on_blur()
    {
        var combo = Render();
        var input = combo.Find("input");
        input.Focus();

        input.Input("  my-model:latest ");
        Assert.Contains("No match", combo.Find(".combo-empty").TextContent);
        input.Blur();

        Assert.Equal(["my-model:latest"], _saved);
    }

    [Fact]
    public void Enter_without_a_highlighted_row_keeps_the_typed_text()
    {
        var combo = Render();
        var input = combo.Find("input");
        input.Focus();

        input.Input("qwen3"); // matches two options, but none is highlighted
        input.KeyDown("Enter");

        Assert.Equal(["qwen3"], _saved);
    }

    [Fact]
    public void Escape_closes_without_saving()
    {
        var combo = Render();
        var input = combo.Find("input");
        input.Focus();

        input.KeyDown("Escape");

        Assert.Empty(combo.FindAll("[role=listbox]"));
        Assert.Empty(_saved);
    }

    [Fact]
    public void Blur_without_a_change_does_not_save()
    {
        var combo = Render();
        combo.Find("input").Focus();

        combo.Find("input").Blur();

        Assert.Empty(_saved);
    }

    [Fact]
    public void Chevron_toggles_the_list()
    {
        var combo = Render();

        combo.Find(".combo-toggle").Click();
        Assert.Equal(3, combo.FindAll("[role=option]").Count);

        combo.Find(".combo-toggle").Click();
        Assert.Empty(combo.FindAll("[role=listbox]"));
    }

    [Fact]
    public void Without_options_it_is_a_plain_text_field()
    {
        var combo = Render<Combobox>(p => p
            .Add(c => c.Value, "")
            .Add(c => c.ValueChanged, EventCallback.Factory.Create<string>(this, _saved.Add)));
        var input = combo.Find("input");

        input.Focus();
        input.Input("my-deployment");

        Assert.Empty(combo.FindAll(".combo-toggle"));
        Assert.Empty(combo.FindAll("[role=listbox]"));
        input.Blur();
        Assert.Equal(["my-deployment"], _saved);
    }
}
