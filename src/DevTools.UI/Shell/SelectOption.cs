namespace DevTools.UI.Shell;

/// <summary>One row of a <see cref="Select{TValue}"/>: the value it sets and the text it shows.</summary>
public sealed record SelectOption<TValue>(TValue Value, string Label);
