using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace NvidiaDeck
{
    internal sealed class RecordingStatus : IDisposable
    {
        private const int TimeoutMs = 1800;
        private const int MaxReply = 128 * 1024;
        private const string RequestedProtocol = "2025-11-25";
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaxReply };
        private readonly object gate = new object();
        private readonly Uri fixedEndpoint;
        private Uri endpoint;
        private string sessionId;
        private string protocol;
        private int requestId;
        private bool disposed;

        public string LastError { get; private set; }

        public RecordingStatus() { }

        internal RecordingStatus(Uri endpoint)
        {
            if (!IsLocalEndpoint(endpoint)) throw new ArgumentException("Expected a loopback HTTP endpoint.", "endpoint");
            fixedEndpoint = endpoint;
        }

        public bool? Read()
        {
            lock (gate)
            {
                LastError = null;
                if (disposed) { LastError = "disposed"; return null; }
                bool reconnect = endpoint != null;
                try
                {
                    if (!reconnect) Connect();
                    try { return ReadStatus(); }
                    catch (Exception ex)
                    {
                        if (!reconnect || !(ex is WebException || ex is IOException)) throw;
                        Reset();
                        Connect();
                        return ReadStatus();
                    }
                }
                catch (Exception ex)
                {
                    LastError = ex.Message;
                    Reset();
                    return null;
                }
            }
        }

        private bool? ReadStatus()
        {
            var args = new { name = "nvapp_overlay_get_status", arguments = new Dictionary<string, object>() };
            var result = Rpc("tools/call", args);
            var content = Field(result, "content") as object[] ?? new object[0];
            if (Equals(Field(result, "isError"), true))
            {
                var meta = Field(result, "_meta");
                LastError = Field(meta, "error_code") as string ?? Field(result, "errorCode") as string;
                if (LastError == null && content.Length != 0) LastError = Field(content[0], "text") as string;
                if (String.IsNullOrEmpty(LastError)) LastError = "NVIDIA status query failed";
                return null;
            }
            var state = Field(Field(result, "structuredContent"), "recordingActive");
            if (state is bool) return (bool)state;
            foreach (var item in content)
            {
                string text = Field(item, "text") as string;
                if (String.IsNullOrWhiteSpace(text) || !text.TrimStart().StartsWith("{", StringComparison.Ordinal)) continue;
                state = Field(json.DeserializeObject(text), "recordingActive");
                if (state is bool) return (bool)state;
            }
            LastError = "recordingActive missing or not boolean";
            return null;
        }

        private void Connect()
        {
            Exception failure = null;
            foreach (var candidate in Candidates())
            {
                endpoint = candidate;
                try
                {
                    var initialized = Rpc("initialize", new { protocolVersion = RequestedProtocol, capabilities = new Dictionary<string, object>(), clientInfo = new { name = "opendeck-nvidia-app", version = "1" } });
                    if (!Equals(Field(Field(initialized, "serverInfo"), "name"), "nvidia-app"))
                        throw new InvalidDataException("Unexpected MCP server identity");
                    protocol = Field(initialized, "protocolVersion") as string;
                    if (String.IsNullOrEmpty(protocol)) throw new InvalidDataException("Missing MCP protocol version");
                    Send("notifications/initialized", null, null);
                    return;
                }
                catch (Exception ex) { failure = ex; Reset(); }
            }
            throw new IOException(failure == null ? "NVIDIA MCP unavailable" : failure.Message, failure);
        }

        private IEnumerable<Uri> Candidates()
        {
            if (fixedEndpoint != null) { yield return fixedEndpoint; yield break; }
            string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NVIDIA Corporation");
            var seen = new HashSet<Uri>();
            foreach (string folder in new[] { @"NVIDIA App\McpServer", "NvAppMcpServer" })
            {
                Uri candidate = ReadDiscovery(Path.Combine(root, folder, "server.json"));
                if (candidate != null && seen.Add(candidate)) yield return candidate;
            }
            var defaultUri = new Uri("http://127.0.0.1:13508/mcp");
            if (seen.Add(defaultUri)) yield return defaultUri;
        }

        private Uri ReadDiscovery(string path)
        {
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists || file.Length > 16384) return null;
                string address = Field(json.DeserializeObject(File.ReadAllText(path)), "http") as string;
                Uri found;
                return Uri.TryCreate(address, UriKind.Absolute, out found) && IsLocalEndpoint(found) ? found : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
        }

        private static bool IsLocalEndpoint(Uri value)
        {
            if (value == null || !value.IsAbsoluteUri || value.Scheme != Uri.UriSchemeHttp || value.UserInfo.Length != 0) return false;
            IPAddress address;
            return IPAddress.TryParse(value.Host.Trim('[', ']'), out address) && IPAddress.IsLoopback(address);
        }

        private static object Field(object parent, string name)
        {
            var map = parent as IDictionary<string, object>;
            object value;
            return map != null && map.TryGetValue(name, out value) ? value : null;
        }

        private object Rpc(string method, object args)
        {
            int id = ++requestId;
            var envelope = Send(method, args, id);
            object error = Field(envelope, "error");
            if (error != null) throw new InvalidDataException(Field(error, "message") as string ?? "MCP request failed");
            return Field(envelope, "result");
        }

        private HttpWebRequest Request(string method)
        {
            var request = (HttpWebRequest)WebRequest.Create(endpoint);
            request.Method = method;
            request.Proxy = null;
            request.AllowAutoRedirect = false;
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            request.Accept = "application/json, text/event-stream";
            if (sessionId != null) request.Headers["Mcp-Session-Id"] = sessionId;
            if (protocol != null) request.Headers["MCP-Protocol-Version"] = protocol;
            return request;
        }

        private object Send(string method, object args, int? id)
        {
            var body = new Dictionary<string, object> { { "jsonrpc", "2.0" }, { "method", method } };
            if (id.HasValue) body["id"] = id.Value;
            if (args != null) body["params"] = args;
            byte[] data = Encoding.UTF8.GetBytes(json.Serialize(body));
            var request = Request("POST");
            request.ContentType = "application/json";
            request.ContentLength = data.Length;
            using (var deadline = new Timer(delegate { request.Abort(); }, null, TimeoutMs, Timeout.Infinite))
            {
                using (var writer = request.GetRequestStream()) writer.Write(data, 0, data.Length);
                using (var response = OpenResponse(request))
                {
                    if ((int)response.StatusCode < 200 || (int)response.StatusCode >= 300) throw new IOException("MCP HTTP " + (int)response.StatusCode);
                    if (method == "initialize") sessionId = response.Headers["Mcp-Session-Id"];
                    if (!id.HasValue) return null;
                    using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                    {
                        bool sse = response.ContentType.StartsWith("text/event-stream", StringComparison.OrdinalIgnoreCase);
                        return ReadEnvelope(reader, sse, id.Value);
                    }
                }
            }
        }

        private static HttpWebResponse OpenResponse(HttpWebRequest request)
        {
            try { return (HttpWebResponse)request.GetResponse(); }
            catch (WebException ex)
            {
                if (ex.Response != null) ex.Response.Close();
                throw;
            }
        }

        private object ReadEnvelope(StreamReader reader, bool sse, int id)
        {
            var text = new StringBuilder();
            int consumed = 0;
            string line;
            while ((line = reader.ReadLine()) != null)
            {
                consumed += line.Length + 1;
                if (consumed > MaxReply) throw new InvalidDataException("MCP reply too large");
                if (!sse) text.AppendLine(line);
                else if (line.StartsWith("data:", StringComparison.Ordinal)) text.AppendLine(line.Substring(5).TrimStart(' '));
                else if (line.Length == 0 && text.Length != 0)
                {
                    var packet = json.DeserializeObject(text.ToString());
                    if (MatchesId(packet, id)) return packet;
                    text.Clear();
                }
            }
            if (text.Length != 0)
            {
                var packet = json.DeserializeObject(text.ToString());
                if (MatchesId(packet, id)) return packet;
            }
            throw new InvalidDataException("Missing matching MCP reply");
        }

        private static bool MatchesId(object packet, int id)
        {
            return Equals(Field(packet, "jsonrpc"), "2.0") && Equals(Field(packet, "id"), id);
        }

        private void Reset() { endpoint = null; sessionId = null; protocol = null; }

        public void Dispose()
        {
            lock (gate)
            {
                if (sessionId != null && endpoint != null)
                {
                    try { using (var response = Request("DELETE").GetResponse()) { } }
                    catch (WebException ex) { if (ex.Response != null) ex.Response.Close(); }
                }
                disposed = true;
                Reset();
            }
        }
    }
}
