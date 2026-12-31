#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using UnityEngine;

namespace Nova.MLog
{
    internal sealed class Win32MutexInstanceSlot : IInstanceSlot
    {
        private readonly string _mutexName;
        private readonly Action<string> _onReleased;
        private IntPtr _handle;
        private int _disposed;

        public int SlotIndex { get; }

        public Win32MutexInstanceSlot(int slotIndex, string mutexName, IntPtr handle, Action<string> onReleased)
        {
            SlotIndex = slotIndex;
            _mutexName = mutexName;
            _handle = handle;
            _onReleased = onReleased;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            IntPtr h = Interlocked.Exchange(ref _handle, IntPtr.Zero);
            if (h != IntPtr.Zero)
            {
                try { WindowsLogPlatform.NativeReleaseMutex(h); } catch { }
                try { WindowsLogPlatform.NativeCloseHandle(h); } catch { }
            }

            try
            {
                _onReleased?.Invoke(_mutexName);
            }
            catch
            {
            }
        }
    }

    /// <summary>
    /// Windows 平台实现（全面兼容 Mono 与 IL2CPP）：
    /// - 直接通过 Win32 kernel32 CreateMutexW / WaitForSingleObject 实现跨进程多开槽位隔离（规避 IL2CPP 不支持托管命名 Mutex 的限制）；
    /// - 直接通过 Win32 shell32 ShellExecuteW 实现打开日志目录并高亮选中当前 .log（规避 IL2CPP 不支持 System.Diagnostics.Process.Start 的限制）。
    /// </summary>
    internal sealed class WindowsLogPlatform : DefaultLogPlatform
    {
        private const uint WaitObject0 = 0x00000000u;
        private const uint WaitAbandoned = 0x00000080u;
        private const int SwShowNormal = 1;

        private static readonly object InProcessLock = new object();
        private static readonly HashSet<string> HeldMutexNamesInProcess = new HashSet<string>(StringComparer.Ordinal);

        [DllImport("kernel32.dll", EntryPoint = "CreateMutexW", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr NativeCreateMutex(IntPtr lpMutexAttributes, [MarshalAs(UnmanagedType.Bool)] bool bInitialOwner, string lpName);

        [DllImport("kernel32.dll", EntryPoint = "WaitForSingleObject", SetLastError = true)]
        private static extern uint NativeWaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

        [DllImport("kernel32.dll", EntryPoint = "ReleaseMutex", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool NativeReleaseMutex(IntPtr hMutex);

        [DllImport("kernel32.dll", EntryPoint = "CloseHandle", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool NativeCloseHandle(IntPtr hObject);

        [DllImport("shell32.dll", EntryPoint = "ShellExecuteW", CharSet = CharSet.Unicode)]
        private static extern IntPtr NativeShellExecute(
            IntPtr hwnd,
            string lpOperation,
            string lpFile,
            string lpParameters,
            string lpDirectory,
            int nShowCmd);

        public override IInstanceSlot AcquireInstanceSlot(string appKey, int maxSlots = 32)
        {
            if (maxSlots < 1) maxSlots = 1;
            string safeKey = SanitizeKey(appKey);

            for (int slot = 1; slot <= maxSlots; slot++)
            {
                string mutexName = "Local\\NovaMLog_" + safeKey + "_Slot_" + slot;

                // 进程内去重（Windows Mutex 对同线程可重入，进程内加集合防护同时覆盖多开与单进程测试）
                lock (InProcessLock)
                {
                    if (!HeldMutexNamesInProcess.Add(mutexName))
                    {
                        continue;
                    }
                }

                IntPtr handle = IntPtr.Zero;
                bool acquired = false;
                try
                {
                    handle = NativeCreateMutex(IntPtr.Zero, false, mutexName);
                    if (handle != IntPtr.Zero)
                    {
                        uint wait = NativeWaitForSingleObject(handle, 0u);
                        // WaitObject0 = 正常获取；WaitAbandoned = 前持有进程崩盘退出，OS 将所有权安全移交给我们
                        if (wait == WaitObject0 || wait == WaitAbandoned)
                        {
                            acquired = true;
                            return new Win32MutexInstanceSlot(slot, mutexName, handle, ReleaseInProcessMark);
                        }

                        NativeCloseHandle(handle);
                    }
                }
                catch
                {
                    if (handle != IntPtr.Zero)
                    {
                        try { NativeCloseHandle(handle); } catch { }
                    }
                }

                if (!acquired)
                {
                    ReleaseInProcessMark(mutexName);
                }
            }

            return new StaticInstanceSlot(0);
        }

        public override bool TryOpenLogDirectory(string directory, string highlightFilePath)
        {
            try
            {
                if (!string.IsNullOrEmpty(highlightFilePath) && File.Exists(highlightFilePath))
                {
                    string fullFile = Path.GetFullPath(highlightFilePath);
                    IntPtr res = NativeShellExecute(
                        IntPtr.Zero,
                        "open",
                        "explorer.exe",
                        "/select,\"" + fullFile + "\"",
                        null,
                        SwShowNormal);
                    if (res.ToInt64() > 32L)
                    {
                        return true;
                    }
                }

                if (!string.IsNullOrEmpty(directory))
                {
                    string fullDir = Path.GetFullPath(directory);
                    if (!Directory.Exists(fullDir))
                    {
                        Directory.CreateDirectory(fullDir);
                    }

                    IntPtr res = NativeShellExecute(
                        IntPtr.Zero,
                        "open",
                        fullDir,
                        null,
                        null,
                        SwShowNormal);
                    if (res.ToInt64() > 32L)
                    {
                        return true;
                    }

                    // 兜底：使用 Unity 原生 C++ 实现的 Application.OpenURL
                    Application.OpenURL("file:///" + fullDir.Replace('\\', '/'));
                    return true;
                }
            }
            catch
            {
                try
                {
                    if (!string.IsNullOrEmpty(directory))
                    {
                        string fullDir = Path.GetFullPath(directory);
                        Application.OpenURL("file:///" + fullDir.Replace('\\', '/'));
                        return true;
                    }
                }
                catch
                {
                }
            }

            return false;
        }

        private static void ReleaseInProcessMark(string mutexName)
        {
            if (string.IsNullOrEmpty(mutexName)) return;
            lock (InProcessLock)
            {
                HeldMutexNamesInProcess.Remove(mutexName);
            }
        }

        private static string SanitizeKey(string raw)
        {
            if (string.IsNullOrEmpty(raw))
            {
                return "DefaultApp";
            }

            StringBuilder sb = new StringBuilder(Math.Min(raw.Length, 40));
            for (int i = 0; i < raw.Length && sb.Length < 40; i++)
            {
                char c = raw[i];
                if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '_')
                {
                    sb.Append(c);
                }
                else
                {
                    sb.Append('_');
                }
            }

            return sb.Length > 0 ? sb.ToString() : "DefaultApp";
        }
    }
}
#endif
