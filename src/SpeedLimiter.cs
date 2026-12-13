using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace ParallelsApp
{
    public sealed class SpeedLimiter
    {
        private readonly object _lock = new object();
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private long _limitBytesPerSec;
        private double _availableTokens;
        private double _lastTimestampSec;
        private static readonly Task CompletedTask = Task.FromResult(0);

        public SpeedLimiter(long initialLimitBytesPerSec)
        {
            _limitBytesPerSec = initialLimitBytesPerSec < 0 ? 0 : initialLimitBytesPerSec;
            _availableTokens = 0;
            _lastTimestampSec = _watch.Elapsed.TotalSeconds;
        }

        public long LimitBytesPerSecond
        {
            get { return Interlocked.Read(ref _limitBytesPerSec); }
            set
            {
                long clean = value < 0 ? 0 : value;
                lock (_lock)
                {
                    Interlocked.Exchange(ref _limitBytesPerSec, clean);
                    _availableTokens = clean > 0 ? Math.Min(_availableTokens, (double)clean * 0.25) : 0;
                    _lastTimestampSec = _watch.Elapsed.TotalSeconds;
                }
            }
        }

        public Task ThrottleAsync(int byteCount, CancellationToken token)
        {
            long limit = Interlocked.Read(ref _limitBytesPerSec);
            if (limit <= 0 || byteCount <= 0)
            {
                return CompletedTask;
            }

            int delayMs = 0;
            lock (_lock)
            {
                limit = _limitBytesPerSec;
                if (limit <= 0) return CompletedTask;

                double now = _watch.Elapsed.TotalSeconds;
                double elapsed = now - _lastTimestampSec;
                if (elapsed > 0)
                {
                    _availableTokens += elapsed * (double)limit;
                    double maxBurst = Math.Max((double)limit * 0.35, 32768.0);
                    if (_availableTokens > maxBurst)
                    {
                        _availableTokens = maxBurst;
                    }
                    _lastTimestampSec = now;
                }

                _availableTokens -= byteCount;
                if (_availableTokens < 0)
                {
                    double waitSec = (-_availableTokens) / (double)limit;
                    delayMs = (int)Math.Ceiling(waitSec * 1000.0);
                    if (delayMs > 2000) delayMs = 2000;
                }
            }

            if (delayMs > 0)
            {
                return Task.Delay(delayMs, token);
            }
            return CompletedTask;
        }
    }
}
