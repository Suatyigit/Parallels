using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace ParallelsApp
{
    public sealed class DownloadEngine
    {
        public const int StandardSegmentsPerFile = 8;
        public const int TurboSegmentsPerFile = 16;
        public const int DefaultMaxConcurrentFiles = 4;

        private const long MinSegmentBytes = 262144;         // 256 KB minimum initial chunk
        private const long MinDynamicSplitRemaining = 1048576; // 1 MB minimum remaining to split dynamically
        private const uint FSCTL_SET_SPARSE = 0x000900C4;
        private const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool DeviceIoControl(
            SafeFileHandle hDevice,
            uint dwIoControlCode,
            IntPtr lpInBuffer,
            uint nInBufferSize,
            IntPtr lpOutBuffer,
            uint nOutBufferSize,
            out uint lpBytesReturned,
            IntPtr lpOverlapped);

        private readonly List<DownloadItem> _items = new List<DownloadItem>();
        private readonly Dictionary<string, CancellationTokenSource> _activeTokens = new Dictionary<string, CancellationTokenSource>();
        private readonly Dictionary<string, SemaphoreSlim> _coordinatorSignals = new Dictionary<string, SemaphoreSlim>();
        private readonly object _sync = new object();
        private readonly SpeedLimiter _speedLimiter = new SpeedLimiter(0);
        private int _maxConcurrentFiles = DefaultMaxConcurrentFiles;
        private volatile int _segmentsPerFile = StandardSegmentsPerFile;

        public event Action<DownloadItem> ItemUpdated;

        public SpeedLimiter Limiter
        {
            get { return _speedLimiter; }
        }

        public int MaxConcurrentFiles
        {
            get { return _maxConcurrentFiles; }
            set { _maxConcurrentFiles = value < 1 ? 1 : (value > 16 ? 16 : value); }
        }

        public int SegmentsPerFile
        {
            get { return _segmentsPerFile; }
            set
            {
                int clean = value < 1 ? 1 : (value > 32 ? 32 : value);
                _segmentsPerFile = clean;
                SignalAllCoordinators();
            }
        }

        private void SignalAllCoordinators()
        {
            List<SemaphoreSlim> signals = new List<SemaphoreSlim>();
            List<DownloadItem> queuedItems = new List<DownloadItem>();

            lock (_sync)
            {
                foreach (KeyValuePair<string, SemaphoreSlim> kv in _coordinatorSignals)
                {
                    signals.Add(kv.Value);
                }
                for (int i = 0; i < _items.Count; i++)
                {
                    DownloadItem it = _items[i];
                    if ((it.Status == DownloadStatus.Queued || it.Status == DownloadStatus.Paused) &&
                        it.SupportsRanges && it.TotalBytes > 0 && it.DownloadedBytes == 0)
                    {
                        it.SegmentCount = ComputeOptimalSegmentCount(it.TotalBytes, it.SupportsRanges);
                        InitializeSegments(it);
                        queuedItems.Add(it);
                    }
                }
            }

            for (int i = 0; i < signals.Count; i++)
            {
                try { signals[i].Release(); } catch { }
            }
            for (int i = 0; i < queuedItems.Count; i++)
            {
                RaiseUpdated(queuedItems[i]);
            }
        }

        public List<DownloadItem> GetSnapshot()
        {
            lock (_sync)
            {
                return new List<DownloadItem>(_items);
            }
        }

        public static Task<ProbeResult> ProbeUrlAsync(string url, string referrer, string userAgent)
        {
            return Task.Run(delegate()
            {
                return ProbeUrlSync(url, referrer, userAgent);
            });
        }

        private static ProbeResult ProbeUrlSync(string url, string referrer, string userAgent)
        {
            ProbeResult probe = new ProbeResult();
            probe.OriginalUrl = url;
            probe.FinalUrl = url;

            HttpWebRequest req = null;
            HttpWebResponse resp = null;
            try
            {
                req = CreateWebRequest(url, referrer, userAgent);
                req.Method = "GET";
                req.Timeout = 10000;
                req.ReadWriteTimeout = 10000;
                req.AddRange(0, 0);

                resp = (HttpWebResponse)req.GetResponse();
                probe.FinalUrl = resp.ResponseUri != null ? resp.ResponseUri.AbsoluteUri : url;
                probe.ContentType = resp.ContentType ?? "";
                probe.SuggestedFileName = ExtractFileName(resp, probe.FinalUrl, url);

                if (resp.StatusCode == HttpStatusCode.PartialContent)
                {
                    probe.SupportsRanges = true;
                    long totalFromRange = ParseTotalFromContentRange(resp.Headers["Content-Range"]);
                    if (totalFromRange > 0)
                    {
                        probe.TotalBytes = totalFromRange;
                    }
                    else if (resp.ContentLength > 1)
                    {
                        probe.TotalBytes = resp.ContentLength;
                    }
                }
                else
                {
                    string acceptRanges = resp.Headers["Accept-Ranges"] ?? "";
                    probe.SupportsRanges = acceptRanges.IndexOf("bytes", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (resp.ContentLength >= 0)
                    {
                        probe.TotalBytes = resp.ContentLength;
                    }
                }

                probe.ProbeSucceeded = true;
                try { req.Abort(); } catch { }
                return probe;
            }
            catch (WebException wex)
            {
                HttpWebResponse errResp = wex.Response as HttpWebResponse;
                if (errResp != null)
                {
                    try { errResp.Close(); } catch { }
                }
            }
            catch (Exception ex)
            {
                probe.ErrorMessage = ex.Message;
            }
            finally
            {
                if (resp != null)
                {
                    try { resp.Close(); } catch { }
                }
            }

            HttpWebResponse headResp = null;
            try
            {
                HttpWebRequest headReq = CreateWebRequest(url, referrer, userAgent);
                headReq.Method = "HEAD";
                headReq.Timeout = 9000;
                headResp = (HttpWebResponse)headReq.GetResponse();

                probe.FinalUrl = headResp.ResponseUri != null ? headResp.ResponseUri.AbsoluteUri : url;
                probe.ContentType = headResp.ContentType ?? "";
                probe.SuggestedFileName = ExtractFileName(headResp, probe.FinalUrl, url);
                if (headResp.ContentLength >= 0)
                {
                    probe.TotalBytes = headResp.ContentLength;
                }
                string acceptRanges = headResp.Headers["Accept-Ranges"] ?? "";
                probe.SupportsRanges = acceptRanges.IndexOf("bytes", StringComparison.OrdinalIgnoreCase) >= 0 && probe.TotalBytes > 0;
                probe.ProbeSucceeded = true;
                return probe;
            }
            catch (Exception ex)
            {
                probe.ErrorMessage = ex.Message;
                if (string.IsNullOrEmpty(probe.SuggestedFileName))
                {
                    probe.SuggestedFileName = ExtractFileNameFromUrl(url);
                }
                return probe;
            }
            finally
            {
                if (headResp != null)
                {
                    try { headResp.Close(); } catch { }
                }
            }
        }

        public DownloadItem EnqueueDownload(
            string url,
            string finalUrl,
            string referrer,
            string tabUrl,
            string userAgent,
            string saveDirectory,
            string desiredFileName,
            long knownTotalBytes,
            bool supportsRanges)
        {
            if (!Directory.Exists(saveDirectory))
            {
                Directory.CreateDirectory(saveDirectory);
            }

            string uniqueFileName = FormatUtils.EnsureUniqueFileName(saveDirectory, desiredFileName);

            DownloadItem item = new DownloadItem();
            item.Url = url;
            item.FinalUrl = string.IsNullOrEmpty(finalUrl) ? url : finalUrl;
            item.ReferrerUrl = referrer ?? "";
            item.TabUrl = tabUrl ?? "";
            item.SourceHost = FormatUtils.ExtractHost(!string.IsNullOrEmpty(tabUrl) ? tabUrl : referrer);
            item.TargetHost = FormatUtils.ExtractHost(item.FinalUrl);
            item.UserAgent = string.IsNullOrEmpty(userAgent) ? DefaultUserAgent : userAgent;
            item.SaveDirectory = saveDirectory;
            item.FileName = uniqueFileName;
            item.TotalBytes = knownTotalBytes;
            item.SupportsRanges = supportsRanges && knownTotalBytes > 0;
            item.SegmentCount = ComputeOptimalSegmentCount(knownTotalBytes, item.SupportsRanges);
            item.Status = DownloadStatus.Queued;

            if (item.SupportsRanges && item.TotalBytes > 0)
            {
                InitializeSegments(item);
            }

            lock (_sync)
            {
                _items.Insert(0, item);
            }

            RaiseUpdated(item);
            ScheduleQueue();
            return item;
        }

        public void Pause(string id)
        {
            CancellationTokenSource cts = null;
            DownloadItem target = null;

            lock (_sync)
            {
                target = FindItemLocked(id);
                if (target == null) return;

                if (target.Status == DownloadStatus.Queued)
                {
                    target.Status = DownloadStatus.Paused;
                    target.SpeedBytesPerSec = 0;
                    target.ActiveChannelCount = 0;
                }
                else if (target.Status == DownloadStatus.Downloading || target.Status == DownloadStatus.Probing)
                {
                    target.Status = DownloadStatus.Paused;
                    target.SpeedBytesPerSec = 0;
                    target.ActiveChannelCount = 0;
                    if (_activeTokens.TryGetValue(id, out cts))
                    {
                        _activeTokens.Remove(id);
                    }
                }
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }

            if (target != null)
            {
                SaveStateSafe(target);
                RaiseUpdated(target);
            }
            ScheduleQueue();
        }

        public void Resume(string id)
        {
            DownloadItem target = null;
            lock (_sync)
            {
                target = FindItemLocked(id);
                if (target == null) return;
                if (target.Status == DownloadStatus.Paused || target.Status == DownloadStatus.Failed)
                {
                    target.ErrorMessage = "";
                    target.Status = DownloadStatus.Queued;
                }
            }

            if (target != null)
            {
                RaiseUpdated(target);
                ScheduleQueue();
            }
        }

        public void Cancel(string id, bool removeFromList)
        {
            CancellationTokenSource cts = null;
            DownloadItem target = null;

            lock (_sync)
            {
                target = FindItemLocked(id);
                if (target == null) return;

                if (_activeTokens.TryGetValue(id, out cts))
                {
                    _activeTokens.Remove(id);
                }

                target.Status = DownloadStatus.Canceled;
                target.SpeedBytesPerSec = 0;
                target.ActiveChannelCount = 0;

                if (removeFromList)
                {
                    _items.Remove(target);
                }
            }

            if (cts != null)
            {
                try { cts.Cancel(); } catch { }
            }

            if (target != null)
            {
                Task ignored = Task.Run(async delegate()
                {
                    await Task.Delay(250);
                    TryDeleteFile(target.PartFilePath);
                    TryDeleteFile(target.StateFilePath);
                });
                RaiseUpdated(target);
            }

            ScheduleQueue();
        }

        public void PauseAllForShutdown()
        {
            List<CancellationTokenSource> tokens = new List<CancellationTokenSource>();
            List<DownloadItem> activeItems = new List<DownloadItem>();

            lock (_sync)
            {
                foreach (DownloadItem item in _items)
                {
                    if (item.Status == DownloadStatus.Downloading || item.Status == DownloadStatus.Probing)
                    {
                        item.Status = DownloadStatus.Paused;
                        item.SpeedBytesPerSec = 0;
                        item.ActiveChannelCount = 0;
                        activeItems.Add(item);
                    }
                }
                foreach (KeyValuePair<string, CancellationTokenSource> kv in _activeTokens)
                {
                    tokens.Add(kv.Value);
                }
                _activeTokens.Clear();
            }

            for (int i = 0; i < tokens.Count; i++)
            {
                try { tokens[i].Cancel(); } catch { }
            }

            for (int i = 0; i < activeItems.Count; i++)
            {
                SaveStateSafe(activeItems[i]);
            }
        }

        private void ScheduleQueue()
        {
            List<Tuple<DownloadItem, CancellationTokenSource>> toStart = new List<Tuple<DownloadItem, CancellationTokenSource>>();

            lock (_sync)
            {
                int activeCount = _activeTokens.Count;
                for (int i = _items.Count - 1; i >= 0 && activeCount < _maxConcurrentFiles; i--)
                {
                    DownloadItem item = _items[i];
                    if (item.Status == DownloadStatus.Queued && !_activeTokens.ContainsKey(item.Id))
                    {
                        CancellationTokenSource cts = new CancellationTokenSource();
                        _activeTokens[item.Id] = cts;
                        item.Status = DownloadStatus.Probing;
                        activeCount++;
                        toStart.Add(Tuple.Create(item, cts));
                    }
                }
            }

            for (int i = 0; i < toStart.Count; i++)
            {
                DownloadItem item = toStart[i].Item1;
                CancellationTokenSource cts = toStart[i].Item2;
                Task ignored = Task.Run(delegate() { return RunDownloadTaskAsync(item, cts); });
            }
        }

        private async Task RunDownloadTaskAsync(DownloadItem item, CancellationTokenSource cts)
        {
            CancellationToken token = cts.Token;
            Stopwatch speedWatch = Stopwatch.StartNew();
            long lastBytes = item.DownloadedBytes;
            double lastSec = 0;

            Timer speedTimer = new Timer(delegate(object state)
            {
                if (item.Status != DownloadStatus.Downloading) return;
                double nowSec = speedWatch.Elapsed.TotalSeconds;
                double dt = nowSec - lastSec;
                if (dt >= 0.35)
                {
                    long curBytes = item.DownloadedBytes;
                    long delta = curBytes - lastBytes;
                    if (delta < 0) delta = 0;
                    double instSpeed = (double)delta / dt;
                    if (item.SpeedBytesPerSec <= 1.0)
                    {
                        item.SpeedBytesPerSec = instSpeed;
                    }
                    else
                    {
                        item.SpeedBytesPerSec = (item.SpeedBytesPerSec * 0.4) + (instSpeed * 0.6);
                    }
                    lastBytes = curBytes;
                    lastSec = nowSec;
                    SaveStateSafe(item);
                    RaiseUpdated(item);
                }
            }, null, 350, 350);

            try
            {
                RaiseUpdated(item);

                bool hasSegments;
                lock (item.SegmentLock)
                {
                    hasSegments = item.Segments != null && item.Segments.Count > 0;
                }

                if (item.TotalBytes <= 0 && !hasSegments)
                {
                    ProbeResult pr = await ProbeUrlAsync(item.Url, item.ReferrerUrl, item.UserAgent);
                    token.ThrowIfCancellationRequested();

                    if (pr.ProbeSucceeded)
                    {
                        if (!string.IsNullOrEmpty(pr.FinalUrl)) item.FinalUrl = pr.FinalUrl;
                        item.TotalBytes = pr.TotalBytes;
                        item.SupportsRanges = pr.SupportsRanges && pr.TotalBytes > 0;
                        item.SegmentCount = ComputeOptimalSegmentCount(item.TotalBytes, item.SupportsRanges);
                        if (item.SupportsRanges && item.TotalBytes > 0)
                        {
                            InitializeSegments(item);
                        }
                    }
                }
                else if (item.SupportsRanges && item.TotalBytes > 0 && item.DownloadedBytes == 0)
                {
                    // Refresh initial segment count to match latest 8 / 16 toggle before starting byte 0
                    int desiredCount = ComputeOptimalSegmentCount(item.TotalBytes, item.SupportsRanges);
                    if (desiredCount != item.SegmentCount)
                    {
                        item.SegmentCount = desiredCount;
                        InitializeSegments(item);
                    }
                }

                token.ThrowIfCancellationRequested();
                item.Status = DownloadStatus.Downloading;
                lastBytes = item.DownloadedBytes;
                lastSec = speedWatch.Elapsed.TotalSeconds;
                RaiseUpdated(item);

                int segTotal;
                lock (item.SegmentLock) { segTotal = item.Segments.Count; }

                if (item.SupportsRanges && item.TotalBytes > 0 && (segTotal > 1 || _segmentsPerFile > 1 && item.TotalBytes >= MinSegmentBytes * 2))
                {
                    await DownloadSegmentedDynamicAsync(item, token);
                }
                else
                {
                    await DownloadSingleStreamAsync(item, token);
                }

                token.ThrowIfCancellationRequested();

                item.Status = DownloadStatus.Verifying;
                item.SpeedBytesPerSec = 0;
                item.ActiveChannelCount = 0;
                RaiseUpdated(item);

                VerifyAndFinalizeFile(item);

                item.Status = DownloadStatus.Completed;
                item.SpeedBytesPerSec = 0;
                item.ActiveChannelCount = 0;
                RaiseUpdated(item);
            }
            catch (OperationCanceledException)
            {
                item.SpeedBytesPerSec = 0;
                item.ActiveChannelCount = 0;
                if (item.Status != DownloadStatus.Canceled)
                {
                    item.Status = DownloadStatus.Paused;
                    SaveStateSafe(item);
                }
                RaiseUpdated(item);
            }
            catch (Exception ex)
            {
                item.SpeedBytesPerSec = 0;
                item.ActiveChannelCount = 0;
                if (token.IsCancellationRequested)
                {
                    if (item.Status != DownloadStatus.Canceled)
                    {
                        item.Status = DownloadStatus.Paused;
                        SaveStateSafe(item);
                    }
                }
                else
                {
                    item.Status = DownloadStatus.Failed;
                    item.ErrorMessage = ex.Message;
                    SaveStateSafe(item);
                }
                RaiseUpdated(item);
            }
            finally
            {
                speedTimer.Dispose();
                lock (_sync)
                {
                    CancellationTokenSource existing;
                    if (_activeTokens.TryGetValue(item.Id, out existing) && existing == cts)
                    {
                        _activeTokens.Remove(item.Id);
                    }
                }
                cts.Dispose();
                ScheduleQueue();
            }
        }

        private async Task DownloadSegmentedDynamicAsync(DownloadItem item, CancellationToken token)
        {
            // Pre-allocate sparse .part file so NTFS does not stall zero-filling disk blocks
            using (FileStream preAlloc = new FileStream(item.PartFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.ReadWrite))
            {
                TryMarkFileSparse(preAlloc);
                if (preAlloc.Length != item.TotalBytes)
                {
                    preAlloc.SetLength(item.TotalBytes);
                }
            }

            // Reset IsActive flags on resume
            lock (item.SegmentLock)
            {
                if (item.Segments.Count == 0)
                {
                    item.SegmentCount = ComputeOptimalSegmentCount(item.TotalBytes, true);
                    InitializeSegments(item);
                }
                for (int i = 0; i < item.Segments.Count; i++)
                {
                    SegmentInfo s = item.Segments[i];
                    s.IsActive = false;
                    s.ReservedOffset = s.Start + s.Downloaded;
                    if (s.Downloaded >= s.Length)
                    {
                        s.Downloaded = s.Length;
                        s.IsCompleted = true;
                    }
                }
            }

            SemaphoreSlim wakeSignal = new SemaphoreSlim(1, int.MaxValue);
            lock (_sync)
            {
                _coordinatorSignals[item.Id] = wakeSignal;
            }

            List<Task> runningTasks = new List<Task>();
            Exception fatalError = null;

            try
            {
                while (true)
                {
                    token.ThrowIfCancellationRequested();

                    if (fatalError != null)
                    {
                        throw fatalError;
                    }

                    int desiredChannels = ComputeOptimalSegmentCount(item.TotalBytes, true);
                    bool allCompleted = false;

                    lock (item.SegmentLock)
                    {
                        int activeCount = CountActiveSegmentsLocked(item);

                        while (activeCount < desiredChannels)
                        {
                            SegmentInfo nextSeg = FindIdleUnfinishedSegmentLocked(item);
                            if (nextSeg == null)
                            {
                                nextSeg = TrySplitLargestSegmentLocked(item);
                            }
                            if (nextSeg == null)
                            {
                                break;
                            }

                            nextSeg.IsActive = true;
                            nextSeg.ReservedOffset = nextSeg.Start + nextSeg.Downloaded;
                            activeCount++;

                            SegmentInfo capturedSeg = nextSeg;
                            Task workerTask = Task.Run(async delegate()
                            {
                                try
                                {
                                    await DownloadSingleSegmentWithRetryAsync(item, capturedSeg, token);
                                }
                                catch (OperationCanceledException)
                                {
                                }
                                catch (Exception ex)
                                {
                                    Interlocked.CompareExchange(ref fatalError, ex, null);
                                }
                                finally
                                {
                                    lock (item.SegmentLock)
                                    {
                                        capturedSeg.IsActive = false;
                                        item.ActiveChannelCount = CountActiveSegmentsLocked(item);
                                    }
                                    try { wakeSignal.Release(); } catch { }
                                }
                            }, token);

                            runningTasks.Add(workerTask);
                        }

                        item.ActiveChannelCount = activeCount;
                        item.SegmentCount = desiredChannels;
                        allCompleted = AreAllSegmentsCompletedLocked(item) && activeCount == 0;
                    }

                    if (allCompleted)
                    {
                        break;
                    }

                    if (fatalError != null)
                    {
                        throw fatalError;
                    }

                    await wakeSignal.WaitAsync(500, token);
                }

                await Task.WhenAll(runningTasks.ToArray());
                if (fatalError != null)
                {
                    throw fatalError;
                }
            }
            finally
            {
                lock (_sync)
                {
                    _coordinatorSignals.Remove(item.Id);
                }
                item.ActiveChannelCount = 0;
            }
        }

        private static int CountActiveSegmentsLocked(DownloadItem item)
        {
            int c = 0;
            for (int i = 0; i < item.Segments.Count; i++)
            {
                if (item.Segments[i].IsActive) c++;
            }
            return c;
        }

        private static bool AreAllSegmentsCompletedLocked(DownloadItem item)
        {
            for (int i = 0; i < item.Segments.Count; i++)
            {
                SegmentInfo s = item.Segments[i];
                if (!s.IsCompleted || s.Downloaded < s.Length) return false;
            }
            return true;
        }

        private static SegmentInfo FindIdleUnfinishedSegmentLocked(DownloadItem item)
        {
            for (int i = 0; i < item.Segments.Count; i++)
            {
                SegmentInfo s = item.Segments[i];
                if (!s.IsActive && !s.IsCompleted && s.Downloaded < s.Length)
                {
                    return s;
                }
            }
            return null;
        }

        private static SegmentInfo TrySplitLargestSegmentLocked(DownloadItem item)
        {
            SegmentInfo victim = null;
            long bestRemaining = 0;

            for (int i = 0; i < item.Segments.Count; i++)
            {
                SegmentInfo s = item.Segments[i];
                if (s.IsCompleted) continue;

                long safeFloor = Math.Max(s.Start + s.Downloaded, s.ReservedOffset);
                long rem = (s.End - safeFloor) + 1;
                if (rem >= MinDynamicSplitRemaining && rem > bestRemaining)
                {
                    bestRemaining = rem;
                    victim = s;
                }
            }

            if (victim == null) return null;

            long floor = Math.Max(victim.Start + victim.Downloaded, victim.ReservedOffset);
            long remaining = (victim.End - floor) + 1;
            if (remaining < MinDynamicSplitRemaining) return null;

            long splitPoint = floor + (remaining / 2);
            long oldEnd = victim.End;
            victim.End = splitPoint - 1;

            SegmentInfo stolen = new SegmentInfo();
            stolen.Index = item.Segments.Count;
            stolen.Start = splitPoint;
            stolen.End = oldEnd;
            stolen.Downloaded = 0;
            stolen.ReservedOffset = splitPoint;
            stolen.IsActive = false;
            stolen.IsCompleted = false;

            item.Segments.Add(stolen);
            return stolen;
        }

        private static void TryMarkFileSparse(FileStream fs)
        {
            try
            {
                uint returned;
                DeviceIoControl(fs.SafeFileHandle, FSCTL_SET_SPARSE, IntPtr.Zero, 0, IntPtr.Zero, 0, out returned, IntPtr.Zero);
            }
            catch
            {
            }
        }

        private async Task DownloadSingleSegmentWithRetryAsync(DownloadItem item, SegmentInfo seg, CancellationToken token)
        {
            int maxRetries = 4;
            int attempt = 0;

            while (true)
            {
                token.ThrowIfCancellationRequested();

                bool done;
                lock (item.SegmentLock)
                {
                    done = seg.Downloaded >= seg.Length;
                    if (done)
                    {
                        seg.Downloaded = seg.Length;
                        seg.IsCompleted = true;
                    }
                }
                if (done) return;

                int backoffMs = 0;
                try
                {
                    await DownloadSegmentOnceAsync(item, seg, token);
                    lock (item.SegmentLock)
                    {
                        if (seg.Downloaded >= seg.Length)
                        {
                            seg.Downloaded = seg.Length;
                            seg.IsCompleted = true;
                            return;
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    lock (item.SegmentLock)
                    {
                        if (seg.Downloaded >= seg.Length)
                        {
                            seg.Downloaded = seg.Length;
                            seg.IsCompleted = true;
                            return;
                        }
                    }
                    attempt++;
                    if (attempt > maxRetries || token.IsCancellationRequested)
                    {
                        throw;
                    }
                    backoffMs = 600 * attempt;
                }

                if (backoffMs > 0)
                {
                    await Task.Delay(backoffMs, token);
                }
            }
        }

        private async Task DownloadSegmentOnceAsync(DownloadItem item, SegmentInfo seg, CancellationToken token)
        {
            long currentStart;
            long targetEnd;
            lock (item.SegmentLock)
            {
                currentStart = seg.Start + seg.Downloaded;
                targetEnd = seg.End;
                if (currentStart > targetEnd)
                {
                    seg.Downloaded = seg.Length;
                    seg.IsCompleted = true;
                    return;
                }
                seg.ReservedOffset = currentStart;
            }

            string requestUrl = !string.IsNullOrEmpty(item.FinalUrl) ? item.FinalUrl : item.Url;
            HttpWebRequest req = CreateWebRequest(requestUrl, item.ReferrerUrl, item.UserAgent);
            req.AddRange(currentStart, targetEnd);

            bool stoppedByDynamicSplit = false;

            using (token.Register(delegate() { try { req.Abort(); } catch { } }))
            using (HttpWebResponse resp = (HttpWebResponse)await req.GetResponseAsync())
            {
                if (resp.StatusCode != HttpStatusCode.PartialContent)
                {
                    throw new InvalidOperationException(
                        string.Format("Sunucu parça isteğini reddetti (HTTP {0}). Veri bozulmasını önlemek için parça durduruldu.", (int)resp.StatusCode));
                }

                using (Stream netStream = resp.GetResponseStream())
                using (FileStream fileStream = new FileStream(item.PartFilePath, FileMode.Open, FileAccess.Write, FileShare.ReadWrite, 262144))
                {
                    fileStream.Seek(currentStart, SeekOrigin.Begin);
                    byte[] buffer = new byte[65536];

                    while (true)
                    {
                        token.ThrowIfCancellationRequested();

                        long maxAllowedNow;
                        lock (item.SegmentLock)
                        {
                            long pos = seg.Start + seg.Downloaded;
                            maxAllowedNow = (seg.End - pos) + 1;
                        }

                        if (maxAllowedNow <= 0)
                        {
                            stoppedByDynamicSplit = true;
                            break;
                        }

                        int toRead = (int)Math.Min((long)buffer.Length, maxAllowedNow);
                        int read = await netStream.ReadAsync(buffer, 0, toRead, token);
                        if (read <= 0) break;

                        // Re-check seg.End under lock in case another worker dynamically split this segment during ReadAsync!
                        int toWrite = 0;
                        lock (item.SegmentLock)
                        {
                            long pos = seg.Start + seg.Downloaded;
                            long rem = (seg.End - pos) + 1;
                            if (rem > 0)
                            {
                                toWrite = (int)Math.Min((long)read, rem);
                                seg.ReservedOffset = pos + toWrite;
                            }
                            else
                            {
                                stoppedByDynamicSplit = true;
                            }
                        }

                        if (toWrite <= 0)
                        {
                            stoppedByDynamicSplit = true;
                            break;
                        }

                        await _speedLimiter.ThrottleAsync(toWrite, token);

                        fileStream.Write(buffer, 0, toWrite);

                        bool reachedCurrentEnd = false;
                        lock (item.SegmentLock)
                        {
                            seg.Downloaded += toWrite;
                            if (seg.Start + seg.Downloaded > seg.End)
                            {
                                seg.IsCompleted = true;
                                reachedCurrentEnd = true;
                            }
                        }

                        if (toWrite < read || reachedCurrentEnd)
                        {
                            stoppedByDynamicSplit = true;
                            break;
                        }
                    }

                    fileStream.Flush();
                }

                if (stoppedByDynamicSplit)
                {
                    try { req.Abort(); } catch { }
                }
            }

            lock (item.SegmentLock)
            {
                if (seg.Downloaded >= seg.Length)
                {
                    seg.Downloaded = seg.Length;
                    seg.IsCompleted = true;
                    return;
                }
            }

            throw new IOException("Parça bağlantısı erken kapandı, kaldığı yerden devam edilecek.");
        }

        private async Task DownloadSingleStreamAsync(DownloadItem item, CancellationToken token)
        {
            item.SegmentCount = 1;
            item.ActiveChannelCount = 1;

            SegmentInfo seg;
            lock (item.SegmentLock)
            {
                if (item.Segments.Count != 1)
                {
                    item.Segments.Clear();
                    SegmentInfo single = new SegmentInfo();
                    single.Index = 0;
                    single.Start = 0;
                    single.End = item.TotalBytes > 0 ? item.TotalBytes - 1 : -1;
                    single.Downloaded = 0;
                    item.Segments.Add(single);
                }
                seg = item.Segments[0];
            }

            long existingOffset = 0;
            if (File.Exists(item.PartFilePath))
            {
                existingOffset = new FileInfo(item.PartFilePath).Length;
            }

            string requestUrl = !string.IsNullOrEmpty(item.FinalUrl) ? item.FinalUrl : item.Url;
            HttpWebRequest req = CreateWebRequest(requestUrl, item.ReferrerUrl, item.UserAgent);
            if (existingOffset > 0 && item.SupportsRanges)
            {
                req.AddRange(existingOffset);
            }

            using (token.Register(delegate() { try { req.Abort(); } catch { } }))
            using (HttpWebResponse resp = (HttpWebResponse)await req.GetResponseAsync())
            {
                bool append = (existingOffset > 0 && resp.StatusCode == HttpStatusCode.PartialContent);
                lock (item.SegmentLock)
                {
                    if (!append)
                    {
                        existingOffset = 0;
                        seg.Downloaded = 0;
                        item.SingleStreamDownloaded = 0;
                        if (resp.ContentLength > 0)
                        {
                            item.TotalBytes = resp.ContentLength;
                            seg.End = item.TotalBytes - 1;
                        }
                    }
                    else
                    {
                        seg.Downloaded = existingOffset;
                        item.SingleStreamDownloaded = existingOffset;
                    }
                }

                FileMode mode = append ? FileMode.Append : FileMode.Create;
                using (Stream netStream = resp.GetResponseStream())
                using (FileStream fs = new FileStream(item.PartFilePath, mode, FileAccess.Write, FileShare.Read, 262144))
                {
                    byte[] buffer = new byte[65536];
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int read = await netStream.ReadAsync(buffer, 0, buffer.Length, token);
                        if (read <= 0) break;

                        await _speedLimiter.ThrottleAsync(read, token);

                        fs.Write(buffer, 0, read);
                        lock (item.SegmentLock)
                        {
                            seg.Downloaded += read;
                            item.SingleStreamDownloaded = seg.Downloaded;
                        }
                    }
                    fs.Flush();
                }
            }

            if (item.TotalBytes > 0 && seg.Downloaded != item.TotalBytes)
            {
                throw new IOException(
                    string.Format("İndirilen boyut ({0}) beklenen dosya boyutu ({1}) ile eşleşmiyor.",
                    seg.Downloaded, item.TotalBytes));
            }

            lock (item.SegmentLock)
            {
                if (item.TotalBytes <= 0)
                {
                    item.TotalBytes = seg.Downloaded;
                    seg.End = seg.Downloaded > 0 ? seg.Downloaded - 1 : 0;
                }
                seg.IsCompleted = true;
            }
        }

        private static void VerifyAndFinalizeFile(DownloadItem item)
        {
            if (!File.Exists(item.PartFilePath))
            {
                throw new FileNotFoundException("Geçici indirme dosyası bulunamadı.");
            }

            FileInfo fi = new FileInfo(item.PartFilePath);
            if (item.TotalBytes > 0)
            {
                if (fi.Length != item.TotalBytes)
                {
                    throw new IOException(string.Format(
                        "Dosya bütünlük doğrulaması başarısız! Beklenen: {0} bayt, Diskteki: {1} bayt.",
                        item.TotalBytes, fi.Length));
                }

                List<SegmentInfo> segs = item.GetSegmentsSnapshot();
                if (segs.Count > 1)
                {
                    // Sort segments by Start offset and verify contiguous [0 .. TotalBytes-1] coverage with zero gaps/overlaps
                    segs.Sort(delegate(SegmentInfo a, SegmentInfo b) { return a.Start.CompareTo(b.Start); });
                    long expectedOffset = 0;
                    for (int i = 0; i < segs.Count; i++)
                    {
                        SegmentInfo s = segs[i];
                        if (!s.IsCompleted || s.Downloaded != s.Length)
                        {
                            throw new IOException(string.Format("Parça #{0} eksik tamamlandı.", i + 1));
                        }
                        if (s.Start != expectedOffset)
                        {
                            throw new IOException("Parça sınırlarında boşluk veya çakışma algılandı.");
                        }
                        expectedOffset = s.End + 1;
                    }
                    if (expectedOffset != item.TotalBytes)
                    {
                        throw new IOException("Parça toplamları dosya boyutu ile uyuşmuyor.");
                    }
                }
            }

            string finalPath = item.TargetFilePath;
            if (File.Exists(finalPath))
            {
                item.FileName = FormatUtils.EnsureUniqueFileName(item.SaveDirectory, item.FileName);
                finalPath = item.TargetFilePath;
            }

            File.Move(item.PartFilePath, finalPath);
            TryDeleteFile(item.StateFilePath);
        }

        private int ComputeOptimalSegmentCount(long totalBytes, bool supportsRanges)
        {
            if (!supportsRanges || totalBytes <= 0) return 1;
            if (totalBytes < MinSegmentBytes * 2) return 1;

            int desired = _segmentsPerFile;
            long maxBySize = totalBytes / MinSegmentBytes;
            if (maxBySize < 1) maxBySize = 1;
            if (maxBySize < desired) return (int)maxBySize;
            return desired;
        }

        private static void InitializeSegments(DownloadItem item)
        {
            lock (item.SegmentLock)
            {
                item.Segments.Clear();
                int count = item.SegmentCount;
                if (count < 1) count = 1;

                long baseChunk = item.TotalBytes / count;
                long offset = 0;
                for (int i = 0; i < count; i++)
                {
                    SegmentInfo seg = new SegmentInfo();
                    seg.Index = i;
                    seg.Start = offset;
                    seg.End = (i == count - 1) ? (item.TotalBytes - 1) : (offset + baseChunk - 1);
                    seg.Downloaded = 0;
                    seg.ReservedOffset = offset;
                    seg.IsActive = false;
                    seg.IsCompleted = false;
                    item.Segments.Add(seg);
                    offset = seg.End + 1;
                }
            }
        }

        private static HttpWebRequest CreateWebRequest(string url, string referrer, string userAgent)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.Proxy = null;
            req.AllowAutoRedirect = true;
            req.MaximumAutomaticRedirections = 12;
            req.AutomaticDecompression = DecompressionMethods.None;
            req.UserAgent = string.IsNullOrEmpty(userAgent) ? DefaultUserAgent : userAgent;
            req.Accept = "*/*";
            req.KeepAlive = true;
            req.Timeout = 20000;
            req.ReadWriteTimeout = 25000;

            if (req.ServicePoint != null)
            {
                req.ServicePoint.UseNagleAlgorithm = false;
                req.ServicePoint.Expect100Continue = false;
                req.ServicePoint.ReceiveBufferSize = 262144;
                if (req.ServicePoint.ConnectionLimit < 256)
                {
                    req.ServicePoint.ConnectionLimit = 256;
                }
            }

            if (!string.IsNullOrWhiteSpace(referrer))
            {
                try { req.Referer = referrer; } catch { }
            }
            return req;
        }

        private static long ParseTotalFromContentRange(string contentRange)
        {
            if (string.IsNullOrEmpty(contentRange)) return -1;
            int slash = contentRange.LastIndexOf('/');
            if (slash >= 0 && slash < contentRange.Length - 1)
            {
                string totalPart = contentRange.Substring(slash + 1).Trim();
                long val;
                if (long.TryParse(totalPart, NumberStyles.Integer, CultureInfo.InvariantCulture, out val))
                {
                    return val;
                }
            }
            return -1;
        }

        private static string ExtractFileName(HttpWebResponse resp, string finalUrl, string originalUrl)
        {
            string cd = resp.Headers["Content-Disposition"];
            if (!string.IsNullOrEmpty(cd))
            {
                Match utf8Match = Regex.Match(cd, @"filename\*\s*=\s*UTF-8''([^;\r\n]+)", RegexOptions.IgnoreCase);
                if (utf8Match.Success)
                {
                    string raw = utf8Match.Groups[1].Value.Trim().Trim('"');
                    return FormatUtils.SanitizeFileName(raw);
                }

                Match stdMatch = Regex.Match(cd, @"filename\s*=\s*""?([^"";\r\n]+)""?", RegexOptions.IgnoreCase);
                if (stdMatch.Success)
                {
                    string raw = stdMatch.Groups[1].Value.Trim();
                    return FormatUtils.SanitizeFileName(raw);
                }
            }

            string fromFinal = ExtractFileNameFromUrl(finalUrl);
            if (!string.IsNullOrEmpty(fromFinal) && fromFinal.IndexOf('.') > 0)
            {
                return fromFinal;
            }

            return ExtractFileNameFromUrl(originalUrl);
        }

        public static string ExtractFileNameFromUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "indirilen_dosya";
            Uri uri;
            if (Uri.TryCreate(url, UriKind.Absolute, out uri))
            {
                string path = uri.AbsolutePath;
                if (!string.IsNullOrEmpty(path) && path != "/")
                {
                    string seg = Path.GetFileName(path.TrimEnd('/'));
                    if (!string.IsNullOrEmpty(seg))
                    {
                        return FormatUtils.SanitizeFileName(seg);
                    }
                }
            }
            return FormatUtils.SanitizeFileName(url);
        }

        private DownloadItem FindItemLocked(string id)
        {
            for (int i = 0; i < _items.Count; i++)
            {
                if (_items[i].Id == id) return _items[i];
            }
            return null;
        }

        private static void SaveStateSafe(DownloadItem item)
        {
            try
            {
                JavaScriptSerializer ser = new JavaScriptSerializer();
                Dictionary<string, object> state = new Dictionary<string, object>();
                state["id"] = item.Id;
                state["url"] = item.Url;
                state["finalUrl"] = item.FinalUrl;
                state["fileName"] = item.FileName;
                state["totalBytes"] = item.TotalBytes;
                state["downloadedBytes"] = item.DownloadedBytes;
                state["status"] = item.Status.ToString();

                List<SegmentInfo> snap = item.GetSegmentsSnapshot();
                List<Dictionary<string, object>> segList = new List<Dictionary<string, object>>(snap.Count);
                for (int i = 0; i < snap.Count; i++)
                {
                    SegmentInfo s = snap[i];
                    Dictionary<string, object> sd = new Dictionary<string, object>();
                    sd["i"] = s.Index;
                    sd["s"] = s.Start;
                    sd["e"] = s.End;
                    sd["d"] = s.Downloaded;
                    sd["c"] = s.IsCompleted;
                    segList.Add(sd);
                }
                state["segments"] = segList;
                File.WriteAllText(item.StateFilePath, ser.Serialize(state), Encoding.UTF8);
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private void RaiseUpdated(DownloadItem item)
        {
            Action<DownloadItem> handler = ItemUpdated;
            if (handler != null)
            {
                try { handler(item); } catch { }
            }
        }
    }
}
