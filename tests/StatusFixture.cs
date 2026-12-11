using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace NvidiaDeck
{
    // Exercise the HTTP wire format independently of NVIDIA App and the local GPU.
    internal static class StatusFixture
    {
        internal static void Run()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var server = Task.Run(() => Serve(listener));
            try
            {
                using (var source = new RecordingStatus(new Uri("http://127.0.0.1:" + port + "/mcp")))
                {
                    foreach (bool? expected in new bool?[] { false, true, false, null })
                    {
                        bool? actual = source.Read();
                        if (actual != expected) throw new Exception("Unexpected wire status: " + actual + " / " + source.LastError);
                    }
                }
            }
            finally { listener.Stop(); }
            server.GetAwaiter().GetResult();
        }

        static void Serve(TcpListener listener)
        {
            var json = new JavaScriptSerializer();
            int reads = 0;
            while (reads < 4)
            {
                using (var client = listener.AcceptTcpClient())
                using (var stream = client.GetStream())
                using (var reader = new StreamReader(stream, Encoding.UTF8, false, 1024, true))
                {
                    client.ReceiveTimeout = 4000;
                    string start = reader.ReadLine();
                    if (start == null) continue;
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    string line;
                    while (!String.IsNullOrEmpty(line = reader.ReadLine()))
                    {
                        int split = line.IndexOf(':');
                        headers.Add(line.Substring(0, split), line.Substring(split + 1).Trim());
                    }
                    if (headers.ContainsKey("Expect")) Write(stream, "HTTP/1.1 100 Continue\r\n\r\n");
                    var body = new char[Int32.Parse(headers["Content-Length"])];
                    if (reader.ReadBlock(body, 0, body.Length) != body.Length) throw new EndOfStreamException();
                    var request = json.Deserialize<Dictionary<string, object>>(new string(body));
                    string method = (string)request["method"];
                    object result;
                    if (method == "initialize")
                        result = new { protocolVersion = "2025-11-25", capabilities = new { tools = new { } }, serverInfo = new { name = "nvidia-app", version = "1" } };
                    else if (method == "notifications/initialized")
                    {
                        Write(stream, "HTTP/1.1 202 Accepted\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        continue;
                    }
                    else
                    {
                        var parameters = (Dictionary<string, object>)request["params"];
                        if (method != "tools/call" || (string)parameters["name"] != "nvapp_overlay_get_status" || headers["Mcp-Session-Id"] != "test")
                            throw new Exception("Unexpected NVIDIA request " + method);
                        ++reads;
                        if (reads == 4) result = new { structuredContent = new { instantReplayEnabled = true } };
                        else result = new { structuredContent = new { recordingActive = reads == 2, instantReplayEnabled = true } };
                    }
                    string response = json.Serialize(new { jsonrpc = "2.0", id = request["id"], result = result });
                    string type = "application/json";
                    if (reads == 2)
                    {
                        type = "text/event-stream";
                        response = "event: message\ndata: " + response + "\n\n";
                    }
                    Write(stream, "HTTP/1.1 200 OK\r\nConnection: close\r\nMcp-Session-Id: test\r\nContent-Type: " + type + "\r\nContent-Length: " + Encoding.UTF8.GetByteCount(response) + "\r\n\r\n" + response);
                }
            }
        }

        static void Write(NetworkStream stream, string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            stream.Write(bytes, 0, bytes.Length);
        }
    }
}
