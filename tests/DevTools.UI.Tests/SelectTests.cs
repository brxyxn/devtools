using Bunit;
using DevTools.UI.Shell;
using Microsoft.AspNetCore.Components;

namespace DevTools.UI.Tests;

public class SelectTests : BunitContext
{
    private static readonly SelectOption<int>[] _priorities = [new(0, "No priority"), new(1, "P1"), new(2, "P2"), new(3, "P3")];

    private readonly List<int> _saved = [];

    private IRenderedComponent<Select<int>> Render(int value = 0)
    {
        JSInterop.Mode = JSRuntimeMode.Loose; // FocusAsync on click
        return Render<Select<int>>(p => p
            .Add(c => c.Id, "priority")
            .Add(c => c.Value, value)
            .Add(c => c.Options, _priorities)
            .Add(c => c.AriaLabel, "Priority")
            .Add(c => c.ValueChanged, EventCallback.Factory.Create<int>(this, _saved.Add)));
    }

    [Fact]
    public void Shows_the_chosen_label_and_opens_on_click()
    {
        var select = Render(2);
        Assert.Equal("P2", select.Find(".select-value").TextContent);
        Assert.Equal("Priority", select.Find("[role=combobox]").GetAttribute("aria-label"));

        select.Find("[role=combobox]").Click();

        Assert.Equal(["No priority", "P1", "P2", "P3"], select.FindAll("[role=option] .label").Select(o => o.TextContent));
        Assert.Equal("true", select.Find(".combo-option.is-sel").GetAttribute("aria-selected"));
    }

    [Fact]
    public void Clicking_an_option_picks_it_and_closes()
    {
        var select = Render();
        select.Find("[role=combobox]").Click();

        select.Fire(c => c.FindAll("[role=option]")[3], e => e.Click());

        Assert.Equal([3], _saved);
        Assert.Empty(select.FindAll("[role=listbox]"));
    }

    [Fact]
    public void Keyboard_opens_moves_and_picks()
    {
        var select = Render();
        var trigger = select.Find("[role=combobox]");

        trigger.KeyDown(" ");
        Assert.Equal("true", select.Find("[role=combobox]").GetAttribute("aria-expanded"));
        trigger.KeyDown("ArrowDown");
        trigger.KeyDown("ArrowDown");
        trigger.KeyDown("Enter");

        Assert.Equal([2], _saved);
        Assert.Empty(select.FindAll("[role=listbox]"));
    }

    [Fact]
    public void Escape_closes_without_picking_and_blur_closes()
    {
        var select = Render();
        var trigger = select.Find("[role=combobox]");

        trigger.KeyDown("ArrowDown");
        trigger.KeyDown("ArrowDown");
        trigger.KeyDown("Escape");
        Assert.Empty(select.FindAll("[role=listbox]"));

        trigger.Click();
        trigger.Blur();
        Assert.Empty(select.FindAll("[role=listbox]"));
        Assert.Empty(_saved);
    }

    [Fact]
    public void Typing_a_letter_on_a_closed_select_picks_the_next_match()
    {
        var select = Render(1);

        select.Find("[role=combobox]").KeyDown("p");

        Assert.Equal([2], _saved); // after P1 comes P2
        Assert.Empty(select.FindAll("[role=listbox]"));
    }

    [Fact]
    public void Picking_the_current_value_does_not_report_a_change()
    {
        var select = Render(1);
        select.Find("[role=combobox]").Click();

        select.Fire(c => c.FindAll("[role=option]")[1], e => e.Click());

        Assert.Empty(_saved);
    }
}
