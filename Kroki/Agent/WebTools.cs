using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kroki.Agent;

public static class WebTools
{
    private const int MaxHtmlBytes = 2 * 1024 * 1024;
    private const int MaxRedirects = 5;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(250);
    private const string BrowserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
    private const string ApiAgent = "KROKI/1.0 (Windows desktop app; +https://github.com/lordofsunshine)";
    private static readonly HttpClient DirectHttp = CreateClient();

    static WebTools()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseProxy = true,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            ConnectTimeout = TimeSpan.FromSeconds(12),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = ConnectPublicHostAsync
        };
        return new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
    }

    public static async Task<List<string>> SearchAsync(string query, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(query))
            return new List<string>();
        if (query.Length > 1024)
            throw new InvalidDataException("search query is too long");

        var failures = new System.Collections.Concurrent.ConcurrentBag<Exception>();
        var engines = new Func<CancellationToken, Task<List<string>>>[]
        {
            token => TrySearchAsync("https://html.duckduckgo.com/html/?q=" + Uri.EscapeDataString(query) + "&kl=wt-wt", token),
            token => TrySearchAsync("https://lite.duckduckgo.com/lite/?q=" + Uri.EscapeDataString(query) + "&kl=wt-wt", token),
            token => TryBingAsync(query, token),
            token => TryWikipediaAsync(query, token)
        };

        using var searchTimeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        searchTimeout.CancelAfter(TimeSpan.FromSeconds(18));
        var pending = engines.Select(engine => RunSearchSourceAsync(engine, searchTimeout.Token, failures)).ToList();
        try
        {
            var resultsByPriority = await Task.WhenAll(pending).WaitAsync(searchTimeout.Token);
            var ranked = resultsByPriority
                .SelectMany((results, sourceIndex) => results.Select((value, resultIndex) =>
                    (Value: value, Source: sourceIndex, Index: resultIndex)))
                .Where(item => !string.IsNullOrWhiteSpace(item.Value))
                .Select(item =>
                {
                    string[] parts = item.Value.Split('\n', 3);
                    string title = parts.Length > 0 ? parts[0] : "";
                    string snippet = parts.Length > 2 ? parts[2] : "";
                    int score = ScoreSearchResult(query, title, snippet);
                    return (item.Value, item.Source, item.Index, Score: score);
                })
                .GroupBy(item =>
                {
                    string[] parts = item.Value.Split('\n', 3);
                    return parts.Length > 1 ? parts[1] : item.Value;
                }, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Score).ThenBy(item => item.Source).First())
                .OrderByDescending(item => item.Score)
                .ThenBy(item => item.Source)
                .ThenBy(item => item.Index)
                .Take(6)
                .Select(item => item.Value)
                .ToList();
            if (ranked.Count == 0 && failures.Count >= engines.Length)
                throw new HttpRequestException("Web search endpoints failed.", new AggregateException(failures));
            return ranked;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new List<string>();
        }
    }

    private static int ScoreSearchResult(string query, string title, string snippet)
    {
        var tokens = QueryTokens(query);
        int score = title.Contains(query, StringComparison.OrdinalIgnoreCase) ? 8 : 0;
        if (snippet.Contains(query, StringComparison.OrdinalIgnoreCase))
            score += 3;
        foreach (string token in tokens)
        {
            if (title.Contains(token, StringComparison.OrdinalIgnoreCase))
                score += 3;
            if (snippet.Contains(token, StringComparison.OrdinalIgnoreCase))
                score++;
        }
        return score;
    }

    private static async Task<List<string>> RunSearchSourceAsync(
        Func<CancellationToken, Task<List<string>>> engine,
        CancellationToken ct,
        System.Collections.Concurrent.ConcurrentBag<Exception> failures)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(12));
            return await engine(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            return new List<string>();
        }
        catch (Exception ex)
        {
            failures.Add(ex);
            return new List<string>();
        }
    }

    private static async Task<List<string>> TryBingAsync(string query, CancellationToken ct)
    {
        bool russian = IsRussian(query);
        string url = "https://www.bing.com/search?q=" + Uri.EscapeDataString(query) +
                     "&count=10&setlang=" + (russian ? "ru" : "en") + "&cc=" + (russian ? "ru" : "us");
        var (html, _, _) = await GetTextAsync(NormalizeUrl(url), MaxHtmlBytes, ct);
        var results = new List<string>();
        var tokens = QueryTokens(query);
        var items = Regex.Matches(html, "<li class=\"b_algo\"(?<body>.*?)</li>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);

        foreach (Match item in items)
        {
            var body = item.Groups["body"].Value;
            var anchor = Regex.Match(body,
                "<h2[^>]*>\\s*<a[^>]*href=\"(?<href>[^\"]+)\"[^>]*>(?<title>.*?)</a>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);
            if (!anchor.Success)
                continue;

            string title = Strip(anchor.Groups["title"].Value);
            string link = CleanBingUrl(WebUtility.HtmlDecode(anchor.Groups["href"].Value));
            var snippetMatch = Regex.Match(body, "<p[^>]*>(?<text>.*?)</p>",
                RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);
            string snippet = snippetMatch.Success ? Strip(snippetMatch.Groups["text"].Value) : "";
            if (title.Length == 0 || !Uri.TryCreate(link, UriKind.Absolute, out var linkUri) ||
                (linkUri.Scheme != Uri.UriSchemeHttp && linkUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(linkUri.UserInfo))
                continue;
            if (tokens.Count > 0 && !tokens.Any(token =>
                    title.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                    snippet.Contains(token, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (snippet.Length > 300)
                snippet = snippet[..300];
            results.Add(title + "\n" + linkUri.AbsoluteUri + (snippet.Length > 0 ? "\n" + snippet : ""));
            if (results.Count >= 6)
                break;
        }

        return results;
    }

    private static async Task<List<string>> TryWikipediaAsync(string query, CancellationToken ct)
    {
        string language = IsRussian(query) ? "ru" : "en";
        string url = "https://" + language + ".wikipedia.org/w/api.php?action=query&list=search&format=json&utf8=1&srlimit=6&srsearch=" +
                     Uri.EscapeDataString(query);
        var (json, _, _) = await GetTextAsync(NormalizeUrl(url), MaxHtmlBytes, ct, ApiAgent);
        var results = new List<string>();
        try
        {
            using var document = JsonDocument.Parse(json);
            if (!document.RootElement.TryGetProperty("query", out var resultSet) ||
                !resultSet.TryGetProperty("search", out var entries))
                return results;
            foreach (var entry in entries.EnumerateArray())
            {
                string title = entry.TryGetProperty("title", out var titleValue) ? titleValue.GetString() ?? "" : "";
                string snippet = entry.TryGetProperty("snippet", out var snippetValue) ? Strip(snippetValue.GetString() ?? "") : "";
                if (title.Length == 0)
                    continue;
                if (snippet.Length > 300)
                    snippet = snippet[..300];
                string link = "https://" + language + ".wikipedia.org/wiki/" + Uri.EscapeDataString(title.Replace(' ', '_'));
                results.Add(title + "\n" + link + (snippet.Length > 0 ? "\n" + snippet : ""));
            }
        }
        catch (JsonException)
        {
            return results;
        }

        return results;
    }

    private static bool IsRussian(string query) => query.Any(ch => ch is >= '\u0400' and <= '\u04FF');

    private static List<string> QueryTokens(string query)
    {
        return query.Split(new[] { ' ', '\t', '\r', '\n', ',', '.', ';', ':', '"', '\'', '(', ')', '/', '\\', '-', '+', '&', '|', '!' },
                StringSplitOptions.RemoveEmptyEntries)
            .Select(token => token.Trim())
            .Where(token => token.Length >= 3)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .ToList();
    }

    private static string CleanBingUrl(string url)
    {
        int marker = url.IndexOf("u=a1", StringComparison.Ordinal);
        if (marker >= 0)
        {
            var encoded = url[(marker + 4)..];
            int end = encoded.IndexOf('&');
            if (end >= 0)
                encoded = encoded[..end];
            try
            {
                var padded = encoded.Replace('-', '+').Replace('_', '/');
                padded += new string('=', (4 - padded.Length % 4) % 4);
                var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(padded));
                if (decoded.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    decoded.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return decoded;
            }
            catch (FormatException)
            {
            }
        }
        return url;
    }

    public static async Task<(string Title, string Text, int? NextOffset)> FetchAsync(
        string url, CancellationToken ct, int offset = 0, int limit = 12000)
    {
        if (url.Length > 8192)
            throw new InvalidDataException("URL is too long");
        offset = Math.Max(0, offset);
        limit = Math.Clamp(limit, 1000, 12000);
        var uri = NormalizeUrl(url);
        var (source, finalUri, mediaType) = await GetTextAsync(uri, MaxHtmlBytes, ct);
        bool htmlContent = mediaType.Equals("text/html", StringComparison.OrdinalIgnoreCase) ||
            mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
        string title = finalUri.Host;
        string content = source;
        if (htmlContent)
        {
            var titleMatch = Regex.Match(source, "<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);
            if (titleMatch.Success)
                title = Strip(titleMatch.Groups[1].Value);
            content = RemoveNonContentBlocks(source);
            content = StripTags(content);
            content = WebUtility.HtmlDecode(content);
            content = Regex.Replace(content, "[ \t]+", " ", RegexOptions.None, RegexTimeout);
            content = Regex.Replace(content, @"\n\s*\n+", "\n\n", RegexOptions.None, RegexTimeout).Trim();
        }
        if (offset > content.Length)
            throw new ArgumentOutOfRangeException(nameof(offset), "web_fetch offset is beyond the available content");
        int count = Math.Min(limit, content.Length - offset);
        string page = content.Substring(offset, count);
        int? nextOffset = offset + count < content.Length ? offset + count : null;
        return (title, page, nextOffset);
    }

    private static async Task<List<string>> TrySearchAsync(string url, CancellationToken ct)
    {
        var (html, _, _) = await GetTextAsync(NormalizeUrl(url), MaxHtmlBytes, ct);
        var results = new List<string>();
        var snippets = ExtractSnippets(html);
        var anchors = Regex.Matches(html,
            "<a\\b(?<attrs>[^>]*)>(?<content>.*?)</a\\s*>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);

        foreach (Match anchor in anchors)
        {
            if (results.Count >= 6)
                break;
            var attributes = anchor.Groups["attrs"].Value;
            var classes = ReadHtmlAttribute(attributes, "class");
            if (!HasClass(classes, "result__a"))
                continue;

            var rawLink = ReadHtmlAttribute(attributes, "href");
            var link = CleanUrl(WebUtility.HtmlDecode(rawLink));
            var title = Strip(anchor.Groups["content"].Value);
            if (string.IsNullOrWhiteSpace(title) || !Uri.TryCreate(link, UriKind.Absolute, out var linkUri) ||
                (linkUri.Scheme != Uri.UriSchemeHttp && linkUri.Scheme != Uri.UriSchemeHttps) ||
                !string.IsNullOrEmpty(linkUri.UserInfo))
                continue;

            string snippet = results.Count < snippets.Count ? snippets[results.Count] : "";
            if (snippet.Length > 300)
                snippet = snippet[..300];
            results.Add(title + "\n" + linkUri.AbsoluteUri + (snippet.Length > 0 ? "\n" + snippet : ""));
        }

        return results;
    }

    private static List<string> ExtractSnippets(string html)
    {
        var snippets = new List<string>();
        var matches = Regex.Matches(html,
            "<(?:div|span|a)\\b(?<attrs>[^>]*)>(?<content>.*?)</(?:div|span|a)\\s*>",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, RegexTimeout);
        foreach (Match match in matches)
        {
            if (!HasClass(ReadHtmlAttribute(match.Groups["attrs"].Value, "class"), "result__snippet"))
                continue;
            var value = Strip(match.Groups["content"].Value);
            if (value.Length > 0)
                snippets.Add(value);
            if (snippets.Count >= 6)
                break;
        }
        return snippets;
    }

    private static string ReadHtmlAttribute(string attributes, string name)
    {
        int position = 0;
        while (position < attributes.Length)
        {
            while (position < attributes.Length && (char.IsWhiteSpace(attributes[position]) || attributes[position] == '/'))
                position++;
            int nameStart = position;
            while (position < attributes.Length && !char.IsWhiteSpace(attributes[position]) && attributes[position] is not ('=' or '/' or '>'))
                position++;
            if (position == nameStart)
            {
                position++;
                continue;
            }
            string attributeName = attributes[nameStart..position];
            while (position < attributes.Length && char.IsWhiteSpace(attributes[position]))
                position++;
            string value = "";
            if (position < attributes.Length && attributes[position] == '=')
            {
                position++;
                while (position < attributes.Length && char.IsWhiteSpace(attributes[position]))
                    position++;
                if (position < attributes.Length && attributes[position] is '\'' or '\"')
                {
                    char quote = attributes[position++];
                    int valueStart = position;
                    while (position < attributes.Length && attributes[position] != quote)
                        position++;
                    value = attributes[valueStart..position];
                    if (position < attributes.Length)
                        position++;
                }
                else
                {
                    int valueStart = position;
                    while (position < attributes.Length && !char.IsWhiteSpace(attributes[position]) && attributes[position] != '>')
                        position++;
                    value = attributes[valueStart..position];
                }
            }
            if (attributeName.Equals(name, StringComparison.OrdinalIgnoreCase))
                return value;
        }
        return "";
    }

    private static bool HasClass(string classValue, string expected)
    {
        return classValue.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Any(value => value.Equals(expected, StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<(string Text, Uri FinalUri, string MediaType)> GetTextAsync(Uri start, int maxBytes, CancellationToken ct,
        string? userAgent = null)
    {
        var current = start;
        for (int redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            await ValidatePublicTargetAsync(current.Host, ct);
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.TryAddWithoutValidation("User-Agent", userAgent ?? BrowserAgent);
            request.Headers.TryAddWithoutValidation("Accept-Language", "ru,en;q=0.8");
            request.Headers.TryAddWithoutValidation("Accept", "text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.5");

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            HttpResponseMessage response;
            try
            {
                response = await DirectHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new TimeoutException("web request timed out");
            }

            using (response)
            {
                if (IsRedirect(response.StatusCode))
                {
                    if (redirect == MaxRedirects || response.Headers.Location == null)
                        throw new HttpRequestException("too many or invalid redirects");
                    var next = response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location
                        : new Uri(current, response.Headers.Location);
                    current = NormalizeUrl(next.AbsoluteUri);
                    continue;
                }

                response.EnsureSuccessStatusCode();
                var mediaType = response.Content.Headers.ContentType?.MediaType;
                if (!string.IsNullOrWhiteSpace(mediaType) && !IsTextContentType(mediaType))
                    throw new InvalidDataException("web_fetch accepts text and HTML documents only");
                if (response.Content.Headers.ContentLength is long length && length > maxBytes)
                    throw new InvalidDataException("web response is too large");
                var bytes = await ReadBoundedAsync(await response.Content.ReadAsStreamAsync(timeout.Token), maxBytes, timeout.Token);
                if (LooksLikeBinaryPayload(bytes) || bytes.AsSpan().Contains((byte)0))
                    throw new InvalidDataException("binary web responses are not supported");

                string? charset = response.Content.Headers.ContentType?.CharSet?.Trim(' ', '\"', '\'');
                string decoded = DecodeText(bytes, charset);
                if (decoded.Contains('\0'))
                    throw new InvalidDataException("binary web responses are not supported");
                return (decoded, current, mediaType ?? "text/plain");
            }
        }

        throw new HttpRequestException("redirect limit reached");
    }


    private static string DecodeText(byte[] bytes, string? charset)
    {
        charset = string.IsNullOrWhiteSpace(charset) ? FindMetaCharset(bytes) : charset;
        int offset = 0;
        Encoding encoding;
        if (bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }))
        {
            encoding = new UTF8Encoding(false, true);
            offset = 3;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE, 0x00, 0x00 }))
        {
            encoding = new UTF32Encoding(false, false, true);
            offset = 4;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0x00, 0x00, 0xFE, 0xFF }))
        {
            encoding = new UTF32Encoding(true, false, true);
            offset = 4;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }))
        {
            encoding = new UnicodeEncoding(false, false, true);
            offset = 2;
        }
        else if (bytes.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }))
        {
            encoding = new UnicodeEncoding(true, false, true);
            offset = 2;
        }
        else if (!string.IsNullOrWhiteSpace(charset))
        {
            try
            {
                encoding = Encoding.GetEncoding(charset);
            }
            catch (ArgumentException)
            {
                encoding = Encoding.UTF8;
            }
        }
        else
        {
            try
            {
                return new UTF8Encoding(false, true).GetString(bytes);
            }
            catch (DecoderFallbackException)
            {
                encoding = Encoding.GetEncoding(1251);
            }
        }

        return encoding.GetString(bytes, offset, bytes.Length - offset).TrimStart('\uFEFF');
    }


    private static string? FindMetaCharset(byte[] bytes)
    {
        int count = Math.Min(bytes.Length, 8192);
        if (count == 0)
            return null;

        string header = Encoding.Latin1.GetString(bytes, 0, count);
        int meta = header.IndexOf("<meta", StringComparison.OrdinalIgnoreCase);
        while (meta >= 0)
        {
            int end = header.IndexOf('>', meta);
            if (end < 0)
                break;

            string tag = header[meta..(end + 1)];
            int charset = tag.IndexOf("charset", StringComparison.OrdinalIgnoreCase);
            if (charset >= 0)
            {
                int cursor = charset + 7;
                while (cursor < tag.Length && char.IsWhiteSpace(tag[cursor]))
                    cursor++;
                if (cursor < tag.Length && tag[cursor] == '=')
                {
                    cursor++;
                    while (cursor < tag.Length && char.IsWhiteSpace(tag[cursor]))
                        cursor++;
                    char quote = cursor < tag.Length && (tag[cursor] == '\'' || tag[cursor] == '\"')
                        ? tag[cursor++]
                        : '\0';
                    int valueStart = cursor;
                    while (cursor < tag.Length &&
                           (quote == '\0'
                               ? !char.IsWhiteSpace(tag[cursor]) && tag[cursor] is not (';' or '/' or '>')
                               : tag[cursor] != quote))
                        cursor++;
                    if (cursor > valueStart)
                        return tag[valueStart..cursor].Trim();
                }
            }

            meta = header.IndexOf("<meta", end + 1, StringComparison.OrdinalIgnoreCase);
        }

        return null;
    }

    private static bool LooksLikeBinaryPayload(ReadOnlySpan<byte> bytes)
    {
        return bytes.StartsWith(new byte[] { 0x25, 0x50, 0x44, 0x46, 0x2D }) ||
               bytes.StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) ||
               bytes.StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }) ||
               bytes.StartsWith("GIF8"u8) ||
               bytes.StartsWith("BM"u8) ||
               bytes.StartsWith(new byte[] { 0x49, 0x49, 0x2A, 0x00 }) ||
               bytes.StartsWith(new byte[] { 0x4D, 0x4D, 0x00, 0x2A }) ||
               bytes.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 }) ||
               bytes.StartsWith(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07 }) ||
               bytes.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }) ||
               bytes.StartsWith(new byte[] { 0x4D, 0x5A }) ||
               bytes.StartsWith(new byte[] { 0x7F, 0x45, 0x4C, 0x46 });
    }

    private static async Task<byte[]> ReadBoundedAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        using var output = new MemoryStream(Math.Min(maxBytes, 65536));
        var buffer = new byte[32768];
        int total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct);
            if (read == 0)
                break;
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("web response is too large");
            output.Write(buffer, 0, read);
        }
        return output.ToArray();
    }

    private static async Task ValidatePublicTargetAsync(string host, CancellationToken ct)
    {
        IPAddress[] addresses = IPAddress.TryParse(host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublicAddress(address)))
            throw new HttpRequestException("access to local or non-public network addresses is blocked");
    }

    private static async ValueTask<Stream> ConnectPublicHostAsync(SocketsHttpConnectionContext context, CancellationToken ct)
    {
        string host = context.DnsEndPoint.Host;
        string? targetHost = context.InitialRequestMessage.RequestUri?.Host;
        bool proxyConnection = !string.IsNullOrWhiteSpace(targetHost) &&
            !host.Equals(targetHost, StringComparison.OrdinalIgnoreCase);
        IPAddress[] addresses = IPAddress.TryParse(host, out var literal)
            ? new[] { literal }
            : await Dns.GetHostAddressesAsync(host, ct);
        if (addresses.Length == 0 || !proxyConnection && addresses.Any(address => !IsPublicAddress(address)))
            throw new HttpRequestException("access to local or non-public network addresses is blocked");

        var ordered = addresses.Distinct()
            .OrderByDescending(address => address.AddressFamily == AddressFamily.InterNetworkV6)
            .Take(8)
            .ToArray();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        var attempts = ordered.Select((address, index) => ConnectAddressAsync(
            address, context.DnsEndPoint.Port, TimeSpan.FromMilliseconds(index * 250), timeout.Token)).ToList();
        while (attempts.Count > 0)
        {
            Task<Socket?> completed = await Task.WhenAny(attempts);
            attempts.Remove(completed);
            Socket? socket;
            try
            {
                socket = await completed;
            }
            catch (OperationCanceledException)
            {
                ReleaseRemaining(attempts);
                throw;
            }
            if (socket != null)
            {
                timeout.Cancel();
                ReleaseRemaining(attempts);
                return new NetworkStream(socket, true);
            }
        }
        if (timeout.IsCancellationRequested && !ct.IsCancellationRequested)
            throw new TimeoutException("web connection timed out");
        throw new HttpRequestException("could not connect to the host");
    }

    private static void ReleaseRemaining(IEnumerable<Task<Socket?>> attempts)
    {
        foreach (var attempt in attempts)
        {
            _ = attempt.ContinueWith(task =>
            {
                if (task.Status == TaskStatus.RanToCompletion)
                    task.Result?.Dispose();
                else
                    _ = task.Exception;
            }, CancellationToken.None,
                TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }
    }

    private static async Task<Socket?> ConnectAddressAsync(
        IPAddress address, int port, TimeSpan delay, CancellationToken ct)
    {
        if (delay > TimeSpan.Zero)
            await Task.Delay(delay, ct);
        var socket = new Socket(address.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            await socket.ConnectAsync(new IPEndPoint(address, port), ct);
            return socket;
        }
        catch (SocketException)
        {
            socket.Dispose();
            return null;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private static bool IsPublicAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6Any) ||
            address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast || address.IsIPv6Teredo)
            return false;

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if ((bytes[0] & 0xFE) == 0xFC)
                return false;
            if (bytes[0] < 0x20 || bytes[0] > 0x3F)
                return false;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] < 0x02)
                return false;
            if (bytes[0] == 0x20 && bytes[1] == 0x01 && bytes[2] == 0x0D && bytes[3] == 0xB8)
                return false;
            if (bytes[0] == 0x20 && bytes[1] == 0x02)
                return false;
            if (bytes[0] == 0x3F && (bytes[1] & 0xF0) == 0xF0)
                return false;
            return true;
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;
        byte a = bytes[0], b = bytes[1];
        return a != 0 && a != 10 && a != 127 && a < 224 &&
               !(a == 100 && b >= 64 && b <= 127) &&
               !(a == 169 && b == 254) &&
               !(a == 172 && b >= 16 && b <= 31) &&
               !(a == 192 && b == 168) &&
               !(a == 192 && b == 0) &&
               !(a == 192 && b == 2) &&
               !(a == 192 && b == 88 && bytes[2] == 99) &&
               !(a == 198 && (b == 18 || b == 19)) &&
               !(a == 198 && b == 51 && bytes[2] == 100) &&
               !(a == 203 && b == 0 && bytes[2] == 113) &&
               a < 240;
    }

    private static bool IsRedirect(HttpStatusCode code) => code is
        HttpStatusCode.MovedPermanently or HttpStatusCode.Redirect or HttpStatusCode.SeeOther or
        HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect;

    private static Uri NormalizeUrl(string url)
    {
        var value = url.Trim();
        if (!value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            value = "https://" + value;
        return NormalizeUrl(new Uri(value, UriKind.Absolute));
    }


    private static Uri NormalizeUrl(Uri uri)
    {
        if (!uri.IsAbsoluteUri || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            throw new InvalidDataException("only HTTP and HTTPS URLs are supported");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            throw new InvalidDataException("URL credentials are not supported");
        return uri;
    }

    private static string CleanUrl(string url)
    {
        if (url.StartsWith("//"))
            url = "https:" + url;
        int idx = url.IndexOf("uddg=", StringComparison.Ordinal);
        if (idx >= 0)
        {
            var tail = url[(idx + 5)..];
            int amp = tail.IndexOf('&');
            if (amp >= 0)
                tail = tail[..amp];
            url = Uri.UnescapeDataString(tail);
        }
        return url;
    }

    private static string RemoveNonContentBlocks(string html)
    {
        var result = new StringBuilder(html.Length);
        int position = 0;
        while (position < html.Length)
        {
            int open = html.IndexOf('<', position);
            if (open < 0)
            {
                result.Append(html, position, html.Length - position);
                break;
            }

            result.Append(html, position, open - position);
            if (!TryReadSuppressedTag(html, open, out int end))
            {
                result.Append('<');
                position = open + 1;
                continue;
            }

            position = end;
            result.Append(' ');
        }

        return result.ToString();
    }

    private static bool TryReadSuppressedTag(string html, int start, out int end)
    {
        end = start;
        int nameStart = start + 1;
        if (nameStart >= html.Length || html[nameStart] == '/' || html[nameStart] == '!' || html[nameStart] == '?')
            return false;

        int nameEnd = nameStart;
        while (nameEnd < html.Length && char.IsLetter(html[nameEnd]))
            nameEnd++;
        if (nameEnd == nameStart)
            return false;

        string name = html[nameStart..nameEnd];
        if (!(name.Equals("script", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("style", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("nav", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("header", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("footer", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("noscript", StringComparison.OrdinalIgnoreCase) ||
              name.Equals("svg", StringComparison.OrdinalIgnoreCase)))
            return false;

        int openingEnd = html.IndexOf('>', nameEnd);
        if (openingEnd < 0)
        {
            end = html.Length;
            return true;
        }

        string closing = "</" + name;
        int closingStart = html.IndexOf(closing, openingEnd + 1, StringComparison.OrdinalIgnoreCase);
        if (closingStart < 0)
        {
            end = html.Length;
            return true;
        }

        int closingEnd = html.IndexOf('>', closingStart + closing.Length);
        end = closingEnd < 0 ? html.Length : closingEnd + 1;
        return true;
    }

    private static string StripTags(string html)
    {
        var result = new StringBuilder(html.Length);
        bool insideTag = false;
        for (int i = 0; i < html.Length; i++)
        {
            char value = html[i];
            if (value == '<')
            {
                insideTag = true;
                result.Append(' ');
                continue;
            }
            if (value == '>' && insideTag)
            {
                insideTag = false;
                result.Append(' ');
                continue;
            }
            if (!insideTag)
                result.Append(value);
        }
        return result.ToString();
    }

    private static bool IsTextContentType(string mediaType)
    {
        return mediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase) ||
               mediaType.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase) ||
               mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) ||
               mediaType.Equals("application/xml", StringComparison.OrdinalIgnoreCase) ||
               mediaType.EndsWith("+xml", StringComparison.OrdinalIgnoreCase) ||
               mediaType.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static string Strip(string html)
    {
        var text = StripTags(html);
        return Regex.Replace(WebUtility.HtmlDecode(text), "\\s+", " ", RegexOptions.None, RegexTimeout).Trim();
    }
}
