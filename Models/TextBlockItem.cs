using System.Drawing;

namespace GameScreenTranslator.Models;

public sealed class TextBlockItem
{
    public Rectangle Bounds { get; set; }
    public string SourceText { get; set; } = string.Empty;
    public string TranslatedText { get; set; } = string.Empty;
    public float EstimatedFontHeight { get; set; } = 16f;
    public Color? SampledBackground { get; set; }
    public Color? SampledForeground { get; set; }
    public bool IsComplexBackground { get; set; }
}
