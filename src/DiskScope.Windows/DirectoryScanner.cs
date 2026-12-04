using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.ExceptionServices;
using DiskScope.Core;
using Microsoft.Win32.SafeHandles;
using static DiskScope.Windows.WindowsMetadataReader;

namespace DiskScope.Windows;

public sealed class DirectoryScanner
{
    private readonly Func<SafeFileHandle, CancellationToken, byte[], IEnumerable<DirectoryEntry>> enumerate, fallback;

    public DirectoryScanner() : this(DirectoryEnumeration.Full, DirectoryEnumeration.Compatible) { }

    internal DirectoryScanner(
        Func<SafeFileHandle, CancellationToken, byte[], IEnumerable<DirectoryEntry>> enumerate,
        Func<SafeFileHandle, CancellationToken, byte[], IEnumerable<DirectoryEntry>> fallback)
    { this.enumerate = enumerate; this.fallback = fallback; }

    // Metadata workers. Null picks a count from the storage behind the scanned volumes.
    internal int? Workers { get; init; }

    public Task<ScanSnapshot> ScanAsync(IEnumerable<string> roots, IProgress<ScanProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string[] selected = roots.ToArray();
        return Task.Run(() => Scan(PathPolicy.NormalizeRoots(selected), progress, cancellationToken), CancellationToken.None);
    }

    internal static int DefaultWorkers(IEnumerable<string> volumes)
    {
        // Metadata calls on solid-state storage are kernel-bound: they scale with threads
        // until file-system and filter-driver locks saturate (measured: 1 -> 4 workers 3.2x,
        // 6 about the same, 8+ slower). Rotating disks pay a seek per stray request.
        bool?[] seek = volumes.Select(NativeMethods.IncursSeekPenalty).ToArray();
        if (seek.Any(s => s == true)) return 2;
        int cpu = Environment.ProcessorCount;
        return Math.Clamp(cpu / 2, 2, seek.Any(s => s is null) ? 4 : 6);
    }

