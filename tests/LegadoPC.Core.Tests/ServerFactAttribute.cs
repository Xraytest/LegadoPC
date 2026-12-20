namespace LegadoPC.Core.Tests;

public sealed class ServerFactAttribute : FactAttribute
{
    public ServerFactAttribute()
    {
        if (!PythonSyncServerHarness.ServerScriptExists)
            Skip = "未找到本地同步服务端脚本（同步服务端不随公开仓库分发）：" + PythonSyncServerHarness.ScriptPath;
    }
}
