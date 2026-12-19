using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

class CloseAll
{
    static string k, s, p;
    static string Call(string method, string path, string query, string body)
    {
        string ts = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        string qs = string.IsNullOrEmpty(query) ? "" : "?" + query;
        string msg = ts + method + path + qs + (body ?? "");
        string sign;
        using (var h = new HMACSHA256(Encoding.UTF8.GetBytes(s)))
            sign = Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(msg)));
        HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://www.okx.com" + path + qs);
        req.Method = method; req.Timeout = 10000; req.ContentType = "application/json";
        req.Headers["OK-ACCESS-KEY"] = k;
        req.Headers["OK-ACCESS-SIGN"] = sign;
        req.Headers["OK-ACCESS-TIMESTAMP"] = ts;
        req.Headers["OK-ACCESS-PASSPHRASE"] = p;
        if (!string.IsNullOrEmpty(body)) {
            byte[] d = Encoding.UTF8.GetBytes(body);
            req.ContentLength = d.Length;
            using (var st = req.GetRequestStream()) st.Write(d, 0, d.Length);
        }
        try {
            using (var r = (HttpWebResponse)req.GetResponse())
            using (var sr = new StreamReader(r.GetResponseStream(), Encoding.UTF8))
                return sr.ReadToEnd();
        } catch (WebException we) {
            if (we.Response != null)
                using (var sr = new StreamReader(we.Response.GetResponseStream(), Encoding.UTF8))
                    return "ERR:" + sr.ReadToEnd();
            return "ERR:" + we.Message;
        }
    }

    static void Main(string[] args)
    {
        ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | (SecurityProtocolType)12288;
        StringBuilder outBuf = new StringBuilder();
        string cfgPath = args.Length > 0 ? args[0] : "config.json";
        var ser = new JavaScriptSerializer();
        var cfg = (Dictionary<string, object>)ser.DeserializeObject(File.ReadAllText(cfgPath, Encoding.UTF8));
        k = Convert.ToString(cfg["OkxKey"]); s = Convert.ToString(cfg["OkxSecret"]); p = Convert.ToString(cfg["OkxPass"]);
        if (k.Length == 0)
        {
            // 从 keys.txt 读
            string kp = Path.Combine(Path.GetDirectoryName(cfgPath), "keys.txt");
            if (File.Exists(kp)) {
                var lines = new List<string>();
                foreach (var l in File.ReadAllLines(kp, Encoding.UTF8)) { var x = l.Trim(); if (x.Length > 0 && !x.StartsWith("#")) lines.Add(x); }
                if (lines.Count >= 3) { k = lines[0]; s = lines[1]; p = lines[2]; }
            }
        }

        string r = Call("GET", "/api/v5/account/positions", "", "");
        outBuf.AppendLine("POSITIONS:" + r);
        var o = (Dictionary<string, object>)ser.DeserializeObject(r);
        var arr = (object[])o["data"];
        foreach (object it in arr)
        {
            var d = (Dictionary<string, object>)it;
            string instId = Convert.ToString(d["instId"]);
            double pos = double.Parse(Convert.ToString(d["pos"]), CultureInfo.InvariantCulture);
            double sz = Math.Abs(pos);
            if (sz <= 0) continue;
            string side = pos > 0 ? "sell" : "buy";
            string body = string.Format(CultureInfo.InvariantCulture,
                "{{\"instId\":\"{0}\",\"tdMode\":\"cross\",\"side\":\"{1}\",\"ordType\":\"market\",\"sz\":\"{2}\",\"reduceOnly\":true}}",
                instId, side, sz.ToString("0.####", CultureInfo.InvariantCulture));
            string cr = Call("POST", "/api/v5/trade/close-position", "", "{\"instId\":\"" + instId + "\",\"mgnMode\":\"cross\"}");
            outBuf.AppendLine("CLOSE " + instId + " (" + pos + "): " + cr);
            System.Threading.Thread.Sleep(300);
        }
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(cfgPath), "closeall.txt"), outBuf.ToString(), Encoding.UTF8);
    }
}