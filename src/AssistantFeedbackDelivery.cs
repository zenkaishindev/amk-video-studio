using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace Amk
{
    internal static class AssistantFeedbackDelivery
    {
        internal const string Recipient = "zenkaishindev@gmail.com";
        internal const string EndpointFile = "AMK-reclame-aqui.url";
        const int TimeoutMs = 10000;
        const int MaxRequestBytes = 65536;
        const int MaxReplyChars = 512;

        internal static Uri ReadEndpoint(string folder)
        {
            try
            {
                using (var stream = File.OpenRead(Path.Combine(folder, EndpointFile)))
                using (var reader = new StreamReader(stream))
                    return stream.Length <= MaxReplyChars ? ParseEndpoint(reader.ReadToEnd().Trim()) : null;
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (SecurityException) { return null; }
        }

        internal static Uri ParseEndpoint(string value)
        {
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || !IsHttpsHost(uri, "script.google.com") ||
                uri.Query.Length != 0 || !Regex.IsMatch(uri.AbsolutePath, @"\A/macros/s/[A-Za-z0-9_-]+/exec\z"))
                return null;
            return uri;
        }

        static bool IsHttpsHost(Uri uri, string host)
        {
            return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                uri.Fragment.Length == 0 && string.Equals(uri.Host, host, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool Send(Uri endpoint, string reportPath, string text)
        {
            if (endpoint == null) return false;
            var report = Regex.Match(Path.GetFileNameWithoutExtension(reportPath), @"_([a-f0-9]{32})\z");
            if (!report.Success) return false;
            string id = report.Groups[1].Value;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxRequestBytes, RecursionLimit = 4 };
                byte[] data = Encoding.UTF8.GetBytes(serializer.Serialize(new { id, text }));
                if (data.Length > MaxRequestBytes) return false;
                var request = Request(endpoint, "POST");
                request.ContentType = "application/json; charset=utf-8";
                request.ContentLength = data.Length;
                using (var stream = request.GetRequestStream())
                    stream.Write(data, 0, data.Length);
                using (var response = (HttpWebResponse)request.GetResponse())
                {
                    if (response.StatusCode == HttpStatusCode.OK) return Acknowledged(ReadReply(response), id);
                    if (response.StatusCode != HttpStatusCode.Found && response.StatusCode != HttpStatusCode.SeeOther)
                        return false;
                    // ContentService returns a read-only URL for the acknowledgment.
                    Uri reply;
                    if (!Uri.TryCreate(response.Headers[HttpResponseHeader.Location], UriKind.Absolute, out reply) ||
                        !IsHttpsHost(reply, "script.googleusercontent.com") || reply.AbsolutePath != "/macros/echo") return false;
                    using (var result = (HttpWebResponse)Request(reply, "GET").GetResponse())
                        return result.StatusCode == HttpStatusCode.OK && Acknowledged(ReadReply(result), id);
                }
            }
            catch (WebException ex)
            {
                if (ex.Response != null) ex.Response.Close();
                return false;
            }
            catch (IOException) { return false; }
            catch (InvalidOperationException) { return false; }
        }

        static HttpWebRequest Request(Uri uri, string method)
        {
            var protocols = ServicePointManager.SecurityProtocol;
            if ((int)protocols != 0 && (protocols & SecurityProtocolType.Tls12) == 0)
                ServicePointManager.SecurityProtocol = protocols | SecurityProtocolType.Tls12;
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = method;
            request.AllowAutoRedirect = false;
            request.Timeout = TimeoutMs;
            request.ReadWriteTimeout = TimeoutMs;
            return request;
        }

        static string ReadReply(HttpWebResponse response)
        {
            if (response.ContentType == null || !string.Equals(response.ContentType.Split(';')[0].Trim(),
                    "application/json", StringComparison.OrdinalIgnoreCase)) return null;
            var buffer = new char[MaxReplyChars + 1];
            using (var reader = new StreamReader(response.GetResponseStream()))
            {
                int length = reader.ReadBlock(buffer, 0, buffer.Length);
                return length > MaxReplyChars ? null : new string(buffer, 0, length);
            }
        }

        internal static bool Acknowledged(string reply, string id)
        {
            if (string.IsNullOrEmpty(reply) || reply.Length > MaxReplyChars) return false;
            try
            {
                var serializer = new JavaScriptSerializer { MaxJsonLength = MaxReplyChars, RecursionLimit = 4 };
                var json = serializer.DeserializeObject(reply) as Dictionary<string, object>;
                object ok, reference;
                return json != null && json.TryGetValue("ok", out ok) && true.Equals(ok) &&
                    json.TryGetValue("id", out reference) && string.Equals(id, reference as string, StringComparison.Ordinal);
            }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
        }
    }
}
