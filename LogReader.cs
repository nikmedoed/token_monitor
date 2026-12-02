using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;

namespace TokenMonitor;

record JournalEntry(string Path, string Project, string Model, DateTime Updated, long Bytes)
{
    public static string ShortId(string path)
    {
        string name = System.IO.Path.GetFileNameWithoutExtension(path);
        return name[Math.Max(0, name.Length - 8)..];
    }
}

record JournalCheckpoint(long Position, long Length, DateTime LastWrite, DateTime Created, string Version,
    string Account, bool Subagent, string Model, string Effort, Sample? LastCall, Sample? LastQuota,
    RequestCheckpoint Request);

sealed class LogReader(string directory, Action<JournalRequest>? completed = null, Action<string, Sample>? quotaIndex = null)
{
    private string? path;
    private DateTime lastWrite;
    private DateTime created;
    private long length = -1;
    private long position;
    private string model = "", effort = "";
    private readonly Queue<Sample> calls = new(), quotas = new();
    private long callCount;
    private bool changed;
    private RequestTracker requests = new();
    private Snapshot? snapshot;
    private string version = "";
    public string Account { get; private set; } = "";
    private bool subagent;

    public JournalCheckpoint Checkpoint() => new(position, length, lastWrite, created, version, Account,
        subagent, model, effort, calls.LastOrDefault(), quotas.LastOrDefault(), requests.Checkpoint());

    public void Restore(string filePath, JournalCheckpoint state)
    {
        path = filePath;
        (position, length, lastWrite, created) = (state.Position, state.Length, state.LastWrite, state.Created);
        (version, Account, subagent, model, effort) = (state.Version, state.Account, state.Subagent, state.Model, state.Effort);
        if (state.LastCall is { } call) calls.Enqueue(call);
        if (state.LastQuota is { } quota) quotas.Enqueue(quota);
        requests = CreateTracker();
        requests.Restore(state.Request);
    }

    private RequestTracker CreateTracker() => new(completed is null ? null : (id, request) =>
    {
        if (!subagent) completed(new(id, version, Account, request));
    });

    internal IEnumerable<FileInfo> Files() => Directory.Exists(directory)
        ? new DirectoryInfo(directory).EnumerateFiles("rollout-*.jsonl", new EnumerationOptions
            { RecurseSubdirectories = true, IgnoreInaccessible = true })
        : [];

    public JournalEntry[] RecentJournals() => Files().OrderByDescending(file => file.LastWriteTimeUtc)
        .ThenByDescending(file => file.FullName).Take(30).Select(Describe).ToArray();

