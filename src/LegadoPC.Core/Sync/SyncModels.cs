using Newtonsoft.Json;

namespace LegadoPC.Core.Sync;

/// <summary>同步进度记录（与 legado-sync 服务端 JSON 字段一一对应）。chapterPos 为章内千分比 0..1000。</summary>
public sealed class SyncProgressItem
{
    public string key { get; set; } = "";
    public string name { get; set; } = "";
    public string author { get; set; } = "";
    public string bookUrl { get; set; } = "";
    public int chapterIndex { get; set; }
    public string chapterTitle { get; set; } = "";
    public int chapterPos { get; set; }
    public long chapterTime { get; set; }
    public int totalChapters { get; set; }
    public string deviceId { get; set; } = "";
    public string deviceName { get; set; } = "";
    public long version { get; set; }
    public long updatedAt { get; set; }
}

public sealed class SyncPullResponse
{
    public bool ok { get; set; }
    public long seq { get; set; }
    public long serverTime { get; set; }
    public bool reset { get; set; }
    public List<SyncProgressItem> items { get; set; } = new();
}

public sealed class SyncPushResult
{
    public string key { get; set; } = "";
    public bool applied { get; set; }
    public SyncProgressItem? record { get; set; }
}

public sealed class SyncPushResponse
{
    public bool ok { get; set; }
    public long seq { get; set; }
    public long serverTime { get; set; }
    public bool changed { get; set; }
    public List<SyncPushResult> results { get; set; } = new();
}

public sealed class SyncDeviceInfo
{
    public string id { get; set; } = "";
    public string name { get; set; } = "";
    public string platform { get; set; } = "";
    public long lastSeen { get; set; }
    public long lastVersion { get; set; }
}

public sealed class SyncStatusResponse
{
    public bool ok { get; set; }
    public string name { get; set; } = "";
    public string version { get; set; } = "";
    public long time { get; set; }
    public long seq { get; set; }
    public int books { get; set; }
    public List<SyncDeviceInfo> devices { get; set; } = new();
}

public sealed class SyncHealthResponse
{
    public bool ok { get; set; }
    public string name { get; set; } = "";
    public string version { get; set; } = "";
    public long time { get; set; }
}

public sealed class SyncApiException : Exception
{
    public int StatusCode { get; }
    public string ErrorCode { get; }

    public SyncApiException(int statusCode, string errorCode, string message) : base(message)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
    }
}

public enum SyncState
{
    Disabled,
    Connecting,
    Connected,
    Syncing,
    Error,
}
