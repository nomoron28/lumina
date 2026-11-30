using System.Windows;
using Lumina.Ui;

namespace Lumina.Tests;

public class TextDirectionTests
{
    [Theory]
    [InlineData("ملخص عربي", FlowDirection.RightToLeft)]
    [InlineData("שלום world", FlowDirection.RightToLeft)]
    [InlineData("123 — ملخص عربي", FlowDirection.RightToLeft)]
    [InlineData("English ملخص عربي", FlowDirection.LeftToRight)]
    [InlineData("", FlowDirection.LeftToRight)]
    public void DirectionFollowsTheFirstLetter(string text, FlowDirection expected) =>
        Assert.Equal(expected, TextDirection.For(text));
}
