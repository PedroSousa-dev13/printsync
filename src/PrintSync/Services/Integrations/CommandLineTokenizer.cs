using System.Text;
using System.Text.RegularExpressions;

namespace PrintSync.Services.Integrations;

/// <summary>Tokenizes a Windows-style argument template before placing tokens in ProcessStartInfo.ArgumentList.</summary>
public static class CommandLineTokenizer
{
    public static List<string> Tokenize(string? commandLine)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return tokens;

        int i = 0;
        int length = commandLine.Length;
        while (i < length)
        {
            while (i < length && char.IsWhiteSpace(commandLine[i])) i++;
            if (i >= length) break;

            var sb = new StringBuilder();
            bool inQuotes = false;
            bool tokenStarted = false;

            while (i < length)
            {
                char c = commandLine[i];
                if (!inQuotes && char.IsWhiteSpace(c)) break;

                if (c == '\\')
                {
                    int slashes = 0;
                    while (i < length && commandLine[i] == '\\') { slashes++; i++; }
                    if (i < length && commandLine[i] == '"')
                    {
                        sb.Append('\\', slashes / 2);
                        if (slashes % 2 == 1)
                        {
                            sb.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = !inQuotes;
                            tokenStarted = true;
                            i++;
                        }
                    }
                    else
                    {
                        sb.Append('\\', slashes);
                    }
                    tokenStarted = true;
                    continue;
                }

                if (c == '"')
                {
                    tokenStarted = true;
                    if (inQuotes && i + 1 < length && commandLine[i + 1] == '"')
                    {
                        // MSVC argv convention: "" inside a quoted token emits a literal quote.
                        sb.Append('"');
                        i += 2;
                        continue;
                    }
                    inQuotes = !inQuotes;
                    i++;
                    continue;
                }

                sb.Append(c);
                tokenStarted = true;
                i++;
            }

            if (tokenStarted) tokens.Add(sb.ToString());
            while (i < length && char.IsWhiteSpace(commandLine[i])) i++;
        }

        return tokens;
    }

    /// <summary>Replaces {0} inside each token with the file path; appends the path if no {0} was present.</summary>
    public static List<string> BuildArguments(string? template, string filePath)
    {
        List<string> tokens = Tokenize(template);
        bool hasPlaceholder = false;
        for (int i = 0; i < tokens.Count; i++)
        {
            if (tokens[i].Contains("{0}", StringComparison.Ordinal))
            {
                tokens[i] = tokens[i].Replace("{0}", filePath, StringComparison.Ordinal);
                hasPlaceholder = true;
            }
        }
        if (!hasPlaceholder) tokens.Add(filePath);
        return tokens;
    }

    private static readonly Regex UrlRegex = new(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1));

    /// <summary>Extracts the first valid http(s) URL from stdout, stripping trailing punctuation.</summary>
    public static string? ExtractFirstHttpUrl(string? stdOut)
    {
        if (string.IsNullOrEmpty(stdOut)) return null;
        foreach (Match match in UrlRegex.Matches(stdOut))
        {
            string candidate = TrimTrailingUrlPunctuation(match.Value);
            if (Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps)
                && !string.IsNullOrWhiteSpace(uri.Host))
                return uri.AbsoluteUri;
        }
        return null;
    }

    private static string TrimTrailingUrlPunctuation(string value)
    {
        string result = value.TrimEnd('.', ',', ';', ':', '!');
        while (result.Length > 0)
        {
            char last = result[^1];
            if (last == ')' && CountChar(result, '(') < CountChar(result, ')')) result = result[..^1];
            else if (last == ']' && CountChar(result, '[') < CountChar(result, ']')) result = result[..^1];
            else if (last == '}' && CountChar(result, '{') < CountChar(result, '}')) result = result[..^1];
            else break;
        }
        return result;
    }

    private static int CountChar(string value, char target)
    {
        int count = 0;
        foreach (char c in value) if (c == target) count++;
        return count;
    }
}
