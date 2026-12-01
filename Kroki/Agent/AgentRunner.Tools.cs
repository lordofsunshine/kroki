using System.IO;
using System.Text.Json;
using System.Security.Cryptography;
using System.IO.Enumeration;
using System.Text;
using Kroki.Storage;
using Kroki.Ai;
using Kroki.Core;

namespace Kroki.Agent;

public sealed partial class AgentRunner
{
    private bool _groupStarted;

    private async Task<string> HandleToolAsync(AiToolCall call, CancellationToken ct)
    {
        try
        {
            using var doc = ParseArgs(call.Arguments);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
                return "error: tool arguments must be a JSON object";
            var args = doc.RootElement;
            return call.Name switch
            {
                "fs_list" => await ListAsync(args, ct),
                "fs_search" => await SearchFilesAsync(args, ct),
                "fs_read" => await ReadAsync(args, ct),
                "fs_write" => await WriteAsync(args, ct),
                "fs_patch" => await PatchAsync(args, ct),
                "fs_delete" => await DeleteAsync(args, ct),
                "fs_move" => await MoveAsync(args, ct),
                "shell_run" => await ShellAsync(args, ct),
                "web_search" => await SearchAsync(args, ct),
                "web_fetch" => await FetchAsync(args, ct),
                "ask_user" => await AskAsync(args, ct),
                _ => "error: unknown tool " + call.Name
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (SandboxException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Agent tool rejected: {0}", ex.Message);
            return "error: " + ex.Message;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceError("Agent tool {0} failed: {1}", call.Name, ex);
            return "error: " + ex.Message;
        }
    }

    private void EnsureGroup()
    {
        if (_snapshots == null)
            return;
        if (!_groupStarted)
        {
            _snapshots.BeginGroup();
            _groupStarted = true;
        }
    }

    private async Task<bool> RequireAsync(PermissionRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (Permission == null)
            return false;
        return await Permission(request, ct);
    }

    private string Preview(string text, int limit = 1200)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return text.Length <= limit ? text : text[..limit] + "…";
    }

    private void MarkCancelled(ActionEvent action)
    {
        Next(action, ActionStatus.Cancelled, L.T("отменено", "cancelled"));
    }

    private async Task<string> ListAsync(JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var rel = Arg(args, "path");
        if (string.IsNullOrWhiteSpace(rel))
            rel = ".";
        var ev = Start(ActionKind.FsList, rel, "", "");
        try
        {
            var full = Sandbox.ResolveUserPath(_workspace, rel);
            ev.Detail = full;
            if (!Directory.Exists(full))
            {
                Next(ev, ActionStatus.Failed, L.T("не найдено", "not found"));
                return "error: folder not found";
            }

            var listingData = await Task.Run(() =>
            {
                var comparer = Comparer<(string Path, bool IsDirectory)>.Create((left, right) =>
                {
                    int directoryOrder = right.IsDirectory.CompareTo(left.IsDirectory);
                    if (directoryOrder != 0)
                        return directoryOrder;
                    string leftName = Path.GetFileName(left.Path);
                    string rightName = Path.GetFileName(right.Path);
                    int nameOrder = StringComparer.OrdinalIgnoreCase.Compare(leftName, rightName);
                    if (nameOrder != 0)
                        return nameOrder;
                    int exactOrder = StringComparer.Ordinal.Compare(leftName, rightName);
                    return exactOrder != 0 ? exactOrder : StringComparer.OrdinalIgnoreCase.Compare(left.Path, right.Path);
                });
                var selected = new SortedSet<(string Path, bool IsDirectory)>(comparer);
                int total = 0;
                foreach (var entry in Directory.EnumerateFileSystemEntries(full))
                {
                    ct.ThrowIfCancellationRequested();
                    if (Path.GetFileName(entry).Equals(".kroki", StringComparison.OrdinalIgnoreCase))
                        continue;
                    try
                    {
                        bool isDirectory = (File.GetAttributes(entry) & FileAttributes.Directory) != 0;
                        selected.Add((entry, isDirectory));
                        total++;
                        if (selected.Count > 200)
                            selected.Remove(selected.Max);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                    }
                }
                return (Entries: selected.ToList(), Truncated: total > 200);
            }, ct);

            var listing = string.Join("\n", listingData.Entries.Select(entry =>
                Path.GetFileName(entry.Path) + (entry.IsDirectory ? "/" : "")));
            if (listingData.Truncated)
                listing += "\n[listing truncated; use a narrower path]";
            Next(ev, ActionStatus.Done, Count(listingData.Entries.Count), "folder: " + full + "\n" + listing);
            return AgentProtocol.WrapUntrusted("fs_list " + rel, listing);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(ev);
            throw;
        }
        catch (Exception ex)
        {
            Next(ev, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> SearchFilesAsync(JsonElement args, CancellationToken ct)
    {
        string relative = Arg(args, "path");
        if (string.IsNullOrWhiteSpace(relative))
            relative = ".";
        string query = Arg(args, "query");
        string glob = Arg(args, "glob");
        if (query.Length == 0 && glob.Length == 0)
            return "error: query or glob is required";
        if (query.Length > 512 || glob.Length > 256)
            return "error: search pattern is too long";

        int maxResults = Math.Clamp(ArgInt(args, "max_results", 50), 1, 100);
        var action = Start(ActionKind.FsSearch, relative, "", query.Length > 0 ? query : glob);
        try
        {
            string root = Sandbox.ResolveUserPath(_workspace, relative);
            if (!Directory.Exists(root))
            {
                Next(action, ActionStatus.Failed, L.T("папка не найдена", "folder not found"));
                return "error: folder not found";
            }

            var result = await Task.Run(() =>
            {
                var pending = new Stack<string>();
                pending.Push(root);
                var matches = new List<string>();
                int inspected = 0;
                bool truncated = false;
                while (pending.Count > 0 && !truncated)
                {
                    ct.ThrowIfCancellationRequested();
                    string directory = pending.Pop();
                    foreach (string entry in Directory.EnumerateFileSystemEntries(directory))
                    {
                        ct.ThrowIfCancellationRequested();
                        if (Path.GetFileName(entry).Equals(".kroki", StringComparison.OrdinalIgnoreCase))
                            continue;
                        FileAttributes attributes;
                        try
                        {
                            attributes = File.GetAttributes(entry);
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            continue;
                        }
                        if ((attributes & FileAttributes.ReparsePoint) != 0)
                            continue;
                        if ((attributes & FileAttributes.Directory) != 0)
                        {
                            pending.Push(entry);
                            continue;
                        }
                        inspected++;
                        if (inspected > 10000)
                        {
                            truncated = true;
                            break;
                        }
                        string name = Path.GetFileName(entry);
                        if (glob.Length > 0 && !FileSystemName.MatchesSimpleExpression(glob, name, true))
                            continue;
                        if (query.Length > 0)
                        {
                            try
                            {
                                string workspaceRelative = Path.GetRelativePath(_workspace, entry);
                                byte[] bytes = Sandbox.ReadVerifiedBytes(_workspace, workspaceRelative, 2_000_000, out _);
                                string text = TextFileCodec.Decode(bytes).Text;
                                if (text.Contains('\0') || !text.Contains(query, StringComparison.OrdinalIgnoreCase))
                                    continue;
                                int index = text.IndexOf(query, StringComparison.OrdinalIgnoreCase);
                                int lineNumber = 1;
                                for (int i = 0; i < index; i++)
                                    if (text[i] == '\n')
                                        lineNumber++;
                                int lineStart = text.LastIndexOf('\n', Math.Max(0, index - 1));
                                lineStart = lineStart < 0 ? 0 : lineStart + 1;
                                int lineEnd = text.IndexOf('\n', index);
                                if (lineEnd < 0)
                                    lineEnd = text.Length;
                                string preview = text[lineStart..lineEnd].Trim();
                                if (preview.Length > 240)
                                    preview = preview[..240] + "…";
                                matches.Add(workspaceRelative + ":" + lineNumber + ": " + preview);
                            }
                            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or DecoderFallbackException or SandboxException)
                            {
                                continue;
                            }
                        }
                        else
                        {
                            string workspaceRelative = Path.GetRelativePath(_workspace, entry);
                            matches.Add(workspaceRelative);
                        }
                        if (matches.Count >= maxResults)
                        {
                            truncated = true;
                            break;
                        }
                    }
                }
                return (Matches: matches, Inspected: inspected, Truncated: truncated);
            }, ct);

            string output = result.Matches.Count == 0 ? "no matches" : string.Join("\n", result.Matches);
            if (result.Truncated)
                output += "\n[search limit reached; narrow the path or pattern]";
            Next(action, ActionStatus.Done, result.Matches.Count + " / " + result.Inspected,
                "searched: " + root + "\n" + output);
            return AgentProtocol.WrapUntrusted("fs_search " + relative, output);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка поиска", "search failed"), ex.Message);
            return "error: " + ex.Message;
        }
    }

    private async Task<string> ReadAsync(JsonElement args, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var relative = Arg(args, "path");
        var action = Start(ActionKind.FsRead, relative, "", "");
        try
        {
            var path = Sandbox.ResolveUserPath(_workspace, relative);
            action.Detail = path;
            if (!File.Exists(path))
            {
                Next(action, ActionStatus.Failed, L.T("нет файла", "no file"));
                return "error: file not found";
            }

            var bytes = await Task.Run(() => Sandbox.ReadVerifiedBytes(_workspace, relative, 2_000_000, out _), ct);
            var document = TextFileCodec.Decode(bytes);
            if (document.Text.Contains('\0'))
            {
                Next(action, ActionStatus.Failed, L.T("бинарный файл", "binary file"));
                return "error: binary file";
            }

            string normalizedText = TextFileCodec.NormalizeLineEndings(document.Text);
            var lines = normalizedText.Split('\n');
            int totalLines = lines.Length;
            int offset = Math.Max(0, ArgInt(args, "offset", 0));
            int charOffset = Math.Max(0, ArgInt(args, "char_offset", 0));
            int charLimit = Math.Clamp(ArgInt(args, "char_limit", 100000), 1000, 100000);
            bool charMode = args.TryGetProperty("char_offset", out var charOffsetElement) &&
                charOffsetElement.ValueKind == JsonValueKind.Number;
            string content;
            bool moreLines;
            bool moreCharacters;
            int returnedLines;
            if (charMode)
            {
                content = charOffset >= normalizedText.Length
                    ? ""
                    : normalizedText.Substring(charOffset, Math.Min(charLimit, normalizedText.Length - charOffset));
                moreCharacters = charOffset + content.Length < normalizedText.Length;
                returnedLines = content.Count(character => character == '\n') + (content.Length > 0 ? 1 : 0);
                moreLines = false;
            }
            else
            {
                var slice = lines.Skip(offset).Take(Math.Clamp(ArgInt(args, "limit", 400), 1, 800)).ToList();
                content = string.Join("\n", slice);
                returnedLines = slice.Count;
                moreLines = offset + slice.Count < totalLines;
                moreCharacters = false;
            }
            string metadata = "file: " + path + "\ntotal_lines: " + totalLines + "\ntotal_characters: " +
                normalizedText.Length + (charMode
                    ? "\ncharacter_range: " + charOffset + "-" + (charOffset + content.Length) + "\nnext_char_offset: " + (moreCharacters ? charOffset + content.Length : -1)
                    : "\nreturned_lines: " + offset + "-" + (offset + returnedLines) + "\nmore_lines: " + (moreLines ? "true" : "false"));
            Next(action, ActionStatus.Done, Count(returnedLines), metadata + "\n\n" + Preview(content, 8000));
            return AgentProtocol.WrapUntrusted("fs_read " + relative + (charMode
                ? " characters " + charOffset + "-" + (charOffset + content.Length) + " of " + normalizedText.Length
                : " lines " + offset + "-" + (offset + returnedLines) + " of " + totalLines) +
                (moreLines || moreCharacters ? " [more content available]" : ""), metadata + "\n\n" + content);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> WriteAsync(JsonElement args, CancellationToken ct)
    {
        var relative = Arg(args, "path");
        var content = Arg(args, "content");
        var action = Start(ActionKind.FsWrite, relative, "", "");
        if (string.IsNullOrWhiteSpace(relative) || relative.Trim() is "." or "..")
        {
            Next(action, ActionStatus.Failed, L.T("нет пути", "no path"));
            return "error: a file path is required";
        }
        if (content.Length > 2_000_000)
        {
            Next(action, ActionStatus.Failed, L.T("содержимое слишком большое", "content is too large"));
            return "error: content is too large";
        }

        try
        {
            var path = Sandbox.ResolveUserPath(_workspace, relative);
            bool existed = File.Exists(path);
            byte[] originalBytes = Array.Empty<byte>();
            TextFileDocument? document = null;
            string originalHash = "";
            string previous;
            bool previousContentOmitted = false;
            if (existed)
            {
                var verified = await Task.Run(() =>
                {
                    var bytes = Sandbox.ReadVerifiedBytes(_workspace, relative, 250L * 1024 * 1024, out var safePath);
                    return (Bytes: bytes, Path: safePath);
                }, ct);
                originalBytes = verified.Bytes;
                path = verified.Path;
                originalHash = Convert.ToHexString(SHA256.HashData(originalBytes));
                document = originalBytes.LongLength > 2_000_000
                    ? TextFileCodec.Inspect(originalBytes)
                    : TextFileCodec.Decode(originalBytes);
                previousContentOmitted = originalBytes.LongLength > 2_000_000 || document.Text.Length > 2_000_000;
                previous = previousContentOmitted
                    ? L.T("файл больше 2 МБ; предпросмотр скрыт", "file is larger than 2 MB; preview omitted")
                    : document.Text;
            }
            else
            {
                previous = L.T("файл ещё не существует", "file does not exist yet");
            }

            string normalizedContent = document == null
                ? TextFileCodec.NormalizeLineEndings(content)
                : TextFileCodec.RestoreLineEndings(content, document);
            byte[] outputBytes = document?.Encode(normalizedContent)
                ?? new TextFileDocument("", new UTF8Encoding(false), Array.Empty<byte>()).Encode(normalizedContent);
            string outputHash = Convert.ToHexString(SHA256.HashData(outputBytes));
            string detail = path + "\n\n" + L.T("текущий файл", "current file") + ":\n" + Preview(previous, 16000) +
                            "\n\n" + L.T("новое содержимое", "new content") + ":\n" + Preview(normalizedContent, 24000);
            bool largeReplacement = existed && previousContentOmitted;
            bool elevated = Sandbox.RequiresElevatedApproval(relative) || largeReplacement;
            if (largeReplacement)
            {
                detail = path + "\n\n" + L.T(
                    "Полное предыдущее содержимое превышает лимит предпросмотра и не показано. Перед записью будет создан полный внешний снимок. Новое содержимое показано ниже полностью.",
                    "The full previous content exceeds the preview limit and is not shown. A complete external snapshot will be created before writing. The new content preview is limited to 24,000 characters.") +
                    "\n\n" + L.T("новое содержимое", "new content") + ":\n" + Preview(normalizedContent, 24000);
            }
            action.Detail = detail;
            bool allowed = await RequireAsync(new PermissionRequest
            {
                Kind = ActionKind.FsWrite,
                Title = largeReplacement
                    ? L.T("замена большого файла", "replace a large file")
                    : elevated
                        ? L.T("изменение файла с влиянием на сборку или запуск", "change to a build or execution-sensitive file")
                        : L.T("создание или замена файла", "create or replace file"),
                Detail = detail,
                Command = relative,
                Destructive = elevated
            }, ct);
            if (!allowed)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                Next(action, ActionStatus.Denied, L.T("отказ", "denied"), detail);
                return "denied by user";
            }

            Next(action, ActionStatus.Running, "");
            EnsureGroup();
            _snapshots?.Capture(path, existed ? originalBytes : null, originalHash);
            _snapshots?.MarkWritten(path, outputHash);
            path = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var parent = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                    Directory.CreateDirectory(parent);
                return Sandbox.WriteVerifiedBytes(_workspace, relative, existed, originalHash, outputBytes,
                    existed ? originalBytes : null);
            }, ct);
            int lines = normalizedContent.Length == 0 ? 0 : TextFileCodec.NormalizeLineEndings(normalizedContent).Split('\n').Length;
            action.Added = lines;
            Next(action, ActionStatus.Done, CountLines(lines), detail);
            return "created " + relative + " (" + lines + " lines)";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> PatchAsync(JsonElement args, CancellationToken ct)
    {
        var relative = Arg(args, "path");
        var action = Start(ActionKind.FsPatch, relative, "", "");
        if (string.IsNullOrWhiteSpace(relative) || relative.Trim() is "." or "..")
        {
            Next(action, ActionStatus.Failed, L.T("нет пути", "no path"));
            return "error: a file path is required";
        }

        try
        {
            var path = Sandbox.ResolveUserPath(_workspace, relative);
            if (!File.Exists(path))
            {
                Next(action, ActionStatus.Failed, L.T("нет файла", "no file"));
                return "error: file not found";
            }

            var edits = new List<(string Find, string Replace)>();
            if (!args.TryGetProperty("edits", out var array) || array.ValueKind != JsonValueKind.Array || array.GetArrayLength() == 0)
            {
                Next(action, ActionStatus.Failed, L.T("нет правок", "no edits"));
                return "error: no edits";
            }

            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object ||
                    !item.TryGetProperty("find", out var findValue) || findValue.ValueKind != JsonValueKind.String ||
                    !item.TryGetProperty("replace", out var replaceValue) || replaceValue.ValueKind != JsonValueKind.String)
                {
                    Next(action, ActionStatus.Failed, L.T("неполная правка", "invalid edit"));
                    return "error: every edit must contain string find and replace values";
                }

                string find = findValue.GetString() ?? "";
                string replace = replaceValue.GetString() ?? "";
                if (find.Length == 0)
                {
                    Next(action, ActionStatus.Failed, L.T("пустой фрагмент", "empty find value"));
                    return "error: find value cannot be empty";
                }
                edits.Add((TextFileCodec.NormalizeLineEndings(find), TextFileCodec.NormalizeLineEndings(replace)));
            }
            if (edits.Count > 30 || edits.Any(edit => edit.Find.Length > 100_000 || edit.Replace.Length > 100_000) ||
                edits.Sum(edit => (long)edit.Find.Length + edit.Replace.Length) > 500_000)
            {
                Next(action, ActionStatus.Failed, L.T("слишком большой набор правок", "patch is too large"));
                return "error: patch is too large";
            }

            byte[] originalBytes = await Task.Run(
                () => Sandbox.ReadVerifiedBytes(_workspace, relative, 2_000_000, out _), ct);

            var document = TextFileCodec.Decode(originalBytes);
            if (document.Text.Contains('\0'))
            {
                Next(action, ActionStatus.Failed, L.T("двоичный файл", "binary file"));
                return "error: binary file cannot be patched";
            }
            string original = TextFileCodec.NormalizeLineEndings(document.Text);
            string originalHash = Convert.ToHexString(SHA256.HashData(originalBytes));
            var updated = original;
            int addedLines = 0;
            int removedLines = 0;
            foreach (var edit in edits)
            {
                int matches = CountOccurrences(updated, edit.Find);
                if (matches != 1)
                {
                    Next(action, ActionStatus.Failed, L.T("неоднозначная правка", "ambiguous patch"), edit.Find);
                    return matches == 0 ? "error: find text not present" : "error: find text occurs more than once";
                }
                int removedByEdit = edit.Find.Count(character => character == '\n');
                int addedByEdit = edit.Replace.Count(character => character == '\n');
                addedLines += Math.Max(0, addedByEdit - removedByEdit);
                removedLines += Math.Max(0, removedByEdit - addedByEdit);
                updated = updated.Replace(edit.Find, edit.Replace, StringComparison.Ordinal);
                if (updated.Length > 2_000_000)
                {
                    Next(action, ActionStatus.Failed, L.T("правка превышает лимит", "patch exceeds the limit"));
                    return "error: patched file exceeds the 2 MB limit";
                }
            }

            if (updated == original)
            {
                Next(action, ActionStatus.Failed, L.T("без изменений", "no changes"));
                return "error: patch does not change the file";
            }

            string outputText = TextFileCodec.RestoreLineEndings(updated, document);
            byte[] outputBytes = document.Encode(outputText);
            string outputHash = Convert.ToHexString(SHA256.HashData(outputBytes));
            string detail = path + "\n\n" + string.Join("\n---\n", edits.Select(edit => "- " + edit.Find + "\n+ " + edit.Replace));
            action.Detail = detail;
            bool elevated = Sandbox.RequiresElevatedApproval(relative);
            bool allowed = await RequireAsync(new PermissionRequest
            {
                Kind = ActionKind.FsPatch,
                Title = elevated
                    ? L.T("изменение файла с влиянием на сборку или запуск", "change to a build or execution-sensitive file")
                    : L.T("правка файла", "patch file"),
                Detail = detail,
                Command = relative,
                Destructive = elevated
            }, ct);
            if (!allowed)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                Next(action, ActionStatus.Denied, L.T("отказ", "denied"), detail);
                return "denied by user";
            }

            Next(action, ActionStatus.Running, "");
            EnsureGroup();
            _snapshots?.Capture(path, originalBytes, originalHash);
            _snapshots?.MarkWritten(path, outputHash);
            path = await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                return Sandbox.WriteVerifiedBytes(_workspace, relative, true, originalHash, outputBytes, originalBytes);
            }, ct);
            action.Added = addedLines;
            action.Removed = removedLines;
            Next(action, ActionStatus.Done, "+" + action.Added + " / −" + action.Removed, detail);
            return "patched " + relative + ", added " + action.Added + ", removed " + action.Removed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> DeleteAsync(JsonElement args, CancellationToken ct)
    {
        string relative = Arg(args, "path");
        var action = Start(ActionKind.FsDelete, relative, "", "");
        if (string.IsNullOrWhiteSpace(relative) || relative.Trim() is "." or "..")
        {
            Next(action, ActionStatus.Failed, L.T("нет пути", "no path"));
            return "error: a file path is required";
        }
        if (_snapshots == null)
        {
            Next(action, ActionStatus.Failed, L.T("откат недоступен", "rollback unavailable"));
            return "error: safe deletion requires snapshot storage";
        }

        try
        {
            string path = Sandbox.ResolveUserPath(_workspace, relative);
            if (!File.Exists(path) || Directory.Exists(path))
            {
                Next(action, ActionStatus.Failed, L.T("файл не найден", "file not found"));
                return "error: only existing files can be deleted";
            }
            var verified = await Task.Run(() =>
            {
                var bytes = Sandbox.ReadVerifiedBytes(_workspace, relative, 250L * 1024 * 1024, out var safePath);
                return (Bytes: bytes, Path: safePath);
            }, ct);
            byte[] original = verified.Bytes;
            path = verified.Path;
            string hash = Convert.ToHexString(SHA256.HashData(original));
            string detail = path + "\n\n" + L.T(
                "Файл будет удалён. Полная исходная копия сохранится для отката.",
                "The file will be deleted. A complete original copy will be kept for rollback.");
            action.Detail = detail;
            bool allowed = await RequireAsync(new PermissionRequest
            {
                Kind = ActionKind.FsDelete,
                Title = L.T("удаление файла", "delete file"),
                Detail = detail,
                Command = relative,
                Destructive = true
            }, ct);
            if (!allowed)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                Next(action, ActionStatus.Denied, L.T("отказ", "denied"), detail);
                return "denied by user";
            }

            Next(action, ActionStatus.Running, "");
            EnsureGroup();
            _snapshots.Capture(path, original, hash);
            var current = await Task.Run(() => Sandbox.ReadVerifiedBytes(
                _workspace, relative, 250L * 1024 * 1024, out _), ct);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(current), Convert.FromHexString(hash)))
                throw new IOException("the file changed before deletion; no changes were made");
            _snapshots.MarkDeleted(path);
            File.Delete(path);
            if (File.Exists(path))
                throw new IOException("the file could not be deleted");
            Next(action, ActionStatus.Done, L.T("удалено", "deleted"), detail);
            return "deleted " + relative + "; the original file is available in rollback";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> MoveAsync(JsonElement args, CancellationToken ct)
    {
        string sourceRelative = Arg(args, "from");
        string destinationRelative = Arg(args, "to");
        var action = Start(ActionKind.FsMove, sourceRelative, "", destinationRelative);
        if (string.IsNullOrWhiteSpace(sourceRelative) || string.IsNullOrWhiteSpace(destinationRelative) ||
            sourceRelative.Trim() is "." or ".." || destinationRelative.Trim() is "." or "..")
        {
            Next(action, ActionStatus.Failed, L.T("нет пути", "missing path"));
            return "error: both from and to file paths are required";
        }
        if (_snapshots == null)
        {
            Next(action, ActionStatus.Failed, L.T("откат недоступен", "rollback unavailable"));
            return "error: safe file moves require snapshot storage";
        }

        try
        {
            string source = Sandbox.ResolveUserPath(_workspace, sourceRelative);
            string destination = Sandbox.ResolveUserPath(_workspace, destinationRelative);
            if (!File.Exists(source) || Directory.Exists(source))
            {
                Next(action, ActionStatus.Failed, L.T("исходный файл не найден", "source file not found"));
                return "error: source must be an existing file";
            }
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase))
            {
                Next(action, ActionStatus.Failed, L.T("пути совпадают", "paths are identical"));
                return "error: source and destination are identical";
            }
            if (File.Exists(destination) || Directory.Exists(destination))
            {
                Next(action, ActionStatus.Failed, L.T("назначение уже существует", "destination already exists"));
                return "error: destination already exists; overwrite is not supported";
            }
            string? parent = Path.GetDirectoryName(destination);
            if (string.IsNullOrWhiteSpace(parent) || !Directory.Exists(parent))
            {
                Next(action, ActionStatus.Failed, L.T("папка назначения не найдена", "destination folder not found"));
                return "error: destination folder must already exist";
            }