    private static JournalEntry Describe(FileInfo file)
    {
        string project = "", model = "";
        long bytes = 0;
        try
        {
            bytes = file.Length;
            using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var prefix = new byte[32 * 1024];
            int length = stream.ReadAtLeast(prefix, prefix.Length, throwOnEndOfStream: false);
            foreach (var line in Encoding.UTF8.GetString(prefix, 0, length).Split('\n'))
            {
                if (!line.Contains("\"session_meta\"", StringComparison.Ordinal) &&
                    !line.Contains("\"turn_context\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line.TrimStart('\uFEFF'));
                    var payload = Get(doc.RootElement, "payload");
                    switch (Str(doc.RootElement, "type"))
                    {
                        case "session_meta":
                            string cwd = Str(payload, "cwd") ?? "";
                            project = Path.GetFileName(Path.TrimEndingDirectorySeparator(cwd));
                            break;
                        case "turn_context":
                            model = Str(payload, "model") ?? "";
                            break;
                    }
                }
                catch (JsonException) { }
                if (project.Length > 0 && model.Length > 0) break;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return new(file.FullName, project, model, file.LastWriteTime, bytes);
    }

    public Snapshot? Refresh(string? selectedPath) => RefreshFile(selectedPath is null
        ? Files().MaxBy(f => (f.LastWriteTimeUtc, f.FullName))
        : new FileInfo(selectedPath));

    internal Snapshot? RefreshFile(FileInfo? file)
    {
        if (file is null || !file.Exists) return null;
        long observedLength = file.Length;
        var observedWrite = file.LastWriteTimeUtc;
        var observedCreation = file.CreationTimeUtc;
        if (path == file.FullName && observedLength == length && observedWrite == lastWrite &&
            observedCreation == created) return snapshot;

        using var stream = file.Open(FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (path != file.FullName || observedCreation != created || observedLength < length ||
            (observedLength == length && observedWrite != lastWrite))
        {
            path = file.FullName;
            position = 0;
            calls.Clear();
            callCount = 0;
            version = Account = "";
            subagent = false;
            requests = CreateTracker();
            quotas.Clear();
            model = effort = "";
            snapshot = null;
        }
        stream.Position = position;
        changed = false;
        byte[] buffer = new byte[16 * 1024];
        using var line = new MemoryStream();
        long remaining = observedLength - position;
        int read;
        while (remaining > 0 && (read = stream.Read(buffer, 0, (int)Math.Min(remaining, buffer.Length))) != 0)
        {
            remaining -= read;
            int start = 0;
            while (start < read)
            {
                int end = Array.IndexOf(buffer, (byte)'\n', start, read - start);
                if (end < 0)
                {
                    line.Write(buffer, start, read - start);
                    break;
                }

                int count = end - start;
                line.Write(buffer, start, count);
                ReadOnlySpan<byte> row = line.GetBuffer().AsSpan(0, (int)line.Length);
                if (row.IndexOf("\"token_count\""u8) >= 0 || row.IndexOf("\"turn_context\""u8) >= 0 ||
                    row.IndexOf("\"task_started\""u8) >= 0 || row.IndexOf("\"task_complete\""u8) >= 0 ||
                    row.IndexOf("\"turn_aborted\""u8) >= 0 ||
                    row.IndexOf("\"session_meta\""u8) >= 0)
                    Parse(Encoding.UTF8.GetString(row).TrimStart('\uFEFF'));
                position += line.Length + 1;
                line.SetLength(0);
                start = end + 1;
            }
        }

        if (remaining == 0) (length, lastWrite, created) = (observedLength, observedWrite, observedCreation);
        if (changed && completed is null)
            snapshot = new(model, effort, calls.ToArray(), quotas.ToArray(), callCount, requests.History(), version, Account);
        return snapshot;
    }

    private void Parse(string line)
    {
        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var payload = Get(root, "payload");
            if (Str(root, "type") == "session_meta")
            {
                version = Str(payload, "cli_version") ?? "";
                Account = Str(payload, "creator_account_id") ?? "";
                changed = true;
                var source = Get(payload, "source");
                subagent = Get(source, "subagent").ValueKind != JsonValueKind.Undefined ||
                    Str(payload, "source") == "subagent";
                return;
            }
            if (Str(root, "type") == "turn_context")
            {
                var nextModel = Str(payload, "model") ?? model;
                var nextEffort = Str(payload, "effort") ?? Str(Get(Get(payload, "collaboration_mode"), "settings"), "reasoning_effort") ?? "";
                changed |= nextModel != model || nextEffort != effort;
                (model, effort) = (nextModel, nextEffort);
                requests.SetContext(Str(payload, "turn_id"), model, effort);
                return;
            }

            if (Str(root, "type") != "event_msg" ||
                !DateTimeOffset.TryParse(Str(root, "timestamp"), out var time)) return;

            string? kind = Str(payload, "type");
            if (Str(payload, "turn_id") is { } turnId)
            {
                if (kind == "task_started")
                {
                    var rootId = Str(payload, "root_turn_id");
                    var attribution = Get(payload, "turn_attribution");
                    var trigger = Str(attribution, "turn_trigger");
                    if ((rootId is null || rootId == turnId) && Str(attribution, "parent_turn_id") is null &&
                        (trigger is null or "composer"))
                    {
                        requests.Start(turnId, time, quotas.LastOrDefault(), model, effort);
                        changed = true;
                    }
                }
                if (kind is "task_complete" or "turn_aborted")
                    changed |= requests.End(turnId, time, kind == "turn_aborted" ? RequestStatus.Aborted : RequestStatus.Completed);
            }
            if (kind != "token_count") return;

            var info = Get(payload, "info");
            var limits = Get(payload, "rate_limits");
            var sample = new Sample(time, ReadUsage(Get(info, "last_token_usage")),
                ReadUsage(Get(info, "total_token_usage")), Num(info, "model_context_window"),
                ReadLimit(limits, 300), ReadLimit(limits, 10080));
            bool newCall = sample.Last is not null && sample.Total is not null && calls.LastOrDefault()?.Total != sample.Total;
            requests.Observe(sample, newCall);
            if (newCall)
            {
                calls.Enqueue(sample);
                if (calls.Count > 45) calls.Dequeue();
                callCount++;
                changed = true;
            }
            if (sample.Five is not null || sample.Week is not null)
            {
                if (!subagent) quotaIndex?.Invoke(Account, new(sample.Time, null, null, 0, sample.Five, sample.Week));
                quotas.Enqueue(sample);
                while (quotas.Count > 1 && quotas.Peek().Time < time.AddMinutes(-15))
                    quotas.Dequeue();
                changed = true;
            }
        }
        catch (JsonException) { }
    }

    private static JsonElement Get(JsonElement item, string key) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(key, out var value) ? value : default;
    private static string? Str(JsonElement item, string key) =>
        Get(item, key) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;
    private static long Num(JsonElement item, string key) =>
        Get(item, key) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out long number) ? number : 0;
    private static Usage? ReadUsage(JsonElement item) => item.ValueKind == JsonValueKind.Object
        ? new(Num(item, "input_tokens"), Num(item, "cached_input_tokens"), Num(item, "output_tokens"),
              Num(item, "reasoning_output_tokens"), Num(item, "total_tokens")) : null;

    private static Limit? ReadLimit(JsonElement limits, long minutes)
    {
        var id = Str(limits, "limit_id");
        if (id is not null && id != "codex") return null;
        foreach (var key in new[] { "primary", "secondary" })
        {
            var item = Get(limits, key);
            long reset = Num(item, "resets_at");
            if (Num(item, "window_minutes") == minutes && reset is > 0 and <= 253402300799 &&
                Get(item, "used_percent") is { ValueKind: JsonValueKind.Number } used &&
                used.TryGetDouble(out var percent) && double.IsFinite(percent) && percent >= 0)
                return new(percent, reset);
        }
        return null;
    }
}
