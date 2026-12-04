using System;
using System.Collections.Generic;

namespace MarketBuddy;

internal static class TooltipLayout
{
    public static string? Wrap(string text, int width, Func<string, int> measure)
    {
        var result = new List<string>();
        foreach (var sourceLine in text.Split('\n'))
        {
            var indentation = sourceLine.Length - sourceLine.TrimStart(' ').Length;
            var prefix = new string(' ', indentation);
            var line = prefix;
            foreach (var word in sourceLine.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == prefix.Length ? line + word : line + " " + word;
                if (measure(candidate) <= width)
                {
                    line = candidate;
                    continue;
                }
                if (line.Length == prefix.Length)
                    return null;
                result.Add(line);
                line = prefix + word;
                if (measure(line) > width)
                    return null;
            }
            result.Add(line);
        }
        return string.Join("\n", result);
    }

    public static short? FitY(short currentY, float height, int screenHeight)
    {
        if (height <= 0 || screenHeight <= 0 || height > screenHeight)
            return null;
        var y = Math.Clamp((int)Math.Floor(Math.Min(currentY, screenHeight - height)), 0, short.MaxValue);
        return (short)y;
    }
}