            var verifiedSource = await Task.Run(() =>
            {
                var bytes = Sandbox.ReadVerifiedBytes(_workspace, sourceRelative, 250L * 1024 * 1024, out var safePath);
                return (Bytes: bytes, Path: safePath);
            }, ct);
            byte[] original = verifiedSource.Bytes;
            source = verifiedSource.Path;
            string sourceHash = Convert.ToHexString(SHA256.HashData(original));
            string detail = source + "\n\n" + L.T("переместить в", "move to") + "\n" + destination + "\n\n" +
                L.T("Назначение не перезаписывается. Операцию можно отменить через историю изменений.",
                    "The destination will not be overwritten. The operation can be reverted from change history.");
            action.Detail = detail;
            bool allowed = await RequireAsync(new PermissionRequest
            {
                Kind = ActionKind.FsMove,
                Title = L.T("перемещение файла", "move file"),
                Detail = detail,
                Command = sourceRelative + " -> " + destinationRelative,
                Destructive = true
            }, ct);
            if (!allowed)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                Next(action, ActionStatus.Denied, L.T("отказ", "denied"), detail);
                return "denied by user";
            }

            Next(action, ActionStatus.Running, "");
            EnsureGroup();
            _snapshots.Capture(source, original, sourceHash);
            _snapshots.Capture(destination, null, "");
            string destinationHash = Convert.ToHexString(SHA256.HashData(original));
            _snapshots.MarkWritten(destination, destinationHash);
            await Task.Run(() => Sandbox.WriteVerifiedBytes(
                _workspace, destinationRelative, false, "", original, null), ct);
            var currentSource = await Task.Run(() => Sandbox.ReadVerifiedBytes(
                _workspace, sourceRelative, 250L * 1024 * 1024, out _), ct);
            if (!CryptographicOperations.FixedTimeEquals(SHA256.HashData(currentSource), Convert.FromHexString(sourceHash)))
                throw new IOException("the source file changed during the move; the destination copy was kept for recovery");
            _snapshots.MarkDeleted(source);
            File.Delete(source);
            if (File.Exists(source))
                throw new IOException("the source file could not be removed; the destination copy was kept for recovery");
            Next(action, ActionStatus.Done, L.T("перемещено", "moved"), detail);
            return "moved " + sourceRelative + " to " + destinationRelative + "; operation is available in rollback";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            throw;
        }
    }

    private async Task<string> ShellAsync(JsonElement args, CancellationToken ct)
    {
        var command = Arg(args, "command").Trim();
        var action = Start(ActionKind.ShellRun, Shorten(command, 64), "", command);
        if (command.Length == 0)
        {
            Next(action, ActionStatus.Failed, L.T("нет команды", "no command"));
            return "error: a command is required";
        }
        if (command.Length > 16000)
        {
            Next(action, ActionStatus.Failed, L.T("команда слишком длинная", "command is too long"));
            return "error: command is too long";
        }

        int timeoutSeconds = Math.Clamp(ArgInt(args, "timeout_seconds", 90), 5, 600);
        string detail = _workspace + "\n\n" + command;
        action.Detail = detail;

        try
        {
            bool allowed = await RequireAsync(new PermissionRequest
            {
                Kind = ActionKind.ShellRun,
                Title = L.T("запуск команды", "run a command"),
                Detail = detail,
                Command = command,
                Destructive = true
            }, ct);
            if (!allowed)
            {
                if (ct.IsCancellationRequested)
                    throw new OperationCanceledException(ct);
                Next(action, ActionStatus.Denied, L.T("отказ", "denied"), detail);
                return "denied by user";
            }

            Next(action, ActionStatus.Running, L.T("выполняется", "running"));
            var result = await ProcessRunner.RunAsync(_workspace, command,
                TimeSpan.FromSeconds(timeoutSeconds), ct);

            if (result.TimedOut)
            {
                string timeoutInfo = L.T("время вышло", "timed out") + " · " + timeoutSeconds + L.T(" с", " s");
                Next(action, ActionStatus.Failed, timeoutInfo, result.Output);
                return AgentProtocol.WrapUntrusted("shell_run " + command, result.Output);
            }

            string info = L.Ru ? "код " + result.ExitCode : "exit " + result.ExitCode;
            Next(action, result.ExitCode == 0 ? ActionStatus.Done : ActionStatus.Failed, info, result.Output,
                result.ExitCode);
            return AgentProtocol.WrapUntrusted("shell_run " + command, result.Output);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(action);
            throw;
        }
        catch (Exception ex)
        {
            Next(action, ActionStatus.Failed, L.T("ошибка", "error"), ex.Message);
            return "error: " + ex.Message;
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        if (value.Length == 0)
            return 0;
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    private async Task<string> SearchAsync(JsonElement args, CancellationToken ct)
    {
        var query = Arg(args, "query");
        var ev = Start(ActionKind.WebSearch, query, "", query);
        try
        {
            Next(ev, ActionStatus.Running, L.T("поиск", "searching"));
            var results = await WebTools.SearchAsync(query, ct);
            var text = string.Join("\n\n", results);
            Next(ev, ActionStatus.Done,
                results.Count + (L.Ru ? " источников" : " sources"),
                text.Length == 0 ? "(no results)" : text);
            return AgentProtocol.WrapUntrusted("web_search " + query,
                results.Count == 0 ? "no results" : text);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Next(ev, ActionStatus.Cancelled, L.T("отменено", "cancelled"));
            throw;
        }
        catch (Exception ex)
        {
            Next(ev, ActionStatus.Failed, L.T("нет сети", "no network"), ex.Message);
            return "error: " + ex.Message;
        }
    }

    private async Task<string> FetchAsync(JsonElement args, CancellationToken ct)
    {
        var url = Arg(args, "url");
        var ev = Start(ActionKind.WebFetch, Shorten(url), "", url);
        try
        {
            Next(ev, ActionStatus.Running, L.T("загрузка", "loading"));
            int offset = Math.Max(0, ArgInt(args, "offset", 0));
            int limit = Math.Clamp(ArgInt(args, "limit", 12000), 1000, 12000);
            var (title, text, nextOffset) = await WebTools.FetchAsync(url, ct, offset, limit);
            string pagination = nextOffset.HasValue ? "\n[next_offset=" + nextOffset.Value + "]" : "\n[complete]";
            Next(ev, ActionStatus.Done,
                (text.Length / 1024) + " KB",
                title + "\n" + url + "\n\n" + Preview(text, 8000) + pagination);
            return AgentProtocol.WrapUntrusted("web_fetch " + url, title + "\n" + text + pagination);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            Next(ev, ActionStatus.Cancelled, L.T("отменено", "cancelled"));
            throw;
        }
        catch (Exception ex)
        {
            Next(ev, ActionStatus.Failed, L.T("не загрузилось", "failed"), ex.Message);
            return "error: " + ex.Message;
        }
    }

    private async Task<string> AskAsync(JsonElement args, CancellationToken ct)
    {
        var question = Arg(args, "question");
        var options = new List<AskOption>();
        if (args.TryGetProperty("options", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray().Take(3))
            {
                var label = Arg(item, "label");
                var value = Arg(item, "value");
                if (string.IsNullOrWhiteSpace(label))
                    continue;
                options.Add(new AskOption
                {
                    Label = VisualValidator.Clean(label, 4),
                    Value = string.IsNullOrWhiteSpace(value) ? label : value,
                    Glyph = string.IsNullOrWhiteSpace(Arg(item, "glyph")) ? "check" : Arg(item, "glyph")
                });
            }
        }

        if (options.Count == 0)
        {
            options.Add(new AskOption { Label = L.T("да", "yes"), Value = "yes", Glyph = "check" });
            options.Add(new AskOption { Label = L.T("нет", "no"), Value = "no", Glyph = "cross" });
        }

        var ev = Start(ActionKind.AskUser, VisualValidator.Clean(question, 6), "", question);
        try
        {
            string choice = "";
            if (Ask != null)
                choice = await Ask(new AskRequest { Question = question, Options = options }, ct);
            Next(ev, ActionStatus.Done, choice, "chosen: " + choice);
            return "user chose: " + choice;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            MarkCancelled(ev);
            throw;
        }
    }

    private static string Shorten(string text, int limit = 42)
    {
        if (string.IsNullOrEmpty(text))
            return "";
        return text.Length <= limit ? text : text[..limit] + "…";
    }
}
