namespace Veuz.Server.Sessions;

/// <summary>
/// Safe Markdown escaping helpers shared across prompt-context builders so untrusted repo text
/// cannot break out of inline code spans or fenced code blocks.
/// </summary>
internal static class MarkdownPromptFormatting
{
    public static string ComputeFence(string content)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var ch in content)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > longestRun)
                {
                    longestRun = currentRun;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        return new string('`', Math.Max(3, longestRun + 1));
    }

    public static string FormatInlineCodeSpan(string value)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var ch in value)
        {
            if (ch == '`')
            {
                currentRun++;
                if (currentRun > longestRun)
                {
                    longestRun = currentRun;
                }
            }
            else
            {
                currentRun = 0;
            }
        }

        var delimiter = new string('`', longestRun + 1);
        var needsPadding = value.StartsWith('`') || value.EndsWith('`');
        return needsPadding ? $"{delimiter} {value} {delimiter}" : $"{delimiter}{value}{delimiter}";
    }
}
