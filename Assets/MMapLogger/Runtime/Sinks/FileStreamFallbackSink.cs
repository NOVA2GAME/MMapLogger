using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Nova.MLog
{
    /// <summary>
    /// MMap 降级保护 Sink：当目标平台或受限环境无法创建 MemoryMappedFile 时自动回退为异步 FileStream 滚动落盘。
    /// </summary>
    internal sealed unsafe class FileStreamFallbackSink : ILogSink
    {
        private readonly object _queueLock = new object();
        private readonly object _ioLock = new object();
        private readonly Queue<byte[]> _queue = new Queue<byte[]>(256);
        private readonly AutoResetEvent _signal = new AutoResetEvent(false);
        private readonly string _logDirectory;
        private readonly string _sessionPrefix;
        private readonly IInstanceSlot _instanceSlot;
        private readonly Thread _workerThread;

        private FileStream _logStream;
        private string _currentLogPath = string.Empty;
        private long _currentLogBytes;
        private int _partIndex;

        private volatile int _flushIntervalMs;
        private long _maxLogFileBytes;
        private volatile bool _disposed;

        public string CurrentLogFilePath => _currentLogPath;
        public int InstanceSlotIndex => _instanceSlot != null ? _instanceSlot.SlotIndex : 0;

        public FileStreamFallbackSink(
            string logDirectory,
            MLogConfig config,
            IInstanceSlot instanceSlot,
            string sessionPrefix)
        {
            _logDirectory = logDirectory;
            _instanceSlot = instanceSlot;
            _sessionPrefix = sessionPrefix;

            MLogConfig cfg = (config ?? new MLogConfig()).CloneAndClamp();
            _flushIntervalMs = cfg.FlushIntervalMs;
            Interlocked.Exchange(ref _maxLogFileBytes, cfg.MaxLogFileBytes);

            Directory.CreateDirectory(_logDirectory);
            OpenNextLogPartLocked();

            LogRetentionCleaner.CleanOldLogs(
                _logDirectory,
                _currentLogPath,
                cfg.MaxRetentionDays,
                cfg.MaxRetentionFileCount,
                cfg.MaxRetentionTotalBytes);

            _workerThread = new Thread(WorkerLoop)
            {
                IsBackground = true,
                Name = "Nova.MLog.FallbackFlush",
            };
            _workerThread.Start();
        }

        public void ApplyDynamicConfig(MLogConfig config)
        {
            if (config == null) return;
            MLogConfig clamped = config.CloneAndClamp();
            _flushIntervalMs = clamped.FlushIntervalMs;
            Interlocked.Exchange(ref _maxLogFileBytes, clamped.MaxLogFileBytes);
        }

        public void Write(in LogRecord record)
        {
            if (_disposed || record.LineUtf8Ptr == null || record.LineUtf8Length <= 0)
            {
                return;
            }

            byte[] copy = new byte[record.LineUtf8Length];
            fixed (byte* pDst = copy)
            {
                Buffer.MemoryCopy(record.LineUtf8Ptr, pDst, copy.Length, copy.Length);
            }

            bool signalNow = false;
            lock (_queueLock)
            {
                if (_disposed) return;
                if (_queue.Count < 8192)
                {
                    _queue.Enqueue(copy);
                }
                signalNow = _queue.Count >= 32 || record.Level >= LogLevel.Error;
            }

            if (signalNow)
            {
                try { _signal.Set(); } catch { }
            }
        }

        public void Flush()
        {
            DrainQueue(flushToDisk: true);
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;

            try { _signal.Set(); } catch { }
            try
            {
                if (_workerThread != null && _workerThread.IsAlive && Thread.CurrentThread != _workerThread)
                {
                    _workerThread.Join(3000);
                }
            }
            catch
            {
            }

            DrainQueue(flushToDisk: true);

            lock (_ioLock)
            {
                CloseLogStreamLocked();
            }

            try { _signal.Dispose(); } catch { }
            try { _instanceSlot?.Dispose(); } catch { }
        }

        private void WorkerLoop()
        {
            while (!_disposed)
            {
                try
                {
                    _signal.WaitOne(_flushIntervalMs);
                }
                catch
                {
                }

                DrainQueue(flushToDisk: false);
            }

            DrainQueue(flushToDisk: true);
        }

        private void DrainQueue(bool flushToDisk)
        {
            lock (_ioLock)
            {
                if (_logStream == null)
                {
                    return;
                }

                bool wroteAny = false;
                while (true)
                {
                    byte[] chunk = null;
                    lock (_queueLock)
                    {
                        if (_queue.Count > 0)
                        {
                            chunk = _queue.Dequeue();
                        }
                    }

                    if (chunk == null)
                    {
                        break;
                    }

                    try
                    {
                        _logStream.Write(chunk, 0, chunk.Length);
                        _currentLogBytes += chunk.Length;
                        wroteAny = true;

                        long maxBytes = Interlocked.Read(ref _maxLogFileBytes);
                        if (_currentLogBytes >= maxBytes)
                        {
                            OpenNextLogPartLocked();
                        }
                    }
                    catch
                    {
                    }
                }

                if (wroteAny || flushToDisk)
                {
                    try
                    {
                        _logStream.Flush(flushToDisk);
                    }
                    catch
                    {
                    }
                }
            }
        }

        private void OpenNextLogPartLocked()
        {
            CloseLogStreamLocked();
            _partIndex++;
            string fileName = _sessionPrefix + "_" + _partIndex.ToString("D3") + ".log";
            _currentLogPath = Path.Combine(_logDirectory, fileName);
            _logStream = new FileStream(
                _currentLogPath,
                FileMode.Append,
                FileAccess.Write,
                FileShare.ReadWrite,
                16 * 1024);
            _currentLogBytes = _logStream.Length;
        }

        private void CloseLogStreamLocked()
        {
            if (_logStream != null)
            {
                try { _logStream.Flush(true); } catch { }
                try { _logStream.Dispose(); } catch { }
                _logStream = null;
            }
        }
    }
}
