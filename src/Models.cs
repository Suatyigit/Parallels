using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace ParallelsApp
{
    public enum DownloadStatus
    {
        Queued,
        Probing,
        Downloading,
        Paused,
        Verifying,
        Completed,
        Failed,
        Canceled
    }

    public enum GuardLevel
    {
        Safe,
        Notice,
        Warning
    }

    public sealed class SegmentInfo
    {
        public int Index { get; set; }
        public long Start { get; set; }
        public long End { get; set; }
        public long Downloaded { get; set; }
        public long ReservedOffset { get; set; }
        public bool IsActive { get; set; }
        public bool IsCompleted { get; set; }

        public long Length
        {
            get
            {
                if (End < 0 || End < Start) return -1;
                return (End - Start) + 1;
            }
        }

        public double ProgressRatio
        {
            get
            {
                long len = Length;
                if (len <= 0) return IsCompleted ? 1.0 : 0.0;
                double ratio = (double)Downloaded / (double)len;
                if (ratio < 0.0) return 0.0;
                if (ratio > 1.0) return 1.0;
                return ratio;
            }
        }

        public SegmentInfo CloneSnapshot()
        {
            SegmentInfo copy = new SegmentInfo();
            copy.Index = Index;
            copy.Start = Start;
            copy.End = End;
            copy.Downloaded = Downloaded;
            copy.ReservedOffset = ReservedOffset;
            copy.IsActive = IsActive;
            copy.IsCompleted = IsCompleted;
            return copy;
        }
    }

    public sealed class CapturePayload
    {
        public string url { get; set; }
        public string finalUrl { get; set; }
        public string referrer { get; set; }
        public string tabUrl { get; set; }
        public string filename { get; set; }
        public string mime { get; set; }
        public string userAgent { get; set; }
        public long fileSize { get; set; }
    }

    public sealed class ProbeResult
    {
        public string OriginalUrl { get; set; }
        public string FinalUrl { get; set; }
        public string SuggestedFileName { get; set; }
        public string ContentType { get; set; }
        public long TotalBytes { get; set; }
        public bool SupportsRanges { get; set; }
        public bool ProbeSucceeded { get; set; }
        public string ErrorMessage { get; set; }

        public ProbeResult()
        {
            TotalBytes = -1;
        }
    }

    public sealed class GuardCheckResult
    {
        public GuardLevel Level { get; set; }
        public string SourceHost { get; set; }
        public string TargetHost { get; set; }
        public string Title { get; set; }
        public string Message { get; set; }
    }

    public sealed class DownloadItem
    {
        public readonly object SegmentLock = new object();

        public string Id { get; set; }
        public string Url { get; set; }
        public string FinalUrl { get; set; }
        public string ReferrerUrl { get; set; }
        public string TabUrl { get; set; }
        public string SourceHost { get; set; }
        public string TargetHost { get; set; }
        public string UserAgent { get; set; }
        public string FileName { get; set; }
        public string SaveDirectory { get; set; }
        public long TotalBytes { get; set; }
        public long SingleStreamDownloaded { get; set; }
        public bool SupportsRanges { get; set; }
        public int SegmentCount { get; set; }
        public int ActiveChannelCount { get; set; }
        public List<SegmentInfo> Segments { get; set; }
        public DownloadStatus Status { get; set; }
        public string ErrorMessage { get; set; }
        public double SpeedBytesPerSec { get; set; }
        public DateTime CreatedAt { get; set; }

        public DownloadItem()
        {
            Id = Guid.NewGuid().ToString("N");
            Segments = new List<SegmentInfo>();
            TotalBytes = -1;
            SegmentCount = 8;
            ActiveChannelCount = 0;
            Status = DownloadStatus.Queued;
            CreatedAt = DateTime.Now;
            ErrorMessage = "";
        }

        public List<SegmentInfo> GetSegmentsSnapshot()
        {
            lock (SegmentLock)
            {
                List<SegmentInfo> list = new List<SegmentInfo>(Segments.Count);
                for (int i = 0; i < Segments.Count; i++)
                {
                    list.Add(Segments[i].CloneSnapshot());
                }
                return list;
            }
        }

        public string TargetFilePath
        {
            get { return Path.Combine(SaveDirectory ?? "", FileName ?? "indirilen_dosya"); }
        }

        public string PartFilePath
        {
            get { return TargetFilePath + ".parallels.part"; }
        }

        public string StateFilePath
        {
            get { return TargetFilePath + ".parallels.state"; }
        }

        public long DownloadedBytes
        {
            get
            {
                lock (SegmentLock)
                {
                    if (Segments != null && Segments.Count > 0)
                    {
                        long sum = 0;
                        for (int i = 0; i < Segments.Count; i++)
                        {
                            sum += Segments[i].Downloaded;
                        }
                        return sum;
                    }
                    return SingleStreamDownloaded;
                }
            }
        }

        public double ProgressPercent
        {
            get
            {
                if (Status == DownloadStatus.Completed) return 100.0;
                if (TotalBytes <= 0) return 0.0;
                double pct = ((double)DownloadedBytes / (double)TotalBytes) * 100.0;
                if (pct < 0.0) return 0.0;
                if (pct > 100.0) return 100.0;
                return pct;
            }
        }

        public double EtaSeconds
        {
            get
            {
                if (TotalBytes <= 0 || SpeedBytesPerSec <= 100) return -1;
                long rem = TotalBytes - DownloadedBytes;
                if (rem <= 0) return 0;
                return (double)rem / SpeedBytesPerSec;
            }
        }
    }

    public static class KnownFolders
    {
        private static readonly Guid DownloadsFolderGuid = new Guid("374DE290-123F-4565-9164-39C4925E467B");

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid rfid, uint dwFlags, IntPtr hToken, out IntPtr pszPath);

        public static string GetWindowsDownloadsPath()
        {
            IntPtr outPath = IntPtr.Zero;
            try
            {
                int hr = SHGetKnownFolderPath(DownloadsFolderGuid, 0, IntPtr.Zero, out outPath);
                if (hr >= 0 && outPath != IntPtr.Zero)
                {
                    string path = Marshal.PtrToStringUni(outPath);
                    if (!string.IsNullOrEmpty(path) && Directory.Exists(path))
                    {
                        return path;
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (outPath != IntPtr.Zero)
                {
                    Marshal.FreeCoTaskMem(outPath);
                }
            }

            string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            string fallback = Path.Combine(userProfile, "Downloads");
            if (!Directory.Exists(fallback))
            {
                try { Directory.CreateDirectory(fallback); } catch { }
            }
            return fallback;
        }
    }

    public static class FormatUtils
    {
        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) return "Bilinmiyor";
            if (bytes == 0) return "0 B";
            string[] units = new string[] { "B", "KB", "MB", "GB", "TB" };
            double val = (double)bytes;
            int idx = 0;
            while (val >= 1024.0 && idx < units.Length - 1)
            {
                val /= 1024.0;
                idx++;
            }
            if (idx == 0) return string.Format("{0} B", bytes);
            return string.Format("{0:0.##} {1}", val, units[idx]);
        }

        public static string FormatSpeed(double bytesPerSec)
        {
            if (bytesPerSec <= 0.5) return "0 KB/sn";
            if (bytesPerSec < 1024.0 * 1024.0)
            {
                return string.Format("{0:0.#} KB/sn", bytesPerSec / 1024.0);
            }
            return string.Format("{0:0.##} MB/sn", bytesPerSec / (1024.0 * 1024.0));
        }

        public static string FormatEta(double seconds)
        {
            if (seconds < 0 || double.IsInfinity(seconds) || double.IsNaN(seconds)) return "--";
            int totalSec = (int)Math.Ceiling(seconds);
            if (totalSec <= 0) return "0 sn";
            if (totalSec < 60) return string.Format("{0} sn", totalSec);
            int mins = totalSec / 60;
            int secs = totalSec % 60;
            if (mins < 60) return string.Format("{0} dk {1} sn", mins, secs);
            int hours = mins / 60;
            mins = mins % 60;
            return string.Format("{0} sa {1} dk", hours, mins);
        }

        public static string SanitizeFileName(string rawName)
        {
            if (string.IsNullOrWhiteSpace(rawName))
            {
                return "indirilen_dosya_" + DateTime.Now.ToString("HHmmss");
            }

            string name = rawName.Trim();
            try
            {
                name = Uri.UnescapeDataString(name);
            }
            catch
            {
            }

            int slash = Math.Max(name.LastIndexOf('/'), name.LastIndexOf('\\'));
            if (slash >= 0 && slash < name.Length - 1)
            {
                name = name.Substring(slash + 1);
            }

            int q = name.IndexOf('?');
            if (q > 0) name = name.Substring(0, q);
            int h = name.IndexOf('#');
            if (h > 0) name = name.Substring(0, h);

            char[] invalid = Path.GetInvalidFileNameChars();
            StringBuilder sb = new StringBuilder(name.Length);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                bool bad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (c == invalid[j])
                    {
                        bad = true;
                        break;
                    }
                }
                sb.Append(bad ? '_' : c);
            }

            string clean = sb.ToString().Trim().TrimEnd('.', ' ');
            if (string.IsNullOrEmpty(clean))
            {
                return "indirilen_dosya_" + DateTime.Now.ToString("HHmmss");
            }
            if (clean.Length > 180)
            {
                string ext = Path.GetExtension(clean);
                string stem = Path.GetFileNameWithoutExtension(clean);
                if (stem.Length > 150) stem = stem.Substring(0, 150);
                clean = stem + ext;
            }
            return clean;
        }

        public static string EnsureUniqueFileName(string directory, string desiredFileName)
        {
            string safe = SanitizeFileName(desiredFileName);
            if (string.IsNullOrEmpty(directory)) return safe;

            string candidate = safe;
            string stem = Path.GetFileNameWithoutExtension(safe);
            string ext = Path.GetExtension(safe);
            int counter = 1;

            while (File.Exists(Path.Combine(directory, candidate)) ||
                   File.Exists(Path.Combine(directory, candidate + ".parallels.part")))
            {
                candidate = string.Format("{0} ({1}){2}", stem, counter, ext);
                counter++;
            }

            return candidate;
        }

        public static string ExtractHost(string url)
        {
            if (string.IsNullOrWhiteSpace(url)) return "";
            Uri uri;
            if (Uri.TryCreate(url.Trim(), UriKind.Absolute, out uri))
            {
                return (uri.Host ?? "").ToLowerInvariant();
            }
            return "";
        }
    }
}
