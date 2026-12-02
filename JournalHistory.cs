using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TokenMonitor;

record JournalQuota(string Account, Sample Sample);

record IndexedJournal(JournalCheckpoint Checkpoint, JournalRequest[] Requests, JournalQuota[] Quotas);

sealed class JournalHistory(string codexHome, LogReader sessions, LogReader archive, string? storage = null)
{
    public static readonly TimeSpan ReconcileInterval = TimeSpan.FromMinutes(1);
    private static readonly JsonSerializerOptions JsonOptions = new() { IgnoreReadOnlyProperties = true };
    private readonly string directory = storage ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexLiveMonitor", "history-v1",
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(codexHome)).ToUpperInvariant()))));
    private readonly ConcurrentDictionary<string, byte> pending = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, IndexedJournal>? indexed;
    private DateTimeOffset reconcileAt = DateTimeOffset.MinValue;
    private FileInfo? latestSession;

    public string? LatestSessionPath => latestSession?.FullName;

    public void Changed(string path)
    {
        string name = Path.GetFileName(path);
        if (name.StartsWith("rollout-", StringComparison.OrdinalIgnoreCase) &&
            name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            pending.TryAdd(path, 0);
    }

    public IReadOnlyDictionary<string, IndexedJournal> Refresh(DateTimeOffset now)
    {
        indexed ??= Load();
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        if (now >= reconcileAt || (latestSession is not null && !File.Exists(latestSession.FullName)))
        {
            latestSession = null;
            foreach (var file in sessions.Files()) AddSession(file);
            foreach (var file in archive.Files()) Add(file);
            reconcileAt = now + ReconcileInterval;
        }
        foreach (var path in pending.Keys)
        {
            pending.TryRemove(path, out _);
            var file = new FileInfo(path);
            if (file.Exists) AddSession(file);
        }

        Exception? failure = null;
        foreach (var (name, file) in files)
        {
            try { Update(name, file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                reconcileAt = DateTimeOffset.MinValue;
                failure ??= ex;
            }
        }
        if (failure is not null) throw failure;
        return indexed;

        void AddSession(FileInfo file)
        {
            Add(file);
            if (latestSession is null ||
                (file.LastWriteTimeUtc, file.FullName).CompareTo((latestSession.LastWriteTimeUtc, latestSession.FullName)) >= 0)
                latestSession = file;
        }

        void Add(FileInfo file)
        {
            if (!files.TryGetValue(file.Name, out var other) ||
                (file.LastWriteTimeUtc, file.Length).CompareTo((other.LastWriteTimeUtc, other.Length)) > 0)
                files[file.Name] = file;
        }
    }

    private Dictionary<string, IndexedJournal> Load()
    {
        Directory.CreateDirectory(directory);
        var result = new Dictionary<string, IndexedJournal>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in Directory.EnumerateFiles(directory, "rollout-*.jsonl.json"))
        {
            using var stream = File.OpenRead(path);
            try
            {
                result.Add(Path.GetFileNameWithoutExtension(path), JsonSerializer.Deserialize<IndexedJournal>(stream, JsonOptions)
                    ?? throw new IOException($"Empty journal history: {path}"));
            }
            catch (JsonException ex)
            {
                throw new IOException($"Cannot read journal history: {path}", ex);
            }
        }
        return result;
    }

    private void Update(string name, FileInfo file)
    {
        if (!file.Exists) return;
        indexed!.TryGetValue(name, out var prior);
        var checkpoint = prior?.Checkpoint;
        if (checkpoint is not null && checkpoint.Length == file.Length &&
            checkpoint.LastWrite == file.LastWriteTimeUtc && checkpoint.Created == file.CreationTimeUtc) return;

        var requests = new Dictionary<(string Account, string Id), JournalRequest>();
        var quotas = new HashSet<JournalQuota>();
        var reader = new LogReader("", request => requests.TryAdd((request.Account, request.Id), request),
            (account, sample) => quotas.Add(new(account, sample)));
        if (checkpoint is not null) reader.Restore(file.FullName, checkpoint);
        reader.RefreshFile(file);
        if (prior is not null)
        {
            foreach (var request in prior.Requests) requests.TryAdd((request.Account, request.Id), request);
            quotas.UnionWith(prior.Quotas);
        }
        var journal = new IndexedJournal(reader.Checkpoint(), requests.Values.ToArray(), quotas.ToArray());
        string destination = Path.Combine(directory, name + ".json");
        string temporary = destination + ".tmp";
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, destination, overwrite: true);
        indexed[name] = journal;
    }
}