    private ScanSnapshot Scan(string[] roots, IProgress<ScanProgress>? progress, CancellationToken token)
    {
        var started = DateTimeOffset.Now; var watch = Stopwatch.StartNew();
        string[] volumes = roots.Select(p => Path.GetPathRoot(p)!).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var before = volumes.Select(VolumeCatalog.Read).ToArray();
        var builder = new ScanBuilder(); var reader = new WindowsMetadataReader();
        int directories = 0; long lastReport = -1000, logical = 0, allocated = 0; string current = roots[0];
        void Report(bool force = false)
        {
            if (!force && watch.ElapsedMilliseconds - lastReport < 150) return;
            lastReport = watch.ElapsedMilliseconds;
            progress?.Report(new(builder.Count, directories, current, watch.Elapsed, logical, allocated));
        }
        VolumeContext Context(string root)
        {
            string volume = Path.GetPathRoot(root)!;
            bool ntfs = before.Any(v => string.Equals(v.Root, volume, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(v.FileSystem, "NTFS", StringComparison.OrdinalIgnoreCase));
            return new(NativeMethods.ResolveDevice(root), ntfs);
        }
        var initial = new List<Work>();
        foreach (string root in roots)
        {
            FileMetadata metadata; bool directory = true; VolumeContext? volume = null;
            try
            {
                volume = Context(root);
                using var handle = NativeMethods.Open(root, device: volume.Device);
                if (NativeMethods.IsRemote(handle)) throw new Win32Exception(50, "Network volumes are not scanned.");
                metadata = reader.Inspect(handle, root, null, volume, out uint attrs, out _);
                directory = (attrs & 16) != 0;
                if (!directory) throw new ArgumentException("?대뜑 ?먮뒗 ?쒕씪?대툕瑜??좏깮?섏꽭??");
                if (metadata.State == EntryState.Complete || (metadata.State & (EntryState.ReparseSkipped | EntryState.CloudSkipped)) == 0)
                    metadata = metadata with { State = metadata.State | EntryState.NotEnumerated };
            }
            catch (Win32Exception ex) { metadata = Failed(ex.NativeErrorCode); }
            catch (Exception ex) when (IsMetadataError(ex)) { metadata = Failed(13); }
            int id = builder.Add(root, -1, directory, metadata);
            logical += metadata.LogicalBytes ?? 0; allocated += metadata.AllocatedBytes ?? 0;
            if (metadata.State.HasFlag(EntryState.NotEnumerated) && volume is not null)
                initial.Add(new(id, root, metadata.Identity, volume, null));
        }
        Report(true);

        using var run = new Run(this, Math.Max(1, Workers ?? DefaultWorkers(volumes)), token);
        try
        {
            int outstanding = 0;
            foreach (var work in initial) { run.Queue.Push(new(work, null, 0)); outstanding++; }
            run.Start();
            while (outstanding > 0)
            {
                Batch batch = run.Results.Take(run.Stop.Token);
                run.Stop.Token.ThrowIfCancellationRequested();
                var work = batch.Work; current = work.Path;
                foreach (var child in batch.Children)
                {
                    int childId = builder.Add(child.Name, work.Id, child.IsDirectory, child.Metadata);
                    logical += child.Metadata.LogicalBytes ?? 0;
                    allocated += child.Metadata.AllocatedBytes is { } bytes ? bytes / Math.Max(1u, child.Metadata.LinkCount) : 0;
                    if (!child.Enumerate) continue;
                    run.Queue.Push(new(new(childId, Path.Combine(work.Path, child.Name), child.Metadata.Identity, work.Volume,
                        child.Handle), null, 0));
                    outstanding++;
                }
                if (batch.Final is { } outcome)
                {
                    Apply(builder, work.Id, outcome);
                    if (outcome.Kind == OutcomeKind.Enumerated) directories++;
                    outstanding--;
                }
                Report();
            }
        }
        catch (OperationCanceledException) when (run.Stop.IsCancellationRequested) { }
        finally { run.Finish(); }
        if (run.Fault is { } fault) ExceptionDispatchInfo.Throw(fault);
        Report(true);
        return builder.Publish(started, token.IsCancellationRequested, before, volumes.Select(VolumeCatalog.Read).ToArray());
    }

    private static void Apply(ScanBuilder builder, int id, Outcome outcome)
    {
        var m = builder[id].Metadata;
        builder.Update(id, outcome.Kind switch
        {
            OutcomeKind.Enumerated or OutcomeKind.Repeated => m with { State = m.State & ~EntryState.NotEnumerated },
            OutcomeKind.Changed => m with { State = m.State | EntryState.Changed },
            OutcomeKind.Failed => m with { State = m.State | ErrorState(outcome.Error), NativeError = outcome.Error },
            _ => m with { State = m.State | EntryState.IoError, NativeError = 13 }
        });
    }

    private static bool IsMetadataError(Exception ex) => ex is IOException or InvalidDataException or OverflowException;

    // Fills entries from the primary enumeration; on a malformed or unsupported response,
    // restarts on the same identity-checked handle with the fallback, skipping names
    // already taken, so exact case and UTF-16 are preserved and nothing is counted twice.
    private void EnumerateInto(SafeFileHandle handle, CancellationToken token, byte[] buffer, List<DirectoryEntry> entries)
    {
        using (var primary = enumerate(handle, token, buffer).GetEnumerator())
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                try { if (!primary.MoveNext()) return; }
                catch (Exception ex) when (ex is InvalidDataException or OverflowException ||
                    ex is Win32Exception { NativeErrorCode: 1 or 13 or 24 or 50 or 87 })
                {
                    break;
                }
                entries.Add(primary.Current);
            }
        }
        var seen = new HashSet<string>(entries.Count, StringComparer.Ordinal);
        foreach (var entry in entries) seen.Add(entry.Name);
        foreach (var entry in fallback(handle, token, buffer))
        {
            token.ThrowIfCancellationRequested();
            if (seen.Add(entry.Name)) entries.Add(entry);
        }
    }

    // Handle: the folder's own handle from its inspection, opened with list access, so it is
    // enumerated without a second open and cannot be swapped in between. Null: open by path.
    private sealed record Work(int Id, string Path, FileIdentity? Expected, VolumeContext Volume, SafeFileHandle? Handle);
    private readonly record struct Child(string Name, bool IsDirectory, bool Enumerate, FileMetadata Metadata, SafeFileHandle? Handle);
    private enum OutcomeKind { Enumerated, Repeated, Changed, Failed, Malformed }
    private readonly record struct Outcome(OutcomeKind Kind, int Error = 0);
    // Final == null: more children of the same folder follow in later batches.
    private sealed record Batch(Work Work, Child[] Children, Outcome? Final);
    private readonly record struct Item(Work? Work, Job? Job, int Start);

    // A large folder whose entries are inspected in chunks by several workers through one
    // shared directory handle. The worker that finishes the last chunk closes the handle and
    // reports the folder's outcome, after every chunk's children were posted.
    private sealed class Job(Work work, SafeFileHandle handle, List<DirectoryEntry> entries, Outcome outcome, int chunks)
    {
        public readonly Work Work = work;
        public readonly SafeFileHandle Handle = handle;
        public readonly List<DirectoryEntry> Entries = entries;
        public readonly Outcome Outcome = outcome;
        public int Remaining = chunks;
        public volatile bool Aborted;
    }

    private sealed class WorkQueue
    {
        // LIFO keeps traversal close to depth-first: fewer pending folders, warmer caches.
        private readonly Stack<Item> items = new();
        private bool completed;
        public void Push(Item item) { lock (items) { items.Push(item); Monitor.Pulse(items); } }
        public bool TryTake(out Item item)
        {
            lock (items)
            {
                while (items.Count == 0)
                {
                    if (completed) { item = default; return false; }
                    Monitor.Wait(items);
                }
                item = items.Pop(); return true;
            }
        }
        public void Complete() { lock (items) { completed = true; Monitor.PulseAll(items); } }
        public Item[] Drain() { lock (items) { var left = items.ToArray(); items.Clear(); return left; } }
    }

    // One scan's worker pool. Workers never touch the ScanBuilder: they post batches that the
    // coordinator appends, so parents always precede children and children of one batch are
    // contiguous. Per-worker reader and buffer; the visited set is shared.
    private sealed class Run(DirectoryScanner scanner, int workers, CancellationToken token) : IDisposable
    {
        private const int ChunkSize = 256;
        // Folder handles kept open while queued (a few KiB of kernel memory each). Above this,
        // folders are reopened by path; measured on C:\Windows the reuse saves ~20 % of
        // single-worker time, and nothing once file-system locks are the limit.
        private const int HandleBudget = 8192;
        private int queuedHandles;
        private readonly ConcurrentDictionary<FileIdentity, byte> visited = new();
        private Task[] threads = [];
        private Exception? fault;
        public readonly CancellationTokenSource Stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        public readonly WorkQueue Queue = new();
        public readonly BlockingCollection<Batch> Results = new(new ConcurrentQueue<Batch>());
        public Exception? Fault => Volatile.Read(ref fault);

        public void Start() => threads = Enumerable.Range(0, workers).Select(_ => Task.Factory.StartNew(Worker,
            CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)).ToArray();

        public void Finish()
        {
            Stop.Cancel(); Queue.Complete();
            Task.WaitAll(threads);
            foreach (var item in Queue.Drain())
            {
                if (item.Job is { } job) Release(job, aborted: true);
                item.Work?.Handle?.Dispose();
            }
            while (Results.TryTake(out var batch))
                foreach (var child in batch.Children) child.Handle?.Dispose();
        }

        public void Dispose() { Stop.Dispose(); Results.Dispose(); }

        private void Worker()
        {
            var reader = new WindowsMetadataReader(); byte[] buffer = new byte[64 * 1024];
            try
            {
                while (Queue.TryTake(out Item item))
                {
                    if (item.Job is { } job) Chunk(job, item.Start, reader);
                    else Folder(item.Work!, reader, buffer);
                }
            }
            catch (OperationCanceledException) when (Stop.IsCancellationRequested) { }
            catch (Exception ex) { Interlocked.CompareExchange(ref fault, ex, null); Stop.Cancel(); }
        }

        private void Folder(Work work, WindowsMetadataReader reader, byte[] buffer)
        {
            SafeFileHandle? handle = work.Handle; var entries = new List<DirectoryEntry>(); Outcome outcome;
            if (handle is not null) Interlocked.Decrement(ref queuedHandles);
            try
            {
                try
                {
                    Stop.Token.ThrowIfCancellationRequested();
                    FileIdentity? actual;
                    if (handle is not null) actual = work.Expected;
                    else
                    {
                        handle = NativeMethods.Open(work.Path, enumerate: true, device: work.Volume.Device);
                        actual = reader.TryIdentity(handle);
                        if (work.Expected is { } expected && actual != expected) { Post(work, [], new(OutcomeKind.Changed)); return; }
                    }
                    // Repeated roots (including case variants) never enumerate the same directory twice.
                    if (actual is { } directoryId && !visited.TryAdd(directoryId, 0)) { Post(work, [], new(OutcomeKind.Repeated)); return; }
                    scanner.EnumerateInto(handle, Stop.Token, buffer, entries);
                    outcome = new(OutcomeKind.Enumerated);
                }
                catch (Win32Exception ex) { outcome = new(OutcomeKind.Failed, ex.NativeErrorCode); }
                catch (Exception ex) when (IsMetadataError(ex)) { outcome = new(OutcomeKind.Malformed); }
                // Entries listed before a failure are still inspected and kept.
                if (handle is null || entries.Count <= ChunkSize || workers == 1)
                {
                    Post(work, handle is null ? [] : Inspect(handle, work, entries, 0, entries.Count, reader), outcome);
                    return;
                }
                int chunks = (entries.Count + ChunkSize - 1) / ChunkSize;
                var job = new Job(work, handle, entries, outcome, chunks); handle = null;
                for (int c = chunks - 1; c >= 1; c--) Queue.Push(new(null, job, c * ChunkSize));
                Chunk(job, 0, reader);
            }
            finally { handle?.Dispose(); }
        }

        private void Chunk(Job job, int start, WindowsMetadataReader reader)
        {
            bool done = false;
            try
            {
                Stop.Token.ThrowIfCancellationRequested();
                int end = Math.Min(start + ChunkSize, job.Entries.Count);
                Post(job.Work, Inspect(job.Handle, job.Work, job.Entries, start, end, reader), null);
                done = true;
            }
            finally { Release(job, !done); }
        }

        private void Release(Job job, bool aborted)
        {
            if (aborted) job.Aborted = true;
            if (Interlocked.Decrement(ref job.Remaining) != 0) return;
            job.Handle.Dispose();
            if (!job.Aborted) Post(job.Work, [], job.Outcome);
        }

        private void Post(Work work, Child[] children, Outcome? final) => Results.Add(new(work, children, final));

        private Child[] Inspect(SafeFileHandle directory, Work work, List<DirectoryEntry> entries, int start, int end,
            WindowsMetadataReader reader)
        {
            var children = new Child[end - start];
            for (int i = start; i < end; i++)
            {
                Stop.Token.ThrowIfCancellationRequested();
                var entry = entries[i];
                FileMetadata metadata; SafeFileHandle? child = null; bool listable = false;
                if ((entry.Attributes & SkipAttributes) != 0) metadata = Skipped(entry.Attributes, entry.Length);
                else
                {
                    try
                    {
                        // A folder is opened once, with list access, and that handle is later
                        // enumerated. Any refusal falls back to the attribute-only open, whose
                        // result (and the later enumeration error) matches a separate open.
                        if (entry.IsDirectory)
                            try { child = NativeMethods.OpenRelative(directory, entry.Name, enumerate: true); listable = true; }
                            catch (Win32Exception) { }
                        child ??= NativeMethods.OpenRelative(directory, entry.Name);
                        metadata = reader.Inspect(child, work.Path, entry.Name, work.Volume, out uint attrs, out _);
                        // Directory-index timestamps can lag the directory handle even in a
                        // quiescent tree. Handle-before/after checks are the authoritative check.
                        if ((attrs & 16) != (entry.Attributes & 16) ||
                            (!entry.IsDirectory && metadata.DefaultBytes != entry.Length))
                            metadata = metadata with { State = metadata.State | EntryState.Changed | EntryState.AllocationUnknown,
                                AllocatedBytes = null };
                    }
                    catch (Win32Exception ex) { metadata = Failed(ex.NativeErrorCode, entry.Length); }
                    catch (Exception ex) when (IsMetadataError(ex)) { metadata = Failed(13, entry.Length); }
                    catch { child?.Dispose(); throw; }
                }
                bool canEnumerate = entry.IsDirectory && (metadata.State &
                    (EntryState.ReparseSkipped | EntryState.CloudSkipped | EntryState.Denied | EntryState.Missing | EntryState.Changed | EntryState.IoError)) == 0;
                if (canEnumerate) metadata = metadata with { State = metadata.State | EntryState.NotEnumerated };
                SafeFileHandle? keep = null;
                if (canEnumerate && listable && child is not null && metadata.Identity is not null)
                {
                    if (Interlocked.Increment(ref queuedHandles) <= HandleBudget) { keep = child; child = null; }
                    else Interlocked.Decrement(ref queuedHandles);
                }
                child?.Dispose();
                children[i - start] = new(entry.Name, entry.IsDirectory, canEnumerate, metadata, keep);
            }
            return children;
        }
    }
}
