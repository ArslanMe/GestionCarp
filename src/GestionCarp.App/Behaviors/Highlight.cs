using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;

namespace GestionCarp.App.Behaviors;

/// <summary>Un trozo de texto; <see cref="Match"/> indica si coincide con la búsqueda.</summary>
public sealed record TextPart(string Text, bool Match);

/// <summary>
/// Muestra un texto con las coincidencias en negrita y color de acento:
/// <c>&lt;TextBlock b:Highlight.Parts="{Binding NameParts}"/&gt;</c>.
/// </summary>
public static class Highlight
{
    public static readonly DependencyProperty PartsProperty = DependencyProperty.RegisterAttached(
        "Parts", typeof(IReadOnlyList<TextPart>), typeof(Highlight), new PropertyMetadata(null, OnPartsChanged));

    public static IReadOnlyList<TextPart>? GetParts(DependencyObject element) => (IReadOnlyList<TextPart>?)element.GetValue(PartsProperty);

    public static void SetParts(DependencyObject element, IReadOnlyList<TextPart>? value) => element.SetValue(PartsProperty, value);

    private static void OnPartsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not TextBlock block) return;
        block.Inlines.Clear();
        if (e.NewValue is not IReadOnlyList<TextPart> parts) return;
        foreach (var part in parts)
        {
            var run = new Run(part.Text);
            if (part.Match)
            {
                run.FontWeight = FontWeights.Bold;
                run.SetResourceReference(TextElement.ForegroundProperty, "AccentTextBrush");
            }
            block.Inlines.Add(run);
        }
    }

    /// <summary>Corta el texto según los tramos que coinciden.</summary>
    public static IReadOnlyList<TextPart> Split(string text, IReadOnlyList<(int Start, int Length)> ranges)
    {
        if (ranges.Count == 0) return new[] { new TextPart(text, false) };
        var parts = new List<TextPart>();
        int position = 0;
        foreach (var (start, length) in ranges)
        {
            if (start > position) parts.Add(new TextPart(text[position..start], false));
            parts.Add(new TextPart(text.Substring(start, length), true));
            position = start + length;
        }
        if (position < text.Length) parts.Add(new TextPart(text[position..], false));
        return parts;
    }
}
