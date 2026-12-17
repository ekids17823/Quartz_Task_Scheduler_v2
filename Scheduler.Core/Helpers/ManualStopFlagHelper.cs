using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Scheduler.Core.Helpers;

/// <summary>
/// 管理綁定目前 Windows 登入工作階段的手動停止旗標（manual-stop.flag），
/// 讓系統匣主動暫停自動復原時不會被工作排程器每 5 分鐘巡檢重新拉起，
/// 並在重新登入、重開機或從 UI 手動啟動 API 後自動失效。
/// </summary>
public static class ManualStopFlagHelper
{
    public const string FlagFileName = "manual-stop.flag";
    private const int WtsSessionInfoClass = 24;

    private sealed record ManualStopFlagPayload(string SessionKey, DateTime StoppedAtUtc);

    public static string GetFlagPath(string dataDirectory)
    {
        return Path.Combine(dataDirectory, FlagFileName);
    }

    public static void WriteFlag(string dataDirectory, Func<string>? sessionKeyProvider = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return;
        }

        Directory.CreateDirectory(dataDirectory);
        var payload = new ManualStopFlagPayload(
            (sessionKeyProvider ?? GetCurrentSessionKey)(),
            DateTime.UtcNow);
        var json = JsonSerializer.Serialize(payload);
        var path = GetFlagPath(dataDirectory);
        var tmpPath = path + ".tmp";
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, path, overwrite: true);
    }

    public static void ClearFlag(string dataDirectory)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return;
        }

        try
        {
            var path = GetFlagPath(dataDirectory);
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    public static bool ShouldSkipStartupAndCleanStaleFlag(string dataDirectory, Func<string>? sessionKeyProvider = null)
    {
        if (string.IsNullOrWhiteSpace(dataDirectory))
        {
            return false;
        }

        var path = GetFlagPath(dataDirectory);
        if (!File.Exists(path))
        {
            return false;
        }

        try
        {
            var json = File.ReadAllText(path);
            var payload = JsonSerializer.Deserialize<ManualStopFlagPayload>(json);
            if (payload == null || string.IsNullOrWhiteSpace(payload.SessionKey))
            {
                ClearFlag(dataDirectory);
                return false;
            }

            var currentSessionKey = (sessionKeyProvider ?? GetCurrentSessionKey)();
            if (string.Equals(payload.SessionKey, currentSessionKey, StringComparison.Ordinal))
            {
                return true;
            }

            // 已切換至新的登入工作階段（重新登入或重開機），清除舊旗標並允許正常啟動
            ClearFlag(dataDirectory);
            return false;
        }
        catch
        {
            ClearFlag(dataDirectory);
            return false;
        }
    }

    public static string GetCurrentSessionKey()
    {
        using var process = Process.GetCurrentProcess();
        int sessionId = process.SessionId;
        if (OperatingSystem.IsWindows())
        {
            try
            {
                if (WTSQuerySessionInformation(IntPtr.Zero, sessionId, WtsSessionInfoClass, out var buffer, out _)
                    && buffer != IntPtr.Zero)
                {
                    try
                    {
                        var info = Marshal.PtrToStructure<WtsInfo>(buffer);
                        return $"sid={sessionId};user={info.Domain}\\{info.UserName};logon={info.LogonTime}";
                    }
                    finally
                    {
                        WTSFreeMemory(buffer);
                    }
                }
            }
            catch
            {
            }
        }

        return $"sid={sessionId};user={Environment.UserDomainName}\\{Environment.UserName}";
    }

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool WTSQuerySessionInformation(
        IntPtr hServer,
        int sessionId,
        int wtsInfoClass,
        out IntPtr ppBuffer,
        out int pBytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr pMemory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WtsInfo
    {
        public int State;
        public int SessionId;
        public int IncomingBytes;
        public int OutgoingBytes;
        public int IncomingFrames;
        public int OutgoingFrames;
        public int IncomingCompressedBytes;
        public int OutgoingCompressedBytes;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string WinStationName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 17)]
        public string Domain;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 21)]
        public string UserName;
        public long ConnectTime;
        public long DisconnectTime;
        public long LastInputTime;
        public long LogonTime;
        public long CurrentTime;
    }
}
