using System.Text;

namespace StageCase;

/// <summary>
/// 把 playwright-cli recording-stop 輸出的 Playwright code，
/// 逐行轉換成 playwright-cli 指令。無法轉換的行以註解保留，不遺失。
/// 第一個 page.goto 轉成 open（開啟瀏覽器並前往），之後的 goto 轉成 goto。
/// </summary>
public static class PlaywrightCodeConverter
{
    public sealed record Result(string Script, int ConvertedCount, int UnconvertedCount, int MaskedCount);

    private static readonly string[] LocatorActions =
        { "dblclick", "click", "hover", "check", "uncheck", "fill", "press", "selectOption", "pressSequentially", "setChecked", "type" };

    public static Result Convert(string playwrightCode) => Convert(playwrightCode, null, null);

    /// <summary>錄到的 fill 值若等於所選帳號組的 username/password，轉成 {{USERNAME}}/{{PASSWORD}}。</summary>
    public static Result Convert(string playwrightCode, string? username, string? password)
    {
        _knownUsername = string.IsNullOrEmpty(username) ? null : username;
        _knownPassword = string.IsNullOrEmpty(password) ? null : password;
        try { return ConvertCore(playwrightCode); }
        finally { _knownUsername = null; _knownPassword = null; }
    }

    private static string? _knownUsername;
    private static string? _knownPassword;

    private static Result ConvertCore(string playwrightCode)
    {
        var lines = new List<string>();
        var converted = 0;
        var unconverted = 0;
        var masked = 0;
        var seenGoto = false;

        foreach (var raw in playwrightCode.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith("//"))
            {
                lines.Add("#" + line[2..]);
                continue;
            }

            var cmd = ConvertLine(line, ref seenGoto, ref masked);
            if (cmd is not null)
            {
                lines.Add(cmd);
                converted++;
            }
            else
            {
                lines.Add($"# [未轉換] {MaskSensitiveLine(line, ref masked)}");
                unconverted++;
            }
        }

