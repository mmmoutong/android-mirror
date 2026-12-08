using System.Net;
using System.Net.Sockets;

namespace AndroidMirror.Session;

/// <summary>一条 TCP 连接（本机回环，经 adb reverse 连到手机）。</summary>
public sealed class Connection : IDisposable
{
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly object _writeLock = new();

    public Connection(TcpClient client)
    {
        _client = client;
        _client.NoDelay = true;
        _stream = client.GetStream();
    }

    public byte[] ReadExactly(int count)
    {
        var buffer = new byte[count];
        _stream.ReadExactly(buffer, 0, count); // 对端关闭时抛 EndOfStreamException
        return buffer;
    }

    /// <summary>读取当前可用的数据（至少 1 字节）；连接关闭时返回 null。</summary>
    public byte[]? ReadSome()
    {
        var buffer = new byte[16 * 1024];
        int n;
        try { n = _stream.Read(buffer, 0, buffer.Length); }
        catch (IOException) { return null; }
        catch (ObjectDisposedException) { return null; }
        return n <= 0 ? null : buffer[..n];
    }

    public void Write(byte[] data)
    {
        lock (_writeLock) _stream.Write(data, 0, data.Length);
    }

    public void Close()
    {
        try { _client.Close(); } catch { }
    }

    public void Dispose() => Close();
}

/// <summary>监听本机回环端口（在给定范围内找一个空闲端口）。</summary>
public sealed class LocalListener : IDisposable
{
    private readonly TcpListener _listener;
    public int Port { get; }

    public LocalListener(int firstPort, int lastPort)
    {
        for (var port = firstPort; port <= lastPort; port++)
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            try
            {
                l.Start();
                _listener = l;
                Port = port;
                return;
            }
            catch (SocketException)
            {
                // 端口被占用，试下一个
            }
        }
        throw new IOException($"端口 {firstPort}–{lastPort} 都被占用");
    }

    /// <summary>等待一个连接，超时抛 TimeoutException。</summary>
    public Connection Accept(TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        try
        {
            var client = _listener.AcceptTcpClientAsync(cts.Token).AsTask().GetAwaiter().GetResult();
            return new Connection(client);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException("等待手机连接超时");
        }
    }

    public void Close()
    {
        try { _listener.Stop(); } catch { }
    }

    public void Dispose() => Close();
}
