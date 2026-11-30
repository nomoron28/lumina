using System.Text;
using System.Windows;

namespace Lumina.Ui;

/// <summary>Chooses the direction of a string from its first letter, including mixed-script text.</summary>
public static class TextDirection
{
    public static FlowDirection For(string? text)
    {
        if (string.IsNullOrEmpty(text)) return FlowDirection.LeftToRight;
        foreach (var rune in text.EnumerateRunes())
        {
            if (!Rune.IsLetter(rune)) continue;
            return IsRightToLeft(rune.Value) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
        }
        return FlowDirection.LeftToRight;
    }

    static bool IsRightToLeft(int c) =>
        c is >= 0x0590 and <= 0x08FF or >= 0xFB1D and <= 0xFDFF or >= 0xFE70 and <= 0xFEFF or >= 0x10800 and <= 0x10FFF;
}