        return new Result(string.Join("\n", lines), converted, unconverted, masked);
    }

    private static string? ConvertLine(string line, ref bool seenGoto, ref int masked)
    {
        var s = line;
        if (s.StartsWith("await ")) s = s["await ".Length..].TrimStart();
        if (s.EndsWith(";")) s = s[..^1].TrimEnd();

        // page.goto('url')
        if (s.StartsWith("page.goto(") && s.EndsWith(")"))
        {
            var url = FirstStringLiteral(s["page.goto(".Length..^1]);
            if (url is null) return null;
            var verb = seenGoto ? "goto" : "open";
            seenGoto = true;
            return $"playwright-cli {verb} {Quote(url)}";
        }

        // page.keyboard.press('Enter') / page.keyboard.type('text')
        if (s.StartsWith("page.keyboard.press(") && s.EndsWith(")"))
        {
            var key = FirstStringLiteral(s["page.keyboard.press(".Length..^1]);
            return key is null ? null : $"playwright-cli press {QuoteIfNeeded(key)}";
        }
        if (s.StartsWith("page.keyboard.type(") && s.EndsWith(")"))
        {
            var text = FirstStringLiteral(s["page.keyboard.type(".Length..^1]);
            return text is null ? null : $"playwright-cli type {Quote(text)}";
        }

        // locator 動作：page.<locator>.<action>(args)
        foreach (var action in LocatorActions)
        {
            var marker = "." + action + "(";
            var idx = LastIndexOutsideStrings(s, marker);
            if (idx < 0 || !s.EndsWith(")")) continue;

            var locatorPart = s[..idx].Trim();
            var args = s[(idx + marker.Length)..^1];
            var strings = StringLiterals(args);

            // 舊式 page.click('selector') / page.fill('selector', 'text') / page.press('selector', 'Enter')
            if (locatorPart == "page")
            {
                if (strings.Count == 0) return null;
                return action switch
                {
                    "click" or "dblclick" or "hover" or "check" or "uncheck" =>
                        $"playwright-cli {action} {Quote(strings[0])}",
                    "fill" or "type" or "pressSequentially" when strings.Count >= 2 =>
                        $"playwright-cli fill {Quote(strings[0])} {Quote(MaskIfSensitive(strings[0], strings[1], ref masked))}",
                    "press" when strings.Count >= 2 =>
                        $"playwright-cli press {QuoteIfNeeded(strings[1])}",
                    "selectOption" when strings.Count >= 2 =>
                        $"playwright-cli select {Quote(strings[0])} {Quote(strings[1])}",
                    _ => null
                };
            }

            if (!locatorPart.StartsWith("page.")) return null;
            var locator = locatorPart["page.".Length..];
            if (locator.Length == 0) return null;

            return action switch
            {
                "click" or "dblclick" or "hover" or "check" or "uncheck" =>
                    $"playwright-cli {action} {Quote(locator)}",
                "fill" or "type" or "pressSequentially" when strings.Count >= 1 =>
                    $"playwright-cli fill {Quote(locator)} {Quote(MaskIfSensitive(locator, strings[0], ref masked))}",
                "press" when strings.Count >= 1 =>
                    $"playwright-cli press {QuoteIfNeeded(strings[0])}",
                // selectOption('v') / selectOption({ value: 'v' }) / selectOption(['a','b']) 取第一個值
                "selectOption" when strings.Count >= 1 =>
                    $"playwright-cli select {Quote(locator)} {Quote(strings[0])}",
                "setChecked" =>
                    $"playwright-cli {(args.Trim().StartsWith("false") ? "uncheck" : "check")} {Quote(locator)}",
                _ => null
            };
        }

        return null;
    }


    /// <summary>敏感欄位（密碼/token 等）的錄製值不進腳本，改放變數佔位符。</summary>
    private static string MaskIfSensitive(string locator, string value, ref int masked)
    {
        if (_knownPassword is not null && value == _knownPassword) { masked++; return "{{PASSWORD}}"; }
        if (_knownUsername is not null && value == _knownUsername) { masked++; return "{{USERNAME}}"; }
        var placeholder = SensitivePlaceholder(locator);
        if (placeholder is null) return value;
        masked++;
        return placeholder;
    }

    private static string? SensitivePlaceholder(string locator)
    {
        var lower = locator.ToLowerInvariant();
        if (lower.Contains("password") || lower.Contains("passwd") || lower.Contains("pwd")
            || locator.Contains("密碼"))
            return "{{PASSWORD}}";
        if (lower.Contains("token") || lower.Contains("secret") || lower.Contains("api-key")
            || lower.Contains("apikey") || lower.Contains("otp"))
            return "{{SECRET}}";
        return null;
    }

    /// <summary>遮罩原始 Playwright code 中敏感欄位的輸入值，供畫面顯示用。</summary>
    public static string MaskSensitiveCode(string playwrightCode) => MaskSensitiveCode(playwrightCode, null);

    public static string MaskSensitiveCode(string playwrightCode, string? knownPassword)
    {
        if (!string.IsNullOrEmpty(knownPassword))
            playwrightCode = playwrightCode.Replace(knownPassword, "{{PASSWORD}}");
        var masked = 0;
        var lines = playwrightCode.Replace("\r\n", "\n").Split('\n')
            .Select(line => MaskSensitiveLine(line, ref masked));
        return string.Join("\n", lines);
    }

    private static string MaskSensitiveLine(string line, ref int masked)
    {
        if (SensitivePlaceholder(line) is not { } placeholder) return line;
        foreach (var action in new[] { ".fill(", ".type(", ".pressSequentially(" })
        {
            var idx = LastIndexOutsideStrings(line, action);
            if (idx < 0) continue;
            // 只遮罩動作括號內的最後一個字串字面值（輸入值），locator 本身保留
            var argsStart = idx + action.Length;
            var tail = line[argsStart..];
            var lastQuote = -1;
            char? quote = null;
            var valueStart = -1;
            for (var i = 0; i < tail.Length; i++)
            {
                var c = tail[i];
                if (quote is not null)
                {
                    if (c == '\\') i++;
                    else if (c == quote) { quote = null; lastQuote = i; }
                    continue;
                }
                if (c is '\'' or '"' or '`') { quote = c; valueStart = i; }
            }
            if (valueStart < 0 || lastQuote <= valueStart) return line;
            masked++;
            return line[..(argsStart + valueStart + 1)] + placeholder + line[(argsStart + lastQuote)..];
        }
        return line;
    }

    /// <summary>找 marker 最後出現位置，忽略字串字面值內的內容。</summary>
    private static int LastIndexOutsideStrings(string s, string marker)
    {
        var last = -1;
        char? quote = null;
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (quote is not null)
            {
                if (c == '\\') i++;
                else if (c == quote) quote = null;
                continue;
            }
            if (c is '\'' or '"' or '`') { quote = c; continue; }
            if (i + marker.Length <= s.Length && s.AsSpan(i, marker.Length).SequenceEqual(marker))
                last = i;
        }
        return last;
    }

    private static string? FirstStringLiteral(string s)
    {
        var all = StringLiterals(s);
        return all.Count > 0 ? all[0] : null;
    }

    /// <summary>取出所有字串字面值（'...'、"..."、`...`），處理跳脫。</summary>
    internal static List<string> StringLiterals(string s)
    {
        var result = new List<string>();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c is not ('\'' or '"' or '`')) continue;
            var sb = new StringBuilder();
            i++;
            for (; i < s.Length; i++)
            {
                if (s[i] == '\\' && i + 1 < s.Length)
                {
                    var next = s[++i];
                    sb.Append(next switch
                    {
                        'n' => '\n',
                        't' => '\t',
                        'r' => '\r',
                        _ => next
                    });
                }
                else if (s[i] == c) break;
                else sb.Append(s[i]);
            }
            result.Add(sb.ToString());
        }
        return result;
    }

    /// <summary>以雙引號包住並跳脫，讓指令可直接貼到 shell / 腳本中執行。</summary>
    internal static string Quote(string value)
    {
        var escaped = value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("$", "\\$")
            .Replace("`", "\\`");
        return $"\"{escaped}\"";
    }

    private static string QuoteIfNeeded(string value) =>
        value.Length > 0 && value.All(ch => char.IsLetterOrDigit(ch) || ch is '+' or '-' or '_')
            ? value
            : Quote(value);
}
