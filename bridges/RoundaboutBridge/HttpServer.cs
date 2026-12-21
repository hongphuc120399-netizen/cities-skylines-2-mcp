using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Colossal.Logging;

namespace RoundaboutBridge
{
    internal sealed class HttpResult
    {
        public int Status;
        public string Json;

        public static HttpResult Ok(string json) => new HttpResult { Status = 200, Json = json };
        public static HttpResult Err(int status, string message) =>
            new HttpResult { Status = status, Json = "{\"error\":\"" + JsonEscape(message) + "\"}" };

        public static string JsonEscape(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            var sb = new StringBuilder(s.Length + 8);
            foreach (char c in s)
            {
                switch (c)
                {
                    case '\\': sb.Append("\\\\"); break;
                    case '"': sb.Append("\\\""); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                        else sb.Append(c);
                        break;
                }
            }
            return sb.ToString();
        }
    }

    internal sealed class PendingRequest
    {
        public string Method;
        public string Path;
        public Dictionary<string, string> Query;
        public TaskCompletionSource<HttpResult> Tcs = new TaskCompletionSource<HttpResult>(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    internal sealed class HttpServer : IDisposable
    {
        private readonly int m_Port;
        private readonly RoundaboutDispatchSystem m_Dispatcher;
        private readonly ILog m_Log;
        private TcpListener m_Listener;
        private CancellationTokenSource m_Cts;
        private Thread m_Thread;

        public HttpServer(int port, RoundaboutDispatchSystem dispatcher, ILog log)
        {
            m_Port = port;
            m_Dispatcher = dispatcher;
            m_Log = log;
        }

        public void Start()
        {
            m_Cts = new CancellationTokenSource();
            m_Listener = new TcpListener(IPAddress.Loopback, m_Port);
            m_Listener.Start();
            m_Thread = new Thread(AcceptLoop) { IsBackground = true, Name = "RoundaboutBridge.HTTP" };
            m_Thread.Start();
        }

        public void Dispose()
        {
            try { m_Cts?.Cancel(); } catch { }
            try { m_Listener?.Stop(); } catch { }
            try { m_Thread?.Join(500); } catch { }
            m_Cts?.Dispose();
        }

        private void AcceptLoop()
        {
            var token = m_Cts.Token;
            while (!token.IsCancellationRequested)
            {
                TcpClient client;
                try
                {
                    client = m_Listener.AcceptTcpClient();
                }
                catch
                {
                    break;
                }
                ThreadPool.QueueUserWorkItem(_ => HandleClient(client));
            }
        }

        private void HandleClient(TcpClient client)
        {
            using (client)
            {
                try
                {
                    client.ReceiveTimeout = 5000;
                    client.SendTimeout = 10000;
                    using NetworkStream ns = client.GetStream();
                    using var reader = new StreamReader(ns, Encoding.UTF8, false, 4096, true);
                    string reqLine = reader.ReadLine();
                    if (string.IsNullOrEmpty(reqLine)) return;

                    // Drain headers
                    string line;
                    while (!string.IsNullOrEmpty(line = reader.ReadLine())) { }

                    string[] parts = reqLine.Split(' ');
                    if (parts.Length < 2) { WriteResponse(ns, HttpResult.Err(400, "bad request")); return; }
                    string method = parts[0].ToUpperInvariant();
                    string rawTarget = parts[1];
                    string path = rawTarget;
                    var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    int qIdx = rawTarget.IndexOf('?');
                    if (qIdx >= 0)
                    {
                        path = rawTarget.Substring(0, qIdx);
                        string qs = rawTarget.Substring(qIdx + 1);
                        foreach (string kv in qs.Split('&'))
                        {
                            if (string.IsNullOrEmpty(kv)) continue;
                            int eq = kv.IndexOf('=');
                            if (eq >= 0)
                                query[Uri.UnescapeDataString(kv.Substring(0, eq).Replace('+', ' '))] =
                                    Uri.UnescapeDataString(kv.Substring(eq + 1).Replace('+', ' '));
                            else
                                query[Uri.UnescapeDataString(kv.Replace('+', ' '))] = "true";
                        }
                    }

                    if (path == "/ping")
                    {
                        WriteResponse(ns, HttpResult.Ok("{\"ok\":true,\"mod\":\"RoundaboutBridge\",\"version\":\"1.0.0\"}"));
                        return;
                    }

                    if (m_Dispatcher == null)
                    {
                        WriteResponse(ns, HttpResult.Err(503, "RoundaboutDispatchSystem not ready"));
                        return;
                    }

                    var pending = new PendingRequest { Method = method, Path = path, Query = query };
                    m_Dispatcher.Enqueue(pending);

                    if (!pending.Tcs.Task.Wait(15000))
                    {
                        WriteResponse(ns, HttpResult.Err(504, "timed out waiting for main/tool frame"));
                        return;
                    }
                    WriteResponse(ns, pending.Tcs.Task.Result);
                }
                catch (Exception ex)
                {
                    m_Log?.Warn($"HTTP error: {ex.Message}");
                }
            }
        }

        private static void WriteResponse(NetworkStream ns, HttpResult res)
        {
            string reason = res.Status switch
            {
                200 => "OK",
                400 => "Bad Request",
                403 => "Forbidden",
                404 => "Not Found",
                405 => "Method Not Allowed",
                409 => "Conflict",
                503 => "Service Unavailable",
                504 => "Gateway Timeout",
                _ => "Error",
            };
            byte[] body = Encoding.UTF8.GetBytes(res.Json ?? "{}");
            string head = $"HTTP/1.1 {res.Status} {reason}\r\nContent-Type: application/json; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
            byte[] headBytes = Encoding.ASCII.GetBytes(head);
            ns.Write(headBytes, 0, headBytes.Length);
            ns.Write(body, 0, body.Length);
            ns.Flush();
        }
    }
}
