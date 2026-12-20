using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using LegadoPC.Core.Sync;

namespace LegadoPC.Core.Tests;

internal sealed class PythonSyncServerHarness : IDisposable
{
    public string DataDir { get; }
    public string Token { get; }
    public int Port { get; private set; }
    public string Url => $"http://127.0.0.1:{Port}";
    private Process? _proc;

    public PythonSyncServerHarness(string? dataDir = null, string token = "sync-test-token-42")
    {
        DataDir = dataDir ?? Path.Combine(Path.GetTempPath(), "legadopc-sync", "server-" + Guid.NewGuid().ToString("N"));
        Token = token;
        Directory.CreateDirectory(DataDir);
    }

    private static string PythonExe => Environment.GetEnvironmentVariable("PYTHON_EXE") is { Length: > 0 } p ? p : "python";
    public static string ScriptPath => Path.Combine(HeadlessUi.RepoRoot(), "server", "legado-sync", "sync_server.py");
    public static bool ServerScriptExists => File.Exists(ScriptPath);

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    public void Start()
    {
        Port = FreePort();
        var psi = new ProcessStartInfo
        {
            FileName = PythonExe,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        psi.ArgumentList.Add("-u");
        psi.ArgumentList.Add(ScriptPath);
        psi.ArgumentList.Add("--host");
        psi.ArgumentList.Add("127.0.0.1");
        psi.ArgumentList.Add("--port");
        psi.ArgumentList.Add(Port.ToString());
        psi.ArgumentList.Add("--data-dir");
        psi.ArgumentList.Add(DataDir);
        psi.ArgumentList.Add("--token");
        psi.ArgumentList.Add(Token);
        psi.ArgumentList.Add("--quiet");
        _proc = Process.Start(psi) ?? throw new Exception("无法启动 Python 同步服务");
        var errLog = new System.Text.StringBuilder();
        _proc.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (errLog) errLog.AppendLine(e.Data); };
        _proc.BeginErrorReadLine();
        _proc.BeginOutputReadLine();
        var deadline = Environment.TickCount64 + 15000;
        Exception? last = null;
        while (Environment.TickCount64 < deadline)
        {
            if (_proc.HasExited)
                throw new Exception("Python 同步服务提前退出：" + _proc.StandardError.ReadToEnd());
            try
            {
                using var tcp = new TcpClient();
                var conn = tcp.ConnectAsync(IPAddress.Loopback, Port);
                if (!conn.Wait(800)) throw new TimeoutException("TCP 连接未就绪");
                using var c = new ProgressSyncClient(Url, Token, "", 5);
                var h = c.HealthAsync(CancellationToken.None).GetAwaiter().GetResult();
                if (h.ok && h.name == "legado-sync") return;
            }
            catch (Exception ex) { last = ex; Thread.Sleep(120); }
        }
        string err;
        lock (errLog) err = errLog.ToString();
        throw new Exception("等待 Python 同步服务就绪超时：" + last?.Message + " | stderr=" + err);
    }

    public void Stop()
    {
        try
        {
            if (_proc != null && !_proc.HasExited)
            {
                _proc.Kill(entireProcessTree: true);
                _proc.WaitForExit(3000);
            }
        }
        catch { }
        finally
        {
            try { _proc?.Dispose(); } catch { }
            _proc = null;
        }
    }

    public void Dispose() => Stop();
}

